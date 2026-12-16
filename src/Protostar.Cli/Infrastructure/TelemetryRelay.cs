using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Infrastructure;

/// <summary>The registry's OTLP relay, as this process would send to it: the registry, the bearer token, and the machine to name.</summary>
/// <param name="Registry">The registry the CLI is signed in to.</param>
/// <param name="Token">The access token sent as the bearer: a browser sign-in's, a stored access token or <c>PROTOSTAR_TOKEN</c>. Never printed.</param>
/// <param name="Machine">The machine named in <c>Protostar-Machine</c>, or <c>null</c> to name none (an access token's machine is its own).</param>
/// <remarks><see cref="ToString"/> leaves the token out, so a relay written to a log or an exception message never carries it.</remarks>
internal sealed record RelayTarget(Uri Registry, string Token, Guid? Machine)
{
    /// <summary>The base URL an OTLP/HTTP exporter is given; it appends <c>v1/traces</c> and <c>v1/logs</c>.</summary>
    public Uri Endpoint => new(Registry, TelemetryRelay.BasePath);

    /// <summary>The names of the headers sent with every export, in the order they are sent.</summary>
    public IReadOnlyList<string> HeaderNames => Machine is null ? ["Authorization"] : ["Authorization", TelemetryRelay.MachineHeader];

    /// <summary>The headers as an OTLP header list (<c>name=value,...</c>, values percent-encoded), which the exporter decodes.</summary>
    public string HeaderList => Machine is { } machine
        ? $"Authorization={Uri.EscapeDataString("Bearer " + Token)},{TelemetryRelay.MachineHeader}={machine:D}"
        : $"Authorization={Uri.EscapeDataString("Bearer " + Token)}";

    /// <inheritdoc />
    public override string ToString() => $"RelayTarget {{ Endpoint = {Endpoint}, Machine = {Machine?.ToString("D") ?? "none"} }}";
}

/// <summary>Finds the registry's OTLP relay (registry#175, capability <c>otlp-relay</c>) for a process about to start, without the network.</summary>
/// <remarks>
/// <para>
/// cli#267, the owner's answer to ADR 0006's question 4: a signed-in CLI with no OTLP endpoint of its own sends its traces and
/// logs through <c>{registry}/v1/telemetry</c> whenever the registry lists <c>otlp-relay</c>. An endpoint in
/// <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> or <c>telemetry.endpoint</c>, <c>protostar telemetry off</c> and
/// <c>OTEL_SDK_DISABLED=true</c> all win over it (<see cref="CliTelemetry.Choose"/>).
/// </para>
/// <para>
/// Nothing here asks the registry anything. Whether it lists <c>otlp-relay</c> is what the last <c>/v1/meta</c> this machine
/// read said (<see cref="RelayCapabilityCache"/>), so a hook never spends its deadline on the question; a registry not yet
/// asked is no relay. The token is read as stored, once, and never refreshed for telemetry: a browser sign-in whose access
/// token has expired is no relay for that process, silently.
/// </para>
/// </remarks>
internal static class TelemetryRelay
{
    /// <summary>The capability a registry lists when it relays OTLP.</summary>
    public const string Capability = "otlp-relay";

    /// <summary>The relay's base path on the registry.</summary>
    public const string BasePath = "/v1/telemetry";

    /// <summary>The header that names the machine, as on requests to <c>/mcp</c> (registry#206).</summary>
    public const string MachineHeader = "Protostar-Machine";

    /// <summary>The relay this process would send to, or <c>null</c>: not signed in, no usable token, or the registry is not known to relay.</summary>
    /// <param name="args">The command line, for <c>--registry</c>.</param>
    /// <remarks>Reads files only, and never throws.</remarks>
    public static RelayTarget? Find(IReadOnlyList<string> args)
    {
        try
        {
            // No file means no registry is known to relay: the one check a machine without the relay pays.
            if (!RelayCapabilityCache.Exists())
                return null;
            var registry = RegistryEndpoint.Resolve(RegistryOption(args));
            return RelayCapabilityCache.Offers(registry) ? Signed(registry) : null;
        }
        catch (Exception)
        {
            // Telemetry must never fail a command: no registry, no folder, an unreadable file all mean no relay.
            return null;
        }
    }

