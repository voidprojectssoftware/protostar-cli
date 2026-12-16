using System.Collections.Concurrent;
using Protostar.Cli.Auth;

namespace Protostar.Cli.Registry;

/// <summary>Checks, before a command uses the registry, that it is reachable and speaks this CLI's API.</summary>
/// <remarks>
/// <para>
/// The one place commands ask "can this registry be used". In production it is wrapped in <see cref="CurrentRegistryCapabilities"/>,
/// which refuses a registry older than <see cref="MinimumRegistry"/>, so every feature a 0.14.0 registry lists is guaranteed
/// before a command goes on and is never checked feature by feature.
/// </para>
/// <para>
/// A feature added after 0.14.0 is optional: the command reads it from the answer with <see cref="RegistryCheck.Supports"/> and
/// does without when the registry does not list it.
/// </para>
/// </remarks>
internal interface IRegistryCapabilities
{
    /// <summary>Checks the registry.</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="cancellationToken">Cancels the <c>/v1/meta</c> request.</param>
    Task<RegistryCheck> RequireAsync(Uri registry, CancellationToken cancellationToken);
}

/// <summary>Why a <see cref="RegistryCheck"/> stopped the command.</summary>
internal enum RegistryCheckFailure
{
    None,

    /// <summary>The registry did not answer <c>/v1/meta</c>.</summary>
    Unreachable,

    /// <summary>It speaks another API major; <see cref="RegistryCheck.Detail"/> says which.</summary>
    Incompatible,
}

/// <summary>The outcome of checking a registry's capabilities.</summary>
/// <param name="Failure">Why the command must stop, or <see cref="RegistryCheckFailure.None"/>.</param>
/// <param name="Detail">The message for people, when it is incompatible.</param>
/// <param name="Meta">The registry's <c>/v1/meta</c>, when it answered.</param>
internal sealed record RegistryCheck(RegistryCheckFailure Failure, string? Detail, RegistryMeta? Meta)
{
    public bool Ok => Failure == RegistryCheckFailure.None;

    /// <summary>Whether the registry has an optional feature the command can do without.</summary>
    public CapabilitySupport Supports(string capability) => ApiCompatibility.Supports(Meta, capability);
}

/// <summary>Production <see cref="IRegistryCapabilities"/>.</summary>
/// <remarks>
/// <c>/v1/meta</c> is read once per registry per process and kept, so a command (and the background push a hook
/// starts) asks it once however many services check. A failed read is not kept: the next check asks again.
/// <c>protostar mcp</c> is a long-lived process, so it sees a registry upgraded while it runs only after it restarts,
/// which a harness does with every new session.
/// </remarks>
internal sealed class RegistryCapabilities : IRegistryCapabilities
{
    private readonly IRegistryApi _api;
    private readonly ConcurrentDictionary<Uri, RegistryMeta> _meta = new();

    public RegistryCapabilities(IRegistryApi api) => _api = api;

    /// <inheritdoc />
    public async Task<RegistryCheck> RequireAsync(Uri registry, CancellationToken cancellationToken)
    {
        var meta = await GetMetaAsync(registry, cancellationToken);
        if (meta is null)
            return new RegistryCheck(RegistryCheckFailure.Unreachable, null, null);
        return ApiCompatibility.Check(meta) is { } incompatible
            ? new RegistryCheck(RegistryCheckFailure.Incompatible, incompatible, meta)
            : new RegistryCheck(RegistryCheckFailure.None, null, meta);
    }

    private async Task<RegistryMeta?> GetMetaAsync(Uri registry, CancellationToken cancellationToken)
    {
        if (_meta.TryGetValue(registry, out var known))
            return known;
        var meta = await _api.GetMetaAsync(registry, cancellationToken);
        if (meta is not null)
            _meta[registry] = meta;
        return meta;
    }
}
