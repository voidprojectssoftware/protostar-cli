using Protostar.Cli.Auth;
using Protostar.Cli.Projects;

namespace Protostar.Cli.Registry;

/// <summary>
/// The registry's authenticated <c>/v1</c> API, as the CLI uses it.
/// </summary>
/// <remarks>
/// Kept behind an interface so services that call the registry (skill push, the capture hook) are
/// tested with an in-memory fake instead of a running registry. Implementations never throw for an
/// unreachable registry or a refused request; those come back as typed results.
/// </remarks>
internal interface IRegistryApi
{
    /// <summary>
    /// Reads the registry's <c>/v1/meta</c> document.
    /// </summary>
    /// <returns>The metadata, or <c>null</c> when the registry is unreachable or did not answer with it.</returns>
    Task<RegistryMeta?> GetMetaAsync(Uri registry, CancellationToken cancellationToken);

    /// <summary>
    /// Uploads one skill's files to <c>POST /v1/skills</c>.
    /// </summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The skill's name, used by the registry only when its SKILL.md declares none.</param>
    /// <param name="files">Every file in the skill, with paths relative to the skill's root.</param>
    /// <param name="project">The project folder a project skill lives in; <c>null</c> for a global skill.</param>
    /// <param name="baseVersion">
    /// The registry version this copy was last synced from, 0 when it never synced one, or <c>null</c> to send none.
    /// </param>
    /// <param name="machineId">This machine (<see cref="Sessions.IMachineIdentity"/>), sent as <c>machineId</c> so the registry credits a version pushed just after a session to that session only when it came from the session's machine (registry#96); <see cref="Guid.Empty"/> sends none. A registry from before that ignores it.</param>
    /// <param name="cancellationToken">Cancels the upload.</param>
    /// <remarks>
    /// A registry from before project skills ignores <paramref name="project"/> and files the skill as global,
    /// so the registry must be upgraded before a CLI that sends it. With a base the registry refuses a push that
    /// is not based on its current version, answering <see cref="SkillPushStatus.Stale"/> with the current version
    /// in <see cref="SkillPushOutcome.Version"/>; a registry from before that rule ignores the base.
    /// </remarks>
    Task<SkillPushOutcome> PushSkillAsync(
        Uri registry,
        string accessToken,
        string name,
        IReadOnlyList<SkillUploadFile> files,
        SkillProject? project,
        int? baseVersion,
        Guid machineId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Lists every one of the caller's skills, global and project, from <c>GET /v1/skills?includeProjects=true</c>,
    /// each described by its current version.
    /// </summary>
    Task<RegistrySkillList> ListSkillsAsync(Uri registry, string accessToken, CancellationToken cancellationToken);

    /// <summary>
    /// Downloads one version of the caller's skill, files included, from <c>GET /v1/skills/{name}/files</c>.
    /// </summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The skill's exact name, as <see cref="ListSkillsAsync"/> reported it.</param>
    /// <param name="projectId">The skill's project, as <see cref="ListSkillsAsync"/> reported it; <c>null</c> for a global skill.</param>
    /// <param name="version">The version to fetch; <c>null</c> for the current version.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    Task<RegistrySkillDownload> GetSkillFilesAsync(
        Uri registry,
        string accessToken,
        string name,
        Guid? projectId,
        int? version,
        CancellationToken cancellationToken);

    /// <summary>Renames the caller's skill through <c>POST /v1/skills/{name}/rename</c>, keeping its version history.</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The skill's exact current name, or its id (<see cref="RegistrySkill.Route"/>), which names it wherever it is.</param>
    /// <param name="projectId">The skill's project; <c>null</c> for a global skill, and with an id.</param>
    /// <param name="newName">The name it takes.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The skill's name afterwards, or the registry's reason (a 409 when the name is taken).</returns>
    Task<ApiResult<string>> RenameSkillAsync(
        Uri registry, string accessToken, string name, Guid? projectId, string newName, CancellationToken cancellationToken);

    /// <summary>Deletes the caller's skill, with every version, through <c>DELETE /v1/skills/{name}</c>.</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The skill's exact name, or its id (<see cref="RegistrySkill.Route"/>), which names it wherever it is.</param>
    /// <param name="projectId">The skill's project; <c>null</c> for a global skill, and with an id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    Task<ApiResult<bool>> DeleteSkillAsync(Uri registry, string accessToken, string name, Guid? projectId, CancellationToken cancellationToken);

