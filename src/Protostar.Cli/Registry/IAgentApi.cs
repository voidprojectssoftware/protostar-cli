using System.Text.Json.Serialization;

namespace Protostar.Cli.Registry;

/// <summary>The registry's custom agent endpoints (<c>/v1/agents</c>), as the CLI uses them.</summary>
/// <remarks>Never throws for an unreachable registry or a refused request; those come back as typed results.</remarks>
internal interface IAgentApi
{
    /// <summary>Uploads one agent file to <c>POST /v1/agents</c>.</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="relativePath">The file's path relative to the agents folder, with <c>/</c> separators.</param>
    /// <param name="content">The file's bytes.</param>
    /// <param name="project">The project folder a project agent lives in; <c>null</c> for a personal agent.</param>
    /// <param name="baseVersion">The registry version this copy was last synced from, 0 when it never synced one.</param>
    /// <param name="machineId">This machine (<see cref="Sessions.IMachineIdentity"/>), sent as <c>machineId</c> so the registry credits a version pushed just after a session to that session only when it came from the session's machine (registry#96); <see cref="Guid.Empty"/> sends none. A registry from before that ignores it.</param>
    /// <param name="cancellationToken">Cancels the upload.</param>
    /// <remarks>
    /// The registry names the agent from the file's front matter. A stale push comes back as <see cref="AgentPushStatus.Stale"/>
    /// with the current version in <see cref="AgentPushOutcome.Version"/>; a push from a copy of a removed agent as
    /// <see cref="AgentPushStatus.Removed"/>. A registry without agents answers 404, which comes back as a refusal saying so.
    /// </remarks>
    Task<AgentPushOutcome> PushAgentAsync(
        Uri registry, string accessToken, string relativePath, byte[] content, SkillProject? project, int baseVersion, Guid machineId,
        CancellationToken cancellationToken);

    /// <summary>Lists every one of the caller's agents, personal and project, with the names removed (<c>GET /v1/agents?includeProjects=true</c>).</summary>
    Task<RegistryAgentList> ListAgentsAsync(Uri registry, string accessToken, CancellationToken cancellationToken);

    /// <summary>Downloads one version of the caller's agent with known secrets redacted (<c>GET /v1/agents/{name}/content?redacted=true</c>).</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The agent's exact name.</param>
    /// <param name="projectId">The agent's project; <c>null</c> for the personal agent of that name.</param>
    /// <param name="version">The version to read; <c>null</c> for the current one.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <remarks>
    /// Callers check the <c>agent-content</c> capability first, strictly: the redacted read is part of it. An agent or
    /// version the caller does not have comes back with <see cref="ApiResult{T}.AgentUnknown"/> set.
    /// </remarks>
    Task<ApiResult<RemoteAgentContent>> GetRedactedAgentContentAsync(
        Uri registry, string accessToken, string name, Guid? projectId, int? version, CancellationToken cancellationToken);

    /// <summary>Downloads one version of the caller's agent as stored, to install it (<c>GET /v1/agents/{name}/content</c>).</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The agent's exact name.</param>
    /// <param name="projectId">The agent's project; <c>null</c> for the personal agent of that name.</param>
    /// <param name="version">The version to read; <c>null</c> for the current one.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <remarks>
    /// The file's bytes hash to <see cref="RemoteAgentContent.ContentHash"/>. An agent or version the caller does not have comes
    /// back with <see cref="ApiResult{T}.AgentUnknown"/> set; a registry without the route (a bare 404) as the too-old message
    /// for <c>agent-content</c>.
    /// </remarks>
    Task<ApiResult<RemoteAgentContent>> GetAgentContentAsync(
        Uri registry, string accessToken, string name, Guid? projectId, int? version, CancellationToken cancellationToken);

    /// <summary>Renames the caller's agent (<c>POST /v1/agents/{name}/rename</c>), keeping its versions.</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The agent's exact current name, or its id (<see cref="RegistryAgent.Route"/>), which names it wherever it is.</param>
    /// <param name="projectId">The agent's project; <c>null</c> for the personal agent of that name, and with an id.</param>
    /// <param name="newName">The name it takes.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The agent's name now, or why the registry refused (the name is taken, no such agent).</returns>
    /// <remarks>The stored files keep the <c>name</c> they were pushed with; the registry remembers the old name for other machines.</remarks>
    Task<ApiResult<string>> RenameAgentAsync(Uri registry, string accessToken, string name, Guid? projectId, string newName, CancellationToken cancellationToken);

