using System.Text.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Spectre.Console.Cli;

namespace Protostar.Cli.Update;

/// <summary>Says once, on the first command a person runs after protostar got newer, what is new since the version this machine last ran.</summary>
/// <remarks>
/// <para>
/// However the new version arrived (<c>protostar update</c>, the install script, a copy by hand), the machine's record
/// of the last version it ran tells this one what was crossed. The rule is ADR 0005: with no record and no sign of an
/// earlier protostar (a fresh install) the version is recorded and nothing is said; with no record but that sign (an
/// upgrade from a version that kept none) this build's release is printed and the version recorded; on a newer version the releases in between are printed to standard
/// error, before the command's own output, and the version is recorded; on the same or an older version nothing is
/// said and the version that ran is recorded. Between two edge builds with no release between them there is nothing to say.
/// </para>
/// <para>
/// It speaks under the same rule as <see cref="UpdateNotice"/> (<see cref="UpdateNotice.MayInterrupt"/>), and when that
/// rule says no it reads and writes nothing, so a hook, a pipe or <c>--json</c> never uses up the notice unseen.
/// Unlike that notice it needs no release build: the notes are in every binary, and it never looks at the network.
/// Every failure is silent.
/// </para>
/// </remarks>
internal sealed class WhatsNewNotice : ICommandInterceptor
{
    private readonly ReleaseVersion? _version;
    private readonly ReleaseNotes _notes;
    private readonly Func<bool> _watched;
    private readonly Action<ReleaseVersion?, ReleaseVersion, IReadOnlyList<ReleaseSection>> _show;
    private readonly Func<string> _configDir;
    private string? _record;

    public WhatsNewNotice(RunningBuild build, ReleaseNotes notes)
        : this(build.Version, notes, UpdateNotice.SomeoneIsWatching, ReleaseNotesPresenter.RenderNotice, ProtostarPaths.ConfigDir)
    {
    }

    /// <summary>For tests, which have no terminal: <paramref name="watched"/> stands in for <see cref="UpdateNotice.SomeoneIsWatching"/>.</summary>
    internal WhatsNewNotice(
        ReleaseVersion? version, ReleaseNotes notes, Func<bool> watched, Action<ReleaseVersion?, ReleaseVersion, IReadOnlyList<ReleaseSection>> show, Func<string> configDir)
    {
        _version = version;
        _notes = notes;
        _watched = watched;
        _show = show;
        _configDir = configDir;
    }

    /// <inheritdoc />
    public void Intercept(CommandContext context, CommandSettings settings)
    {
        if (_version is null || !UpdateNotice.MayInterrupt(context, settings, _watched))
            return;
        try
        {
            _record = Path.Combine(_configDir(), "version-seen.json");
        }
        catch (NoConfigDirException)
        {
            return;
        }

        var seen = Read();
        if (seen is not null && seen.CompareTo(_version) == 0)
            return;

        // `changelog` is itself the notes, so it would only print them twice.
        if (context.Name != "changelog" && News(seen) is { Count: > 0 } news)
            _show(seen, _version, news);
        Seen(_version);
    }

    /// <summary>The releases to show, given the version last seen; <c>null</c> when there is no record.</summary>
    /// <remarks>
    /// With no record and no sign of an earlier protostar this is a fresh install, with nothing to show. With the sign it
    /// is an upgrade from a version that kept no record, so the one release this build is or contains is shown, the one
    /// <c>protostar changelog</c> shows.
    /// </remarks>
    private IReadOnlyList<ReleaseSection> News(ReleaseVersion? seen)
    {
        if (seen is not null)
            return seen.CompareTo(_version) < 0 ? _notes.Between(seen, _version) : [];
        return RanBefore() && _notes.For(_version) is { } own ? [own] : [];
    }

    /// <summary>Whether an earlier protostar ran on this machine: <c>update-check.json</c> is in protostar's folder.</summary>
    /// <remarks>
    /// <see cref="UpdateNotice"/> writes that file only on a command that passes <see cref="UpdateNotice.MayInterrupt"/>,
    /// as this notice needs too, and only once the command reaches the registry, after every interceptor has run. So a
    /// version with this notice has recorded itself on the same command before the file can exist, and only a version that
    /// kept no record (0.6.0 to 0.10.0) leaves the file without one. The credentials and <c>config.json</c> are not such a
    /// sign: a fresh install signed in by a script, with nobody watching, has them and no record.
    /// </remarks>
    private bool RanBefore() => File.Exists(Path.Combine(Path.GetDirectoryName(_record)!, "update-check.json"));

    /// <inheritdoc />
    public void InterceptResult(CommandContext context, CommandSettings settings, ref int result)
    {
    }

    /// <summary>Records <paramref name="version"/> as shown, when this command may speak; <c>protostar update</c> does once it printed the new version's notes.</summary>
    public void Seen(ReleaseVersion version)
    {
        if (_record is null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_record)!);
            var temp = $"{_record}.tmp-{Guid.NewGuid():N}";
            File.WriteAllText(temp, JsonSerializer.Serialize(new Record(version.Text), JsonSerializerOptions.Web));
            FileRetry.Replace(temp, _record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without a record the notes come again next time, which is better than a command that fails over them.
        }
    }

    private ReleaseVersion? Read()
    {
        try
        {
            return ReleaseVersion.Parse(JsonSerializer.Deserialize<Record>(File.ReadAllText(_record!), JsonSerializerOptions.Web)?.Version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <param name="Version">The newest version this machine has shown the notes for, or the version that last ran.</param>
    private sealed record Record(string? Version);
}