    /// <summary>Asks the registry which of the caller's skills <paramref name="name"/> means (<c>GET /v1/skills/lookup</c>, capability <c>name-lookup</c>).</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The exact name.</param>
    /// <param name="global">Consider the global skill of that name.</param>
    /// <param name="projectId">Consider that project's skill of that name; <c>null</c> for none.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <remarks>
    /// The registry never picks (registry ADR 0005): more than one skill of the name in the scopes asked is
    /// <see cref="NameLookupOutcome.Ambiguous"/>, with every one as a candidate. Ask with at least one scope: none means every scope.
    /// </remarks>
    Task<NameLookupResult<RegistrySkill>> LookupSkillAsync(
        Uri registry, string accessToken, string name, bool global, Guid? projectId, CancellationToken cancellationToken) =>
        Task.FromResult(NameLookupResult<RegistrySkill>.Failed("This registry client cannot look skills up by name."));

    /// <summary>Renames the caller's skill and has the registry set its SKILL.md <c>name:</c> line in the same step (capability <c>rename-rewrites-name</c>).</summary>
    /// <remarks>
    /// <c>POST /v1/skills/{id}/rename</c> with <c>rewriteName: true</c>. The registry stores the current version with the line set
    /// as the next version, so no download and push again is needed. A push landing during it is refused with nothing changed
    /// (<see cref="RegistryRename.Stale"/>).
    /// </remarks>
    /// <inheritdoc cref="RenameSkillAsync" path="/param"/>
    /// <param name="machineId">This machine, kept on the version the rename stores, as a push's is (registry#215); <see cref="Guid.Empty"/> sends none.</param>
    Task<RegistryRename> RenameSkillSettingNameAsync(
        Uri registry, string accessToken, string name, Guid? projectId, string newName, CancellationToken cancellationToken, Guid machineId = default) =>
        Task.FromResult(new RegistryRename(null, null, false, "This registry client cannot rename skills that way."));

    /// <summary>The SKILL.md a new skill named <paramref name="name"/> starts from (<c>GET /v1/skills/template</c>, capability <c>create-templates</c>).</summary>
    /// <returns>The text, or why not; <see cref="ApiResult{T}.Refused"/> when the registry refuses the name.</returns>
    Task<ApiResult<string>> GetSkillTemplateAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<string>.Fail("This registry client cannot read templates."));
}

/// <summary>The project folder a project skill is pushed from, for the registry to resolve to a project.</summary>
/// <param name="MachineId">This machine's id, which keys a folder outside git.</param>
/// <param name="Facts">The project folder's facts, from the one resolver sessions also use.</param>
internal sealed record SkillProject(Guid MachineId, ProjectFacts Facts);

/// <summary>One skill in the caller's registry, described by its current version.</summary>
/// <param name="Name">The skill's name, unique per user within its project (or among global skills).</param>
/// <param name="Description">The current version's description; <c>null</c> when omitted.</param>
/// <param name="Version">The current version number.</param>
/// <param name="ContentHash">The registry's content hash; compare with <c>SkillFileReader.RegistryHash</c>.</param>
/// <param name="UpdatedAt">When the current version was pushed.</param>
/// <param name="ProjectId">The project the skill belongs to; <c>null</c> for a global skill.</param>
/// <param name="ProjectName">That project's display name; <c>null</c> for a global skill.</param>
/// <param name="FirstVersion">
/// The skill's first version: 1, or above it for a skill that reused the name of a skill removed from the registry
/// (registry#58), whose versions follow the removed skill's. 1 from a registry that does not say.
/// </param>
/// <remarks>
/// <c>Id</c> is the skill's own id (registry ADR 0009), which a rename or a move to another project keeps; <c>null</c> from a
/// registry older than <c>skill-ids</c>. <c>Provenance</c> is where the current version came from (registry ADR 0012); <c>null</c>
/// from a registry older than <c>version-provenance</c>.
/// </remarks>
internal sealed record RegistrySkill(
    string Name, string? Description, int Version, string ContentHash, DateTimeOffset UpdatedAt, Guid? ProjectId = null, string? ProjectName = null,
    int FirstVersion = 1, Guid? Id = null, RegistryProvenance? Provenance = null)
{
    /// <summary>How a rename or delete names it in the route: its id when the registry gave one, else its name.</summary>
    public string Route => Id?.ToString() ?? Name;

    /// <summary>The <c>projectId</c> a rename or delete sends: none with an id, which names the skill wherever it is.</summary>
    public Guid? RouteProjectId => Id is null ? ProjectId : null;
}