    /// <summary>Renames the caller's agent and has the registry set its file's <c>name:</c> line in the same step (capability <c>rename-rewrites-name</c>).</summary>
    /// <remarks>
    /// <c>POST /v1/agents/{id}/rename</c> with <c>rewriteName: true</c>: the stored file says the new name at <see cref="RegistryRename.Version"/>.
    /// A push landing during it is refused with nothing changed (<see cref="RegistryRename.Stale"/>); a 413 means the longer name
    /// takes the file over the size limit.
    /// </remarks>
    /// <inheritdoc cref="RenameAgentAsync" path="/param"/>
    /// <param name="machineId">This machine, kept on the version the rename stores, as a push's is (registry#215); <see cref="Guid.Empty"/> sends none.</param>
    Task<RegistryRename> RenameAgentSettingNameAsync(
        Uri registry, string accessToken, string name, Guid? projectId, string newName, CancellationToken cancellationToken, Guid machineId = default) =>
        Task.FromResult(new RegistryRename(null, null, false, "This registry client cannot rename agents that way."));

    /// <summary>Asks the registry which of the caller's agents <paramref name="name"/> means (<c>GET /v1/agents/lookup</c>, capability <c>name-lookup</c>).</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The exact name.</param>
    /// <param name="personal">Consider the personal agent of that name.</param>
    /// <param name="projectId">Consider that project's agent of that name; <c>null</c> for none.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <remarks>As <see cref="IRegistryApi.LookupSkillAsync"/>: ask with at least one scope, since none means every scope.</remarks>
    Task<NameLookupResult<RegistryAgent>> LookupAgentAsync(
        Uri registry, string accessToken, string name, bool personal, Guid? projectId, CancellationToken cancellationToken) =>
        Task.FromResult(NameLookupResult<RegistryAgent>.Failed("This registry client cannot look agents up by name."));

    /// <summary>The file a new agent named <paramref name="name"/> starts from (<c>GET /v1/agents/template</c>, capability <c>create-templates</c>).</summary>
    /// <returns>The text, or why not; <see cref="ApiResult{T}.Refused"/> when the registry refuses the name.</returns>
    Task<ApiResult<string>> GetAgentTemplateAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<string>.Fail("This registry client cannot read templates."));

    /// <summary>Deletes the caller's agent with every version (<c>DELETE /v1/agents/{name}</c>); the registry remembers the name.</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The agent's exact name, or its id (<see cref="RegistryAgent.Route"/>), which names it wherever it is.</param>
    /// <param name="projectId">The agent's project; <c>null</c> for the personal agent of that name, and with an id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    Task<ApiResult<bool>> DeleteAgentAsync(Uri registry, string accessToken, string name, Guid? projectId, CancellationToken cancellationToken);
}

/// <summary>One version of an agent as the registry serves it, with its file.</summary>
/// <remarks>Read with <c>redacted=true</c>, <see cref="Content"/> may not hash to <see cref="ContentHash"/>, which is always the stored file's.</remarks>
internal sealed record RemoteAgentContent
{
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("projectId")] public Guid? ProjectId { get; init; }
    [JsonPropertyName("version")] public int Version { get; init; }
    [JsonPropertyName("description")] public string? Description { get; init; }

    /// <summary>The file's path relative to the agents folder, as it was pushed.</summary>
    [JsonPropertyName("path")] public string Path { get; init; } = "";

    [JsonPropertyName("contentHash")] public string ContentHash { get; init; } = "";
    [JsonPropertyName("pushedAt")] public DateTimeOffset PushedAt { get; init; }

    /// <summary>True when the registry replaced known secrets in <see cref="Content"/> with markers.</summary>
    [JsonPropertyName("redacted")] public bool Redacted { get; init; }

    /// <summary>The file's bytes (base64 in JSON).</summary>
    [JsonPropertyName("content")] public byte[] Content { get; init; } = [];

    /// <summary>Where this version came from (registry ADR 0012); <c>null</c> from a registry without <c>version-provenance</c>.</summary>
    [JsonPropertyName("provenance")] public RegistryProvenance? Provenance { get; init; }
}

