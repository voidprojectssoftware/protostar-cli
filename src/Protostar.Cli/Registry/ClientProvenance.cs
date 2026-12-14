using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Registry;

/// <summary>What this CLI tells the registry about where a push comes from: the <c>Protostar-Provenance</c> header (registry ADR 0012).</summary>
/// <remarks>
/// <para>
/// One header per request, so a push of many files or skills sends it once. The value is <c>key=value</c> pairs separated by
/// <c>;</c>, values percent-encoded: <c>os</c>, <c>os-version</c>, <c>arch</c>, <c>cli</c>, <c>harness</c>,
/// <c>harness-version</c>, and <c>source</c> when a push has said what it is pushing (<see cref="PushSource"/>).
/// </para>
/// <para>
/// A registry from before <c>version-provenance</c> ignores the header, so it is sent to every registry. Nothing in it names
/// a person: the source has the home folder replaced by <c>~</c>, and the machine's name is not in it (the registry has the
/// machine's row).
/// </para>
/// </remarks>
internal static class ClientProvenance
{
    /// <summary>The request header.</summary>
    public const string Header = "Protostar-Provenance";

    /// <summary>The harness this CLI syncs: the only one it has today.</summary>
    public const string Harness = "claude-code";

    private static readonly Lazy<string> Fixed = new(() => Build(Describe()));

    /// <summary>The header value for a request made now: this machine and build, and the source of the push in progress, if any.</summary>
    public static string Value() => PushSource.Current is { } source ? $"{Fixed.Value}; source={Uri.EscapeDataString(source)}" : Fixed.Value;

    /// <summary>This machine and build as the header reports them.</summary>
    internal static IReadOnlyList<(string Key, string? Value)> Describe() =>
    [
        ("os", OperatingSystemName()),
        ("os-version", OperatingSystemVersion()),
        ("arch", RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()),
        ("cli", CliInfo.Version),
        ("harness", Harness),
        ("harness-version", ClaudeCodeVersion(Environment.GetEnvironmentVariable, HomeFolder.Find())),
    ];

    /// <summary>The header value for <paramref name="pairs"/>, leaving out the unknown ones.</summary>
    internal static string Build(IEnumerable<(string Key, string? Value)> pairs) =>
        string.Join("; ", pairs.Where(p => !string.IsNullOrWhiteSpace(p.Value)).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!.Trim())}"));

    /// <summary>The operating system family as the registry names it.</summary>
    internal static string OperatingSystemName() =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : "unknown";

    /// <summary>The release: <c>11 26100</c> on Windows, <c>ubuntu 24.04</c> on Linux, <c>15.2</c> on macOS; <c>null</c> when unknown.</summary>
    internal static string? OperatingSystemVersion()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return WindowsRelease(Environment.OSVersion.Version);
            if (OperatingSystem.IsMacOS())
                return Environment.OSVersion.Version.ToString(Environment.OSVersion.Version.Build > 0 ? 3 : 2);
            if (OperatingSystem.IsLinux() && File.Exists("/etc/os-release"))
                return LinuxRelease(File.ReadAllText("/etc/os-release"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Unknown is fine: the registry records what it is told.
        }

        return null;
    }

    /// <summary>Windows' marketing release and build: Windows 11 still reports itself as 10.0, from build 22000 on.</summary>
    internal static string WindowsRelease(Version version) =>
        version.Major == 10 ? $"{(version.Build >= 22000 ? 11 : 10)} {version.Build}" : $"{version.Major}.{version.Minor} {version.Build}";

    /// <summary>The distribution and its version from an <c>os-release</c> file, as <c>ubuntu 24.04</c>; <c>null</c> without an <c>ID</c>.</summary>
    internal static string? LinuxRelease(string osRelease)
    {
        string? Field(string name) => osRelease.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith(name + "=", StringComparison.Ordinal))
            .Select(l => l[(name.Length + 1)..].Trim('"', '\''))
            .FirstOrDefault(v => v.Length > 0);

        return Field("ID") is { } id ? Field("VERSION_ID") is { } version ? $"{id} {version}" : id : null;
    }

    private static readonly Regex VersionShape = new(@"^\d+(\.\d+){1,3}$", RegexOptions.CultureInvariant);

    /// <summary>Claude Code's version, where it can be told without running it; <c>null</c> when not.</summary>
    /// <remarks>
    /// In order: the executable Claude Code names when it runs a hook (<c>CLAUDE_CODE_EXECPATH</c>, which ends in its version for
    /// the native install), then the native install's launcher, a link into <c>~/.local/share/claude/versions/&lt;version&gt;</c>.
    /// Never <c>~/.claude.json</c>, which holds account details.
    /// </remarks>
    internal static string? ClaudeCodeVersion(Func<string, string?> environment, string? home)
    {
        if (environment("CLAUDE_CODE_EXECPATH") is { Length: > 0 } exec && VersionIn(exec) is { } running)
            return running;

        if (home is null)
            return null;
        try
        {
            var launcher = new FileInfo(Path.Combine(home, ".local", "bin", "claude"));
            if (launcher.LinkTarget is { } target)
                return VersionIn(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unknown.
        }

        return null;
    }

    private static string? VersionIn(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('/', '\\'));
        return VersionShape.IsMatch(name) ? name : null;
    }
}

