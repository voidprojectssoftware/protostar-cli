using Protostar.Cli.Auth;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Registry;

/// <summary>The oldest registry this CLI works with, and the test a registry's <c>/v1/meta</c> must pass to be used at all.</summary>
/// <remarks>
/// <para>
/// The owner's decision on cli#372: a registry older than <see cref="Version"/> is refused outright, with one message naming both
/// versions and how to update the registry, rather than met with fallbacks feature by feature. What counts:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <b>The version is <c>/v1/meta</c>'s <c>version</c>,</b> which the registry reads from the assembly MinVer stamps from its git tag
/// (registry <c>ApiInfo</c>), build metadata (<c>+sha</c>) already trimmed. A release (<c>0.13.2</c>) older than <see cref="Version"/>
/// is refused.
/// </description></item>
/// <item><description>
/// <b>A dev build is judged by its capabilities alone.</b> A version with a pre-release suffix (<c>0.14.1-alpha.0.3</c>, an edge
/// image, or <c>0.1.0-alpha.0</c> from a local image built with no git history), or none the CLI can read, says nothing reliable
/// about its age. It is used when it lists every capability in <see cref="Capabilities"/>.
/// </description></item>
/// <item><description>
/// <b>Every registry must list <see cref="Capabilities"/>,</b> the names every 0.14.0 registry lists (registry
/// <c>ApiCapabilities.All</c> at tag <c>v0.14.0</c>, <c>otlp-relay</c> aside: that one is listed only when an OTLP endpoint is set).
/// A registry that lists none (from before registry#15), or lacks one, is refused whatever version it reports.
/// </description></item>
/// </list>
/// <para>
/// So no command checks a capability in <see cref="Capabilities"/> itself. Capabilities added after 0.14.0 (<c>memory-written-at</c>,
/// <c>otlp-relay</c>) are still read feature by feature.
/// </para>
/// </remarks>
internal static class MinimumRegistry
{
    /// <summary>The oldest registry release this CLI uses.</summary>
    public static readonly Version Version = new(0, 14, 0);

    /// <summary>Where a registry's operator reads how to update it.</summary>
    public const string UpdateGuide = "https://docs.voidprojects.ai/registry/self-hosting/maintain";

    /// <summary>The capabilities every 0.14.0 registry lists, in the registry's order.</summary>
    public static IReadOnlyList<string> Capabilities { get; } =
    [
        "skills", "stale-skill-push", "project-skills", "skill-rename", "skill-delete", "skill-tombstones", "skill-tombstone-hashes",
        "sessions", "transcript-lookup", "transcript-prefix-lookup", "session-skills", "redacted-read", "projects", "memory",
        "memory-content", "memory-base-versions", "search", "memory-redacted-read", "agents", "agent-content", "session-agents",
        "agent-search", "agent-tombstone-hashes", "access-tokens", "clusters", "memory-write", "skill-redacted-read",
        "memory-pulled-copies", "pushing-machine", "session-delete", "memory-delete", "config-snapshots", "memory-stand-in",
        "mcp-endpoint", "config-diff", "mcp-browser-sign-in", "client-consents", "memory-file-ids", "configurations",
        "delete-preview", "skill-ids", "agent-ids", "sync-state", "project-names", "skill-versions", "agent-versions",
        "cluster-configurations", "memory-follows-link", "memory-move", "transcript-ids", "snapshot-ids", "version-provenance",
        "rename-rewrites-name", "name-lookup", "create-templates", "memory-base-relations", "project-lookup", "meta-limits",
        "memory-template", "cluster-coverage", "zstd-chunk-upload", "transcript-stored-bytes", "session-ended-signal",
        "session-ended-endpoint", "version-events", "mcp-machine", "name-lookup-project-rule", "secret-patterns",
    ];

    /// <summary>The refusal for the registry at <paramref name="registry"/> that answered <paramref name="meta"/>, or <c>null</c> when it is new enough.</summary>
    /// <remarks>Asked only of a registry that speaks this CLI's API major (<see cref="ApiCompatibility.Check"/>), which has its own message.</remarks>
    public static string? Refusal(RegistryMeta meta, Uri registry)
    {
        var (release, devBuild) = Parse(meta.Version);
        var shown = string.IsNullOrWhiteSpace(meta.Version) ? "a version it does not report" : meta.Version.Trim();
        if (!devBuild && release is { } known && known < Version)
            return Message(registry, shown, null);

        if (meta.Capabilities is not { } listed)
            return Message(registry, shown, "it lists no capabilities");
        var missing = Capabilities.FirstOrDefault(c => !listed.Contains(c, StringComparer.Ordinal));
        return missing is null ? null : Message(registry, shown, $"it does not list `{missing}`");
    }