/// <summary>The result of listing skills: the skills, or why they could not be listed.</summary>
/// <param name="Skills">The caller's skills; <c>null</c> when the request failed.</param>
/// <param name="Error">Why the request failed; <c>null</c> on success.</param>
/// <param name="Removed">
/// The skill names the caller deleted or renamed away (registry#58); empty from a registry that does not remember them.
/// </param>
internal sealed record RegistrySkillList(IReadOnlyList<RegistrySkill>? Skills, string? Error, IReadOnlyList<RegistryRemovedSkill>? Removed = null)
{
    /// <summary>
    /// The removal of the registry skill <paramref name="name"/> in <paramref name="projectId"/> that a copy last synced at
    /// <paramref name="syncedVersion"/> came from; <c>null</c> when that copy is not of a removed skill.
    /// </summary>
    /// <remarks>
    /// The registry's own rule (it refuses such a push): a copy that synced a version from 1 up to the removed skill's last
    /// version is a copy of it. A copy that never synced a version (0), or whose record predates versions (<c>null</c>), is not.
    /// When a new skill has taken the name since, the registry no longer lists the removal, but the new skill's versions
    /// start after the removed skill's, so a copy synced below its first version is still a copy of the removed skill
    /// (<see cref="RegistryRemovedSkill.Replaced"/>).
    /// </remarks>
    public RegistryRemovedSkill? RemovalOf(string name, Guid? projectId, int? syncedVersion)
    {
        if (syncedVersion is not { } synced || synced < 1)
            return null;

        // A skill of that name now, numbered after the copy's version, reused the name of the skill the copy came from.
        if (Skills?.FirstOrDefault(s => s.ProjectId == projectId && string.Equals(s.Name, name, StringComparison.Ordinal)) is { } live)
            return synced < live.FirstVersion ? new RegistryRemovedSkill(live.Name, projectId, live.FirstVersion - 1, null, Replaced: true) : null;

        return Removed?.FirstOrDefault(r => r.ProjectId == projectId && string.Equals(r.Name, name, StringComparison.Ordinal) && synced <= r.LastVersion);
    }

    /// <summary>
    /// The removed skills named <paramref name="name"/>, in any scope, that had a version whose content hash is
    /// <paramref name="registryHash"/>, each with that version: what a copy no sync record vouches for could be a copy of.
    /// </summary>
    /// <param name="name">The copy's skill name.</param>
    /// <param name="registryHash">The copy's content hash as the registry computes it (<c>SkillFileReader.RegistryHash</c>).</param>
    /// <remarks>
    /// A copy whose bytes equal a version of a removed skill is that skill, however it got here (a restored backup, dotfiles,
    /// a lost sync history), so it is treated as having synced that version (cli#128). Only the registry's own hashes are
    /// compared; nothing is uploaded to ask. Empty from a registry that does not send the hashes (before
    /// <c>skill-tombstone-hashes</c>), so such a copy is pushed as a new skill as before. When two versions share the hash
    /// (a change undone), the later one is taken.
    /// </remarks>
    public IEnumerable<(RegistryRemovedSkill Removal, int Version)> CopiesOf(string name, string registryHash) =>
        (Removed ?? [])
            .Where(r => string.Equals(r.Name, name, StringComparison.Ordinal))
            .Select(r => (Removal: r, Version: r.Versions.Where(v => string.Equals(v.ContentHash, registryHash, StringComparison.OrdinalIgnoreCase))
                .Select(v => v.Version).DefaultIfEmpty(0).Max()))
            .Where(m => m.Version >= 1 && m.Version <= m.Removal.LastVersion);
}

/// <summary>A skill name the caller deleted or renamed away in the registry.</summary>
/// <param name="Name">The removed name.</param>
/// <param name="ProjectId">Its project; <c>null</c> for a global skill.</param>
/// <param name="LastVersion">The skill's last version under that name: copies synced at or below it are copies of it.</param>
/// <param name="RenamedTo">The skill's name now, when it was renamed; <c>null</c> when it was deleted.</param>
/// <param name="Replaced">True when a new, unrelated skill has taken the name since.</param>
internal sealed record RegistryRemovedSkill(string Name, Guid? ProjectId, int LastVersion, string? RenamedTo, bool Replaced = false)
{
    /// <summary>Each version the skill had under this name, with its content hash; empty from a registry that does not say.</summary>
    public IReadOnlyList<RegistryRemovedVersion> Versions { get; init; } = [];
}

/// <summary>One version of a removed skill, as the registry's list names it.</summary>
/// <param name="Version">The version number.</param>
/// <param name="ContentHash">Its content hash; compare with <c>SkillFileReader.RegistryHash</c>.</param>
internal sealed record RegistryRemovedVersion(int Version, string ContentHash);

/// <summary>One version of a skill with every file's bytes.</summary>
/// <remarks><paramref name="Provenance"/> is where the version came from; <c>null</c> from a registry from before <c>version-provenance</c>.</remarks>
internal sealed record RegistrySkillContent(
    string Name, int Version, string ContentHash, IReadOnlyList<RegistrySkillFile> Files, RegistryProvenance? Provenance = null);

