using System.Text.Json.Serialization;

namespace Protostar.Cli.Registry;

/// <summary>The registry's version lists of skills and agents (registry#167).</summary>
internal interface IVersionHistoryApi
{
    /// <summary>Lists the versions of the caller's skill or agent, newest first (<c>GET /v1/skills/{name}/versions</c> or <c>/v1/agents/{name}/versions</c>).</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="kind">A skill or an agent.</param>
    /// <param name="name">Its exact name, or the name it was deleted under.</param>
    /// <param name="projectId">Its project; <c>null</c> for a global skill or personal agent.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <remarks>Callers check the <c>skill-versions</c> or <c>agent-versions</c> capability first.</remarks>
    Task<ApiResult<RegistryHistory>> GetVersionsAsync(
        Uri registry, string accessToken, HistoryKind kind, string name, Guid? projectId, CancellationToken cancellationToken);
}

/// <summary>Whether a history is a skill's or an agent's.</summary>
internal enum HistoryKind
{
    Skill,
    Agent,
}

/// <summary>A skill's or agent's history as the registry sends it.</summary>
/// <param name="Id">The skill's or agent's id (registry ADR 0009), which a deleted one keeps; <c>null</c> from a registry older than that, or for one deleted before it kept it.</param>
/// <param name="Name">The name asked for.</param>
/// <param name="ProjectId">Its project; <c>null</c> for a global skill or personal agent.</param>
/// <param name="Deleted">True when it was deleted under that name, so the entries are what the registry kept: no times, machines or content.</param>
/// <param name="Versions">The entries, newest first.</param>
internal sealed record RegistryHistory(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("projectId")] Guid? ProjectId,
    [property: JsonPropertyName("deleted")] bool Deleted,
    [property: JsonPropertyName("versions")] IReadOnlyList<RegistryHistoryEntry> Versions,
    [property: JsonPropertyName("id")] Guid? Id = null);

/// <summary>One entry of a <see cref="RegistryHistory"/>.</summary>
/// <param name="Change"><c>created</c>, <c>edited</c>, <c>renamed</c> or <c>deleted</c>.</param>
/// <param name="Version">A version's number; for <c>renamed</c> and <c>deleted</c>, the version current then.</param>
/// <param name="At">When it happened; <c>null</c> for a version of a deleted item.</param>
/// <param name="ContentHash">A version's content hash; <c>null</c> for a rename or delete.</param>
/// <param name="Machine">The machine that pushed a version; <c>null</c> when unknown.</param>
/// <param name="From">A rename's old name.</param>
/// <param name="To">A rename's new name.</param>
/// <param name="ContentAvailable">True when the version can be downloaded by its number.</param>
/// <param name="Provenance">Where a version came from as it was then (registry ADR 0012); <c>null</c> from a registry from before <c>version-provenance</c>.</param>
internal sealed record RegistryHistoryEntry(
    [property: JsonPropertyName("change")] string Change,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("at")] DateTimeOffset? At,
    [property: JsonPropertyName("contentHash")] string? ContentHash,
    [property: JsonPropertyName("machine")] RegistryHistoryMachine? Machine,
    [property: JsonPropertyName("from")] string? From,
    [property: JsonPropertyName("to")] string? To,
    [property: JsonPropertyName("contentAvailable")] bool ContentAvailable,
    [property: JsonPropertyName("provenance")] RegistryProvenance? Provenance = null)
{
    /// <summary>True for an entry that is a version (<c>created</c> or <c>edited</c>), not a rename or delete.</summary>
    [JsonIgnore]
    public bool IsVersion => Change is "created" or "edited";
}

/// <summary>The machine that pushed a version: its id, and its name when it is one of the caller's registered machines.</summary>
internal sealed record RegistryHistoryMachine([property: JsonPropertyName("id")] Guid Id, [property: JsonPropertyName("name")] string? Name);
