using System.Reflection;
using System.Text.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Update;

/// <summary>Says, at most once a day and after a command's own output, that a newer protostar exists.</summary>
/// <remarks>
/// <para>
/// The look at GitHub starts with the command's first request to the registry (<see cref="RegistryTraffic"/>), so a command
/// that works offline never causes one. It runs beside the command and is dropped if the command ends first. It is
/// recorded before it starts, so a dropped or failed one also counts for the day, and a machine that cannot
/// reach GitHub does not try on every command. The last version found is kept, so a day whose look is dropped still has
/// its notice.
/// </para>
/// <para>
/// Nobody is told anything unless a person is watching: see <see cref="SomeoneIsWatching"/>. Every failure is silent.
/// </para>
/// <para>
/// With no folder for protostar's files (<see cref="NoConfigDirException"/>), there is no look at all and nothing is
/// written: without a record nothing would stop every command from looking again.
/// </para>
/// </remarks>
internal sealed class UpdateNotice : ICommandInterceptor
{
    public const string OptOutVariable = "PROTOSTAR_NO_UPDATE_CHECK";

    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly RunningBuild _build;
    private readonly IReleaseFeed _feed;
    private readonly TimeProvider _time;
    private readonly Func<bool> _watched;
    private readonly Action<string, string> _show;
    private readonly Func<string> _configDir;
    private readonly CancellationTokenSource _ended = new();
    private bool _wanted;
    private int _started;
    private Task? _look;
    private volatile ReleaseVersion? _newest;
    private string? _record;

    public UpdateNotice(RunningBuild build, IReleaseFeed feed, TimeProvider time)
        : this(build, feed, time, SomeoneIsWatching, UpdatePresenter.RenderNotice, ProtostarPaths.ConfigDir)
    {
    }

    /// <summary>For tests, which have no terminal: <paramref name="watched"/> stands in for <see cref="SomeoneIsWatching"/>.</summary>
    /// <param name="configDir">Stands in for <see cref="ProtostarPaths.ConfigDir()"/>, so a test needs no process-wide variable.</param>
    internal UpdateNotice(RunningBuild build, IReleaseFeed feed, TimeProvider time, Func<bool> watched, Action<string, string> show, Func<string> configDir)
    {
        _configDir = configDir;
        _build = build;
        _feed = feed;
        _time = time;
        _watched = watched;
        _show = show;
    }

    /// <summary>The look at GitHub, once one has started; for tests.</summary>
    internal Task? Look => _look;

    // The record lives in protostar's folder; null when there is none (cli#176).
    private string RecordFile => _record!;

    /// <inheritdoc />
    public void Intercept(CommandContext context, CommandSettings settings)
    {
        _wanted = _build is { IsRelease: true, HasReleases: true, Version: not null } && MayInterrupt(context, settings, _watched);
        if (_wanted)
        {
            _record = RecordPath();
            _wanted = _record is not null;
        }
    }

    private string? RecordPath()
    {
        try
        {
            return Path.Combine(_configDir(), "update-check.json");
        }
        catch (NoConfigDirException)
        {
            return null;
        }
    }

    /// <summary>Starts the look, when this command may have one and today's has not happened. Returns at once.</summary>
    public void RegistryContacted()
    {
        if (_wanted && Interlocked.Exchange(ref _started, 1) == 0)
            _look = Task.Run(LookAsync);
    }

    /// <inheritdoc />
    public void InterceptResult(CommandContext context, CommandSettings settings, ref int result)
    {
        _ended.Cancel();
        if (_look is not null && _newest is { } newest && newest.CompareTo(_build.Version) > 0)
            _show(newest.Text, _build.Version!.Text);
    }

    /// <summary>Whether protostar may say something unasked around this command: this notice, or <see cref="WhatsNewNotice"/>.</summary>
    /// <remarks>
    /// Never for <c>mcp</c>, whose standard output is the protocol, a program (<see cref="IsForAProgram"/>), or unless
    /// <paramref name="watched"/>, which is <see cref="SomeoneIsWatching"/> outside tests. Hooks fail the last two: their
    /// output goes to Claude Code, not a terminal, and the pushes they start carry a hidden option.
    /// </remarks>
    internal static bool MayInterrupt(CommandContext context, CommandSettings settings, Func<bool> watched) =>
        context.Name != "mcp" && !IsForAProgram(settings) && watched();

    /// <summary>Whether standard output and error are both a terminal, outside CI and without <see cref="OptOutVariable"/>.</summary>
    /// <remarks><see cref="OptOutVariable"/> silences everything protostar says about versions unasked, <see cref="WhatsNewNotice"/> too.</remarks>
    internal static bool SomeoneIsWatching() =>
        !Console.IsOutputRedirected && !Console.IsErrorRedirected
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(OptOutVariable));

    /// <summary>Whether the command was asked for JSON, or carries one of the hidden options that only the capture hooks' background pushes use.</summary>
    /// <remarks>On Windows those pushes have a hidden console of their own, which looks like a terminal.</remarks>
    internal static bool IsForAProgram(CommandSettings settings) =>
        settings.GetType().GetProperties()
            .Select(p => (Option: p.GetCustomAttribute<CommandOptionAttribute>(), Value: p.GetValue(settings)))
            .Any(p => p.Option is { } option && (option.IsHidden || option.LongNames.Contains("json")) && p.Value is not (null or false));

    private async Task LookAsync()
    {
        try
        {
            var now = _time.GetUtcNow();
            var channel = ReleaseFeed.Name(_build.Version!.Channel);
            var last = await ReadAsync();

            // A time in the future is a clock that was set back, not a reason to stay silent until then.
            if (last is not null && last.CheckedAt <= now && now - last.CheckedAt < Interval)
                return;

            var known = last?.Channel == channel ? last.Newest : null;
            await WriteAsync(new Record(now, channel, known));
            _newest = ReleaseVersion.Parse(known);

            var release = await _feed.FindAsync(_build.Version.Channel, _ended.Token);
            _newest = release.Version;
            await WriteAsync(new Record(now, channel, release.Version.Text));
        }
        catch (Exception ex) when (ex is UpdateException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            // A notice is never worth a word about why there is none. Without a record there is no look either, because
            // nothing would stop the next command from looking again.
        }
    }

    private async Task<Record?> ReadAsync()
    {
        try
        {
            return JsonSerializer.Deserialize<Record>(await File.ReadAllTextAsync(RecordFile), JsonSerializerOptions.Web);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    private async Task WriteAsync(Record record)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RecordFile)!);
        var temp = $"{RecordFile}.tmp-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(record, JsonSerializerOptions.Web));
        FileRetry.Replace(temp, RecordFile);
    }

    /// <param name="CheckedAt">When the last look started.</param>
    /// <param name="Channel">The track it looked at.</param>
    /// <param name="Newest">The newest version ever found there.</param>
    private sealed record Record(DateTimeOffset CheckedAt, string? Channel, string? Newest);
}

/// <summary>Tells <see cref="UpdateNotice"/> when the command talks to the registry. Changes nothing about the request.</summary>
internal sealed class RegistryTraffic : DelegatingHandler
{
    private readonly UpdateNotice _notice;

    public RegistryTraffic(UpdateNotice notice)
        : base(RegistryConnections.Traced()) => _notice = notice;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _notice.RegistryContacted();
        return base.SendAsync(request, cancellationToken);
    }
}