/// <summary>One agent in the caller's registry, described by its current version.</summary>
/// <param name="Name">The agent's name, unique per user within its project (or among personal agents).</param>
/// <param name="Version">The current version number.</param>
/// <param name="ContentHash">The uppercase hex SHA-256 of the current version's file; compare ignoring case.</param>
/// <param name="ProjectId">The agent's project; <c>null</c> for a personal agent.</param>
/// <param name="ProjectName">That project's display name.</param>
/// <param name="FirstVersion">1, or above it for an agent that reused a removed agent's name.</param>
/// <param name="Description">The current version's description.</param>
/// <param name="Path">The current version's file path relative to the agents folder, with <c>/</c> separators, as it was pushed.</param>
/// <remarks>
/// <c>Id</c> is the agent's own id (registry ADR 0009), which a rename or a move to another project keeps; <c>null</c> from a
/// registry older than <c>agent-ids</c>. <c>Provenance</c> is where the current version came from (registry ADR 0012); <c>null</c>
/// from a registry older than <c>version-provenance</c>.
/// </remarks>
internal sealed record RegistryAgent(
    string Name, int Version, string ContentHash, Guid? ProjectId, string? ProjectName, int FirstVersion, string? Description = null, string? Path = null,
    Guid? Id = null, RegistryProvenance? Provenance = null)
{
    /// <summary>How a rename or delete names it in the route: its id when the registry gave one, else its name.</summary>
    public string Route => Id?.ToString() ?? Name;

    /// <summary>The <c>projectId</c> a rename or delete sends: none with an id, which names the agent wherever it is.</summary>
    public Guid? RouteProjectId => Id is null ? ProjectId : null;
}

/// <summary>An agent name the caller deleted or renamed away.</summary>
internal sealed record RegistryRemovedAgent(string Name, Guid? ProjectId, int LastVersion, string? RenamedTo, bool Replaced = false)
{
    /// <summary>Each version the agent had under this name, with its content hash; empty from a registry that does not say.</summary>
    /// <remarks>Sent by a registry that lists <c>agent-tombstone-hashes</c>; empty for an agent it deleted before it kept them.</remarks>
    public IReadOnlyList<RegistryRemovedAgentVersion> Versions { get; init; } = [];
}

/// <summary>One version of a removed agent, as the registry's list names it.</summary>
/// <param name="Version">The version number.</param>
/// <param name="ContentHash">Its uppercase hex SHA-256 of the file's bytes; compare with <c>AgentPushService.Hash</c> ignoring case.</param>
internal sealed record RegistryRemovedAgentVersion(int Version, string ContentHash);

/// <summary>The result of listing agents: the agents and removed names, or why they could not be listed.</summary>
/// <param name="Agents">The caller's agents; <c>null</c> when the request failed.</param>
/// <param name="Removed">The names the caller deleted or renamed away.</param>
/// <param name="Error">Why the request failed; <c>null</c> on success.</param>
internal sealed record RegistryAgentList(IReadOnlyList<RegistryAgent>? Agents, IReadOnlyList<RegistryRemovedAgent> Removed, string? Error)
{
    /// <summary>
    /// The removal of the agent <paramref name="name"/> in <paramref name="projectId"/> that a copy last synced at
    /// <paramref name="syncedVersion"/> came from; <c>null</c> when that copy is not of a removed agent.
    /// </summary>
    /// <remarks>The registry's own rule, as <see cref="RegistrySkillList.RemovalOf"/>: a copy synced at a version from 1 up to the last one.</remarks>
    public RegistryRemovedAgent? RemovalOf(string name, Guid? projectId, int? syncedVersion)
    {
        if (syncedVersion is not { } synced || synced < 1)
            return null;

        if (Agents?.FirstOrDefault(a => a.ProjectId == projectId && string.Equals(a.Name, name, StringComparison.Ordinal)) is { } live)
            return synced < live.FirstVersion ? new RegistryRemovedAgent(live.Name, projectId, live.FirstVersion - 1, null, Replaced: true) : null;

        return Removed.FirstOrDefault(r => r.ProjectId == projectId && string.Equals(r.Name, name, StringComparison.Ordinal) && synced <= r.LastVersion);
    }