    /// <summary>The release in <paramref name="version"/> and whether it is a dev build: one with a pre-release suffix, or none to read.</summary>
    internal static (Version? Release, bool DevBuild) Parse(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return (null, true);
        var text = version.Trim();
        if (text.IndexOf('+', StringComparison.Ordinal) is var plus and >= 0)
            text = text[..plus];
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var core = dash >= 0 ? text[..dash] : text;
        if (core.Split('.').Length != 3 || !System.Version.TryParse(core, out var parsed))
            return (null, true);
        return (parsed, dash >= 0);
    }

    private static string Message(Uri registry, string version, string? why) =>
        $"This protostar ({CliInfo.Version}) needs registry {Version} or newer, but {registry.GetLeftPart(UriPartial.Authority)} is {version}" +
        (why is null ? "" : $" and {why}") +
        $". Update the registry (on its server, `./registry.sh update`; see {UpdateGuide}), then run this again.";
}

/// <summary>Thrown when a command is about to use a registry this protostar will not use; nothing has been written.</summary>
/// <remarks>
/// An exception rather than another failure value, so every command stops the same way wherever it first asks the registry, and
/// <c>UsageErrors</c> prints it once: on standard error, or with <c>--json</c> as the error object with <see cref="Code"/>, exit code 1.
/// Hook modes catch it and do nothing, quietly. <see cref="RegistryOutdatedException"/> is a registry older than
/// <see cref="MinimumRegistry.Version"/> (cli#372); <see cref="RegistryIncompatibleException"/> one on another API major (cli#394).
/// </remarks>
internal abstract class RegistryRefusedException : Exception
{
    protected RegistryRefusedException(string message, Uri registry) : base(message) => Registry = registry;

    /// <summary>The registry refused.</summary>
    public Uri Registry { get; }

    /// <summary>The <c>--json</c> error code: <c>registry_outdated</c> or <c>registry_incompatible</c>.</summary>
    public abstract string Code { get; }
}

/// <summary>Thrown when a command is about to use a registry older than <see cref="MinimumRegistry.Version"/>; nothing has been written.</summary>
/// <remarks>With <c>--json</c>, the error code is <c>registry_outdated</c>.</remarks>
internal sealed class RegistryOutdatedException : RegistryRefusedException
{
    public RegistryOutdatedException(string message, Uri registry) : base(message, registry)
    {
    }

    /// <inheritdoc />
    public override string Code => SessionsJson.RegistryOutdated;
}

/// <summary>Thrown when a command is about to use a registry that does not speak this CLI's API major; nothing has been written.</summary>
/// <remarks>
/// With <c>--json</c>, the error code is <c>registry_incompatible</c>, the code a registry on another API major always had; the
/// message is <see cref="ApiCompatibility.Check"/>'s, which says whether to update protostar or the registry.
/// </remarks>
internal sealed class RegistryIncompatibleException : RegistryRefusedException
{
    public RegistryIncompatibleException(string message, Uri registry) : base(message, registry)
    {
    }

    /// <inheritdoc />
    public override string Code => SessionsJson.RegistryIncompatible;
}

/// <summary>The production <see cref="IRegistryCapabilities"/>: <see cref="RegistryCapabilities"/>, refusing a registry this CLI will not use.</summary>
/// <remarks>
/// It reads the <c>/v1/meta</c> the inner check already fetched and keeps (once per registry per process), so the gate costs no
/// request. A registry on another API major throws <see cref="RegistryIncompatibleException"/> (cli#394), and one older than
/// <see cref="MinimumRegistry"/> <see cref="RegistryOutdatedException"/> (cli#372), so <see cref="RegistryCheckFailure.Incompatible"/>
/// never reaches a command in production. Unit tests that build <see cref="RegistryCapabilities"/> directly test features without it.
/// </remarks>
internal sealed class CurrentRegistryCapabilities : IRegistryCapabilities
{
    private readonly IRegistryCapabilities _inner;

    public CurrentRegistryCapabilities(IRegistryCapabilities inner) => _inner = inner;

    /// <inheritdoc />
    public async Task<RegistryCheck> RequireAsync(Uri registry, CancellationToken cancellationToken) =>
        Gate(registry, await _inner.RequireAsync(registry, cancellationToken));

    // An unreachable registry keeps the answer it had: whether it can be used is not known yet.
    private static RegistryCheck Gate(Uri registry, RegistryCheck check)
    {
        if (check.Meta is not { } meta)
            return check;
        if (ApiCompatibility.Check(meta) is { } incompatible)
            throw new RegistryIncompatibleException(incompatible, registry);
        return MinimumRegistry.Refusal(meta, registry) is { } refusal ? throw new RegistryOutdatedException(refusal, registry) : check;
    }
}