/// <summary>One downloaded file.</summary>
/// <param name="RelativePath">The path relative to the skill root, as the registry sent it (not yet validated).</param>
/// <param name="Sha256">The registry's hex SHA-256 of <paramref name="Content"/>.</param>
/// <param name="Content">The file's bytes.</param>
/// <param name="Binary">In a redacted read, true for a file that is not UTF-8 text, whose content the registry left out.</param>
internal sealed record RegistrySkillFile(string RelativePath, string Sha256, byte[] Content, bool Binary = false);

/// <summary>The result of downloading a skill version.</summary>
/// <param name="Content">The version; <c>null</c> when the request failed.</param>
/// <param name="Error">Why the request failed; <c>null</c> on success.</param>
internal sealed record RegistrySkillDownload(RegistrySkillContent? Content, string? Error);

/// <summary>One file of a skill being uploaded.</summary>
/// <param name="RelativePath">The path relative to the skill's root, with <c>/</c> separators.</param>
/// <param name="Content">The file's bytes.</param>
internal sealed record SkillUploadFile(string RelativePath, byte[] Content);

/// <summary>What happened to one skill sent to the registry.</summary>
internal enum SkillPushStatus
{
    /// <summary>The registry stored a new version.</summary>
    Created,

    /// <summary>The registry already had this exact content as the current version; nothing was stored.</summary>
    Unchanged,

    /// <summary>The registry refused the skill (not its creator, too large, invalid); see the message.</summary>
    Refused,

    /// <summary>The skill was not uploaded because an identical skill of the same name was.</summary>
    Skipped,

    /// <summary>
    /// The skill was not uploaded because a different skill of the same name and scope was, and the registry
    /// holds one skill per name in each scope.
    /// </summary>
    Conflict,

    /// <summary>
    /// The registry refused the push as stale: the skill changed in the registry (from another machine) after this
    /// copy last synced, and changed here too. Nothing was stored; <see cref="SkillPushOutcome.Version"/> is the
    /// registry's current version.
    /// </summary>
    Stale,

    /// <summary>
    /// Not backed up because the registry skill this copy last synced as was deleted or renamed in the registry since
    /// (from any machine): pushing it would bring the skill back. Nothing was stored. <see cref="SkillPushOutcome.Version"/>
    /// is the removed skill's last version, and <see cref="SkillPushOutcome.RenamedTo"/> its name now for a rename.
    /// </summary>
    Removed,

    /// <summary>
    /// Not uploaded because its checkout is not on the repo's default branch, the only branch project skills sync from
    /// (cli#78). Nothing was sent; the message names both branches.
    /// </summary>
    OffDefaultBranch,

    /// <summary>The upload could not complete (unreachable registry, unreadable files, server error).</summary>
    Failed,
}

/// <summary>The outcome of sending one skill to the registry.</summary>
/// <param name="Status">What happened.</param>
/// <param name="Version">
/// The registry's current version number after the push, or the removed skill's last version when
/// <see cref="SkillPushStatus.Removed"/>; <c>null</c> unless created, unchanged, stale or removed.
/// </param>
/// <param name="Message">Why a skill was refused, skipped, stale or failed, or a note on a success (such as what it replaced); <c>null</c> otherwise.</param>
/// <param name="ProjectId">The project the registry filed a project skill under; <c>null</c> for a global skill.</param>
/// <param name="ProjectName">That project's display name; <c>null</c> for a global skill.</param>
/// <param name="Remembered">
/// True for a <see cref="SkillPushStatus.Stale"/> answered from the ledger without asking the registry, because the
/// registry already refused this exact content; the capture hook does not log it again.
/// </param>
/// <param name="RenamedTo">For a <see cref="SkillPushStatus.Removed"/> rename, the skill's name in the registry now; <c>null</c> otherwise.</param>
/// <param name="LeftProject">
/// For a project skill the registry filed under <paramref name="ProjectId"/> although its copy last synced as a skill of
/// another project, that other project: the copy was pulled while its folder was linked there, and changed after an
/// unlink (cli#129). <c>null</c> otherwise.
/// </param>
internal sealed record SkillPushOutcome(
    SkillPushStatus Status, int? Version, string? Message, Guid? ProjectId = null, string? ProjectName = null, bool Remembered = false,
    string? RenamedTo = null, Guid? LeftProject = null)
{
    /// <summary>True when the skill is now safely in the registry.</summary>
    public bool Succeeded => Status is SkillPushStatus.Created or SkillPushStatus.Unchanged;
}