    /// <summary>
    /// The agent named <paramref name="name"/> removed in <paramref name="projectId"/> that had a version whose content hash
    /// is <paramref name="hash"/>, with that version: what a copy no sync record vouches for is a copy of. <c>null</c> when none.
    /// </summary>
    /// <param name="name">The copy's agent name (its <c>name:</c> line).</param>
    /// <param name="projectId">The copy's scope: its folder's project, or <c>null</c> for a personal agent.</param>
    /// <param name="hash">The copy's SHA-256 over its file's bytes, as the registry computes it; compared ignoring case.</param>
    /// <remarks>
    /// The agents' copy of <see cref="RegistrySkillList.CopiesOf"/> (cli#141): a copy whose bytes equal a version of a
    /// removed agent is that agent at that version, however it got here. Never matches from a registry without
    /// <c>agent-tombstone-hashes</c>, which sends no hashes. When two versions share the hash (a change undone), the later
    /// one is taken.
    /// </remarks>
    public (RegistryRemovedAgent Removal, int Version)? CopyOf(string name, Guid? projectId, string hash)
    {
        foreach (var removal in Removed.Where(r => r.ProjectId == projectId && string.Equals(r.Name, name, StringComparison.Ordinal)))
        {
            var version = removal.Versions.Where(v => string.Equals(v.ContentHash, hash, StringComparison.OrdinalIgnoreCase))
                .Select(v => v.Version).DefaultIfEmpty(0).Max();
            if (version >= 1 && version <= removal.LastVersion)
                return (removal, version);
        }

        return null;
    }
}

/// <summary>What happened to one agent file.</summary>
internal enum AgentPushStatus
{
    /// <summary>The registry stored a new version.</summary>
    Created,

    /// <summary>The registry already had these bytes as the current version.</summary>
    Unchanged,

    /// <summary>Not uploaded, or refused by the registry (no name, too large, not the creator); see the message.</summary>
    Refused,

    /// <summary>Not uploaded because an identical file with the same name and scope was.</summary>
    Skipped,

    /// <summary>Not uploaded because a different file with the same name and scope was: the registry holds one per name.</summary>
    Conflict,

    /// <summary>Refused as stale: changed here and in the registry since this copy synced. Version is the registry's current one.</summary>
    Stale,

    /// <summary>Not backed up because the agent this copy synced as was deleted or renamed in the registry since. Version is its last one.</summary>
    Removed,

    /// <summary>Not uploaded: its checkout is not on the repo's default branch, the only branch project agents sync from (cli#78).</summary>
    OffDefaultBranch,

    /// <summary>The upload could not complete (unreachable registry, unreadable file, server error).</summary>
    Failed,
}

/// <summary>The outcome of sending one agent to the registry.</summary>
/// <param name="Status">What happened.</param>
/// <param name="Version">The current version after the push, the registry's current one for a stale refusal, or the removed agent's last one.</param>
/// <param name="Message">Why it was refused, skipped, stale or failed, or a note on a success; <c>null</c> otherwise.</param>
/// <param name="ProjectId">The project the registry filed a project agent under.</param>
/// <param name="ProjectName">That project's display name.</param>
/// <param name="Remembered">True when a refusal was answered from the ledger without asking the registry again.</param>
/// <param name="RenamedTo">For a removal by rename, the agent's name now.</param>
/// <param name="LeftProject">
/// For a project agent the registry filed under <paramref name="ProjectId"/> although its copy last synced as an agent of
/// another project, that other project: the copy was pulled while its folder was linked there, and changed after an unlink.
/// <c>null</c> otherwise.
/// </param>
internal sealed record AgentPushOutcome(
    AgentPushStatus Status, int? Version, string? Message, Guid? ProjectId = null, string? ProjectName = null, bool Remembered = false,
    string? RenamedTo = null, Guid? LeftProject = null)
{
    /// <summary>True when the agent is now safely in the registry.</summary>
    public bool Succeeded => Status is AgentPushStatus.Created or AgentPushStatus.Unchanged;
}
