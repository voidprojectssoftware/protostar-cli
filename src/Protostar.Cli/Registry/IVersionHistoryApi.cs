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
    Task<ApiResult<RegistryHistory>> GetVersionsAsync(
        Uri registry, string accessToken, HistoryKind kind, string name, Guid? projectId, CancellationToken cancellationToken);
}

/// <summary>Whether a history is a skill's or an agent's.</summary>
internal enum HistoryKind
{
    Skill,
    Agent,
}

/// <summary>A skill's or agent's history as the registry sends it: one entry per version, newest first.</summary>
/// <param name="Name">The name asked for.</param>
/// <param name="ProjectId">Its project; <c>null</c> for a global skill or personal agent.</param>
/// <param name="Deleted">True when it was deleted under that name, so the entries are what the registry kept: no times, machines or content.</param>
/// <param name="Versions">The versions, newest first.</param>
/// <param name="Id">The skill's or agent's id (registry ADR 0009), which a deleted one keeps; <c>null</c> for one deleted before the registry kept it.</param>
/// <param name="DeletedAt">When a deleted one was deleted (<c>version-events</c>, registry#215); <c>null</c> for a live one.</param>
internal sealed record RegistryHistory(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("projectId")] Guid? ProjectId,
    [property: JsonPropertyName("deleted")] bool Deleted,
    [property: JsonPropertyName("versions")] IReadOnlyList<RegistryHistoryEntry> Versions,
    [property: JsonPropertyName("id")] Guid? Id = null,
    [property: JsonPropertyName("deletedAt")] DateTimeOffset? DeletedAt = null);

/// <summary>One version of a <see cref="RegistryHistory"/>.</summary>
/// <param name="Change">
/// What the version did: <c>created</c>, <c>edited</c>, or <c>renamed</c> for the version a rename stored to set the item's own
/// <c>name:</c> line. A rename that stored no version, and a delete, are <see cref="Events"/> on the version current then.
/// </param>
/// <param name="Version">The version's number.</param>
/// <param name="At">When it was pushed; <c>null</c> for a version of a deleted item.</param>
/// <param name="ContentHash">Its content hash.</param>
/// <param name="Machine">The machine that pushed it; <c>null</c> when unknown.</param>
/// <param name="From">For a <c>renamed</c> version, the old name.</param>
/// <param name="To">For a <c>renamed</c> version, the new name.</param>
/// <param name="ContentAvailable">True when the version can be downloaded by its number.</param>
/// <param name="Provenance">Where it came from as it was then (registry ADR 0012); <c>null</c> for a version stored before the registry recorded it.</param>
/// <param name="Events">The renames that stored no version and the delete that happened while this was current, oldest first; <c>null</c> for none.</param>
internal sealed record RegistryHistoryEntry(
    [property: JsonPropertyName("change")] string Change,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("at")] DateTimeOffset? At,
    [property: JsonPropertyName("contentHash")] string? ContentHash,
    [property: JsonPropertyName("machine")] RegistryHistoryMachine? Machine,
    [property: JsonPropertyName("from")] string? From,
    [property: JsonPropertyName("to")] string? To,
    [property: JsonPropertyName("contentAvailable")] bool ContentAvailable,
    [property: JsonPropertyName("provenance")] RegistryProvenance? Provenance = null,
    [property: JsonPropertyName("events")] IReadOnlyList<RegistryHistoryEvent>? Events = null);

/// <summary>A rename or delete on one version of a <see cref="RegistryHistory"/>.</summary>
/// <param name="Change"><c>renamed</c> or <c>deleted</c>.</param>
/// <param name="At">When it happened.</param>
/// <param name="From">For <c>renamed</c>, the old name.</param>
/// <param name="To">For <c>renamed</c>, the new name.</param>
internal sealed record RegistryHistoryEvent(
    [property: JsonPropertyName("change")] string Change,
    [property: JsonPropertyName("at")] DateTimeOffset At,
    [property: JsonPropertyName("from")] string? From,
    [property: JsonPropertyName("to")] string? To);

/// <summary>The machine that pushed a version: its id, and its name when it is one of the caller's registered machines.</summary>
internal sealed record RegistryHistoryMachine([property: JsonPropertyName("id")] Guid Id, [property: JsonPropertyName("name")] string? Name);