    /// <summary>The registry this process would relay through, whether or not it is known to relay, when a token for it can be used; otherwise <c>null</c>.</summary>
    /// <remarks>For <c>protostar telemetry</c>, which may ask the registry before it explains. Never throws.</remarks>
    public static RelayTarget? Candidate()
    {
        try
        {
            return Signed(RegistryEndpoint.Resolve(null));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The relay for <paramref name="registry"/> with this machine's token for it, or <c>null</c> when there is none to use.</summary>
    private static RelayTarget? Signed(Uri registry) =>
        Token(registry, Environment.GetEnvironmentVariable(AuthConstants.TokenEnvVar), () => new TokenStore().Load(registry), MachineIdentity.RegisteredId);

    /// <summary>The relay for <paramref name="registry"/>, from <c>PROTOSTAR_TOKEN</c> or the stored session, as a command would choose it.</summary>
    /// <param name="registry">The registry.</param>
    /// <param name="variable"><c>PROTOSTAR_TOKEN</c>, which wins over any stored session when it is set.</param>
    /// <param name="stored">Reads the stored session; called only when the variable is not set.</param>
    /// <param name="registeredMachine">This machine's id when it is registered with a registry, for a browser sign-in.</param>
    internal static RelayTarget? Token(Uri registry, string? variable, Func<StoredToken?> stored, Func<Uri, Guid?> registeredMachine)
    {
        if (!string.IsNullOrWhiteSpace(variable))
        {
            // An access token's machine is the token's own: the registry stamps it, so none is named.
            var value = variable.Trim();
            return AccessTokenCheck.IsShapedLikeOne(value) ? new RelayTarget(registry, value, null) : null;
        }

        if (stored() is not { } session || session.IsExpired || !Sendable(session.AccessToken))
            return null;
        if (session.IsAccessToken)
            return AccessTokenCheck.IsShapedLikeOne(session.AccessToken) ? new RelayTarget(registry, session.AccessToken, null) : null;

        // A browser sign-in names this machine where the CLI already does (Protostar-Machine on /mcp): only once it is
        // registered there, since a machine the registry does not know is refused as unknown-machine.
        return new RelayTarget(registry, session.AccessToken, registeredMachine(registry));
    }

    // A token goes in a header: one with a control character, or nothing in it, is not sent at all.
    private static bool Sendable(string token) => token.Length > 0 && TelemetryConfig.ValidHeaderValue(token) && !token.Any(char.IsWhiteSpace);

    /// <summary>The value of <c>--registry</c> on the command line, or <c>null</c>.</summary>
    internal static string? RegistryOption(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "--registry" && i + 1 < args.Count)
                return args[i + 1];
            if (args[i].StartsWith("--registry=", StringComparison.Ordinal))
                return args[i]["--registry=".Length..];
        }

        return null;
    }
}

/// <summary>Which registries this machine last saw list <c>otlp-relay</c> in <c>/v1/meta</c>: <c>telemetry-relay.json</c> in the config folder.</summary>
/// <remarks>
/// <para>
/// Written whenever this machine reads a registry's <c>/v1/meta</c> (<see cref="Note"/>), so a hook, which must not ask, knows
/// whether its registry relays from the last command or hook that did. Written only when the answer changes, and only
/// ever holds registries that relay: a registry that does not list <c>otlp-relay</c> never makes the file, so a machine
/// signed in to an older registry has nothing on disk it did not have before. A registry this protostar refuses as older than
/// 0.14.0 (cli#372) counts as one that does not relay.
/// </para>
/// <para>
/// The file holds registry URLs and nothing else, so it needs no owner-only mode. It is read leniently: a missing,
/// unreadable or malformed file means no registry is known to relay.
/// </para>
/// </remarks>
internal static class RelayCapabilityCache
{
    /// <summary>The file's name in the config folder.</summary>
    public const string FileName = "telemetry-relay.json";

    private const string RegistriesField = "registries";

    private static string FilePath => Path.Combine(ProtostarPaths.ConfigDir(), FileName);

    /// <summary>Whether the file exists at all, which it does only while some registry is known to relay.</summary>
    public static bool Exists()
    {
        try
        {
            return File.Exists(FilePath);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Whether <paramref name="registry"/> listed <c>otlp-relay</c> when this machine last read its <c>/v1/meta</c>.</summary>
    public static bool Offers(Uri registry)
    {
        try
        {
            return Read(FilePath).Contains(RegistryEndpoint.CredentialKey(registry));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Records whether <paramref name="registry"/> relays, from the <c>/v1/meta</c> it just answered.</summary>
    /// <remarks>Never throws: a cache that cannot be written leaves hooks without the relay, never a command failed.</remarks>
    public static void Note(Uri registry, RegistryMeta? meta)
    {
        if (meta is null)
            return;
        try
        {
            // A registry this protostar refuses (cli#372) is never relayed through, whatever it lists: hooks would otherwise send to it.
            var relays = ApiCompatibility.Supports(meta, TelemetryRelay.Capability) == CapabilitySupport.Listed &&
                         ApiCompatibility.Check(meta) is null && MinimumRegistry.Refusal(meta, registry) is null;
            Note(FilePath, RegistryEndpoint.CredentialKey(registry), relays);
        }
        catch (Exception)
        {
            // No folder, or a file that cannot be written: the relay stays as it was known.
        }
    }

    /// <summary>As <see cref="Note(Uri, RegistryMeta?)"/>, for the file at <paramref name="path"/>.</summary>
    internal static void Note(string path, string registry, bool relays)
    {
        var known = Read(path);
        if (relays ? !known.Add(registry) : !known.Remove(registry))
            return;

        if (known.Count == 0)
        {
            File.Delete(path);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        var json = new JsonObject { [RegistriesField] = new JsonArray([.. known.Order(StringComparer.Ordinal).Select(r => (JsonNode)JsonValue.Create(r))]) };
        File.WriteAllText(temp, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        FileRetry.Replace(temp, path);
    }

    /// <summary>The registries the file at <paramref name="path"/> names; none when it is missing or cannot be read.</summary>
    internal static HashSet<string> Read(string path)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject file || file[RegistriesField] is not JsonArray registries)
                return known;
            foreach (var registry in registries)
            {
                if (registry is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0)
                    known.Add(text);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable: no registry is known to relay.
        }

        return known;
    }
}