/// <summary>The folder or file a push in progress is sending, for <see cref="ClientProvenance"/>'s <c>source</c>.</summary>
/// <remarks>
/// Ambient for the push, so the registry client needs no extra argument on every push method: a service wraps one push in
/// <see cref="Begin"/> and every request it makes inside carries that source. Flows with the async call, so concurrent pushes
/// do not see each other's.
/// </remarks>
internal static class PushSource
{
    private static readonly AsyncLocal<string?> Ambient = new();

    /// <summary>The source of the push in progress, home folder as <c>~</c>; <c>null</c> outside one.</summary>
    public static string? Current => Ambient.Value;

    /// <summary>Marks <paramref name="path"/> as what the requests until the returned scope ends are pushing.</summary>
    public static IDisposable Begin(string? path)
    {
        var previous = Ambient.Value;
        Ambient.Value = path is null ? null : HomeRelative(path, HomeFolder.Find());
        return new Scope(previous);
    }

    /// <summary><paramref name="path"/> with the home folder written as <c>~</c>, also where a harness folder name encodes it.</summary>
    /// <remarks>
    /// <para>
    /// Claude Code names a project's folder after its path with separators and dots as dashes, so a memory folder under
    /// <c>~/.claude/projects/</c> carries the home folder, and with it the user's name, a second time.
    /// </para>
    /// <para>
    /// Any other home folder at the start of the path is written as <c>~</c> too, as the registry does (registry ADR 0012):
    /// <c>/home/&lt;name&gt;</c>, <c>/Users/&lt;name&gt;</c>, <c>/root</c>, <c>&lt;drive&gt;:\Users\&lt;name&gt;</c> on any drive, and
    /// WSL's <c>/mnt/&lt;drive&gt;/Users/&lt;name&gt;</c>. Under WSL a project kept on the Windows side has a Claude Code folder
    /// named <c>-mnt-c-Users-&lt;name&gt;-...</c>, so a Windows home folder is also replaced where it is encoded, for the names
    /// known: this user's, and the one the path itself starts with.
    /// </para>
    /// </remarks>
    internal static string HomeRelative(string path, string? home)
    {
        var relative = path;
        var names = new List<string>();
        if (!string.IsNullOrEmpty(home))
        {
            var trimmed = home.TrimEnd('/', '\\');
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            relative = path.Equals(trimmed, comparison) ? "~"
                : path.StartsWith(trimmed + Path.DirectorySeparatorChar, comparison) || path.StartsWith(trimmed + '/', comparison) ? "~" + path[trimmed.Length..]
                : path;
            var encoded = Encoded(trimmed);
            if (encoded.Length > 1)
                relative = relative.Replace(encoded, "~", comparison);
            names.Add(Path.GetFileName(trimmed.Replace('\\', '/')));
        }

        if (AnyHome.Match(relative) is { Success: true } other)
        {
            if (other.Groups["name"].Success)
                names.Add(other.Groups["name"].Value);
            relative = "~" + relative[other.Length..];
        }

        foreach (var name in names.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            relative = EncodedWindowsHome(name).Replace(relative, "~");
        return relative;
    }

    // A home folder at the start of a path: the registry's rule (registry ADR 0012). Windows folder names match in any case.
    private static readonly Regex AnyHome = new(
        @"^(?:/home/(?<name>[^/]+)|/Users/(?<name>[^/]+)|/root|(?i:[a-z]:[\\/]users[\\/](?<name>[^\\/]+)|/mnt/[a-z]/users/(?<name>[^/]+)))(?=$|[\\/])",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    // <name>'s Windows home folder as Claude Code encodes it in a folder name, from Windows (C--Users-<name>) or WSL
    // (-mnt-c-Users-<name>), at the start of a path segment and ending where the segment's next word starts.
    private static Regex EncodedWindowsHome(string name) => new(
        $@"(?<=^|[\\/])(?:-mnt-[a-z]|[a-z]-)-users-{Regex.Escape(Encoded(name))}(?=$|-|[\\/])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    // As Claude Code encodes a folder: every character that is not a letter or digit becomes a dash.
    private static string Encoded(string folder)
    {
        var builder = new StringBuilder(folder.Length);
        foreach (var c in folder)
            builder.Append(char.IsAsciiLetterOrDigit(c) ? c : '-');
        return builder.ToString();
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }
}

/// <summary>Adds <see cref="ClientProvenance"/>'s header to every request that sends something to the registry.</summary>
/// <remarks>Reads (<c>GET</c>) do not carry it: the registry keeps it only on what a push stores.</remarks>
internal sealed class ProvenanceHandler : DelegatingHandler
{
    public ProvenanceHandler(HttpMessageHandler inner)
        : base(inner)
    {
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post || request.Method == HttpMethod.Put)
            request.Headers.TryAddWithoutValidation(ClientProvenance.Header, ClientProvenance.Value());
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>Where one version came from, as the registry recorded it when it was pushed (registry ADR 0012).</summary>
/// <remarks>Every field may be <c>null</c>: unknown. A version pushed before the registry kept this has only its machine id.</remarks>
internal sealed record RegistryProvenance(
    [property: JsonPropertyName("machineId")] Guid? MachineId,
    [property: JsonPropertyName("machineName")] string? MachineName,
    [property: JsonPropertyName("operatingSystem")] string? OperatingSystem,
    [property: JsonPropertyName("operatingSystemVersion")] string? OperatingSystemVersion,
    [property: JsonPropertyName("architecture")] string? Architecture,
    [property: JsonPropertyName("cliVersion")] string? CliVersion,
    [property: JsonPropertyName("harness")] string? Harness,
    [property: JsonPropertyName("harnessVersion")] string? HarnessVersion,
    [property: JsonPropertyName("source")] string? Source)
{
    /// <summary>The system in a few words: <c>windows 11 26100</c>, <c>ubuntu 24.04</c>; <c>null</c> when unknown.</summary>
    /// <remarks>A Linux release names its distribution, which says more than <c>linux</c>.</remarks>
    [JsonIgnore]
    public string? System => (OperatingSystem, OperatingSystemVersion) switch
    {
        ("linux", { } release) => release,
        ({ } os, { } release) => $"{os} {release}",
        ({ } os, null) => os,
        (null, { } release) => release,
        _ => null,
    };

    /// <summary>The record for <c>--json</c>, unknown fields left out; <c>null</c> for none.</summary>
    public static global::System.Text.Json.Nodes.JsonNode? Json(RegistryProvenance? provenance) =>
        provenance is null ? null : global::System.Text.Json.JsonSerializer.SerializeToNode(provenance, TranscriptJson.Options);

    /// <summary>Where it came from in a few words: <c>alice-laptop (ubuntu 24.04)</c>; <c>null</c> when neither is known.</summary>
    /// <remarks>A machine with no name known is named by the start of its id.</remarks>
    /// <param name="provenance">The record.</param>
    /// <param name="currentName">The machine's name now, where the answer gives it, which wins over its name when it pushed.</param>
    public static string? Compact(RegistryProvenance? provenance, string? currentName = null)
    {
        if (provenance is null)
            return null;
        var machine = currentName ?? provenance.MachineName ?? (provenance.MachineId is { } id ? $"unregistered machine {id.ToString()[..8]}" : null);
        return (machine, provenance.System) switch
        {
            ({ } m, { } s) => $"{m} ({s})",
            ({ } m, null) => m,
            (null, { } s) => s,
            _ => null,
        };
    }
}
