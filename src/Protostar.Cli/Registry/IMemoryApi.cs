using System.Text.Json.Serialization;
using Protostar.Cli.Projects;

namespace Protostar.Cli.Registry;

/// <summary>The registry's memory endpoints, as the CLI uses them.</summary>
/// <remarks>Never throws for an unreachable registry or a refused request; those come back as <see cref="ApiResult{T}.Error"/>.</remarks>
internal interface IMemoryApi
{
    /// <summary><c>POST /v1/memory</c>: backs up the changed and deleted files of one project folder.</summary>
    /// <param name="facts">The checkout's facts; <c>null</c> for memory nobody can place, filed by <paramref name="harnessFolder"/> alone.</param>
    /// <param name="harnessFolder">
    /// The harness's name for the memory folder, for the <c>memory-stand-in</c> capability (registry ADR 0008): alone, it files the
    /// memory under that folder's stand-in project; with <paramref name="facts"/>, it moves the stand-in's memory to their project.
    /// <c>null</c> otherwise.
    /// </param>
    /// <remarks>A registry that does not know <paramref name="machineId"/> answers with <see cref="ApiResult{T}.MachineUnknown"/> set.</remarks>
    Task<ApiResult<MemoryPushResponse>> PushMemoryAsync(
        Uri registry, string accessToken, Guid machineId, ProjectFacts? facts, IReadOnlyList<MemoryUpload> files, IReadOnlyList<string> deleted,
        MemoryHarnessFolder? harnessFolder, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/memory</c>: the signed-in user's projects that have memory.</summary>
    Task<ApiResult<IReadOnlyList<RemoteMemoryProject>>> ListMemoryProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/memory/{projectId}</c>: every memory file of the project, with its versions and each machine's copy. No content.</summary>
    Task<ApiResult<RemoteMemoryProjectFiles>> ListMemoryFilesAsync(Uri registry, string accessToken, Guid projectId, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/memory/{projectId}/content</c>: every memory file of the project with its current version's bytes.</summary>
    /// <remarks>A registry from before memories pull answers with an error that says to update it.</remarks>
    Task<ApiResult<RemoteMemoryContent>> GetMemoryContentAsync(Uri registry, string accessToken, Guid projectId, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/memory/{projectId}/content?redacted=true</c>: the project's memory files, or the one at <paramref name="path"/>, with secrets redacted.</summary>
    /// <param name="version">That version of <paramref name="path"/>, which it needs; <c>null</c> for the current one.</param>
    /// <remarks>
    /// For reading memory as an agent should (registry#13); a pull needs the stored bytes and uses
    /// <see cref="GetMemoryContentAsync"/>. Callers check the <c>memory-redacted-read</c> capability first, because a
    /// registry without it ignores the parameter and sends the stored bytes. An unknown project or path comes back
    /// with <see cref="ApiResult{T}.MemoryUnknown"/> set.
    /// </remarks>
    Task<ApiResult<RemoteMemoryContent>> GetRedactedMemoryContentAsync(
        Uri registry, string accessToken, Guid projectId, string? path, int? version, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/memory/{projectId}/content?path=</c>: one memory file's current version, its stored bytes.</summary>
    /// <remarks>What <c>memories edit</c> opens: never the redacted text, which would save markers over real values. An unknown project or path comes back with <see cref="ApiResult{T}.MemoryUnknown"/> set.</remarks>
    Task<ApiResult<RemoteMemoryFile>> GetMemoryFileAsync(Uri registry, string accessToken, Guid projectId, string path, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/memories/{id}</c>: where the memory file <paramref name="id"/> names is filed now (registry ADR 0009).</summary>
    /// <remarks>
    /// Needs the <c>memory-file-ids</c> capability. An id the file absorbed when a stand-in was replaced finds it too, and the
    /// answer's <see cref="RemoteMemoryFileLocation.Id"/> is then the file's own. An id the user has no file by comes back with
    /// <see cref="ApiResult{T}.MemoryUnknown"/> set.
    /// </remarks>
    Task<ApiResult<RemoteMemoryFileLocation>> LocateMemoryFileAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/memory/{projectId}/pulled</c>: records the files one checkout took in a pull, each at the version it downloaded.</summary>
    /// <param name="facts">The checkout's facts, which name the folder its copy is filed by, as for a push.</param>
    /// <remarks>
    /// Needs the <c>memory-pulled-copies</c> capability, and a token that may write. The registry records only a file's
    /// current version, so a report racing a newer push records nothing for that file and the next pull reports again.
    /// </remarks>
    Task<ApiResult<bool>> RecordPulledMemoryAsync(
        Uri registry, string accessToken, Guid machineId, Guid projectId, ProjectFacts facts, IReadOnlyList<PulledMemoryFile> files,
        CancellationToken cancellationToken);

    /// <summary><c>PUT /v1/memory/{projectId}/files</c>: creates (<paramref name="baseVersion"/> <c>null</c>) or edits one memory file.</summary>
    /// <remarks>Needs the <c>memory-write</c> capability. A refusal the registry explains (a stale base, a path in use) comes back as an answer, not an error.</remarks>
    Task<ApiResult<MemoryWriteAnswer>> WriteMemoryFileAsync(
        Uri registry, string accessToken, Guid machineId, Guid projectId, string path, byte[] content, int? baseVersion, CancellationToken cancellationToken);

    /// <summary><c>DELETE /v1/memory/{projectId}/files?path=</c>: deletes one memory file for every machine, keeping its versions or, with <paramref name="allVersions"/>, erasing them.</summary>
    /// <remarks>Needs the <c>memory-delete</c> capability and a token that may write. An unknown project or path comes back with <see cref="ApiResult{T}.MemoryUnknown"/> set.</remarks>
    Task<ApiResult<MemoryDeleteAnswer>> DeleteMemoryFileAsync(
        Uri registry, string accessToken, Guid projectId, string path, bool allVersions, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/memories/{id}/move</c>: moves one memory file to another project, keeping its id (registry#161).</summary>
    /// <remarks>
    /// Needs the <c>memory-move</c> capability and a token that may write. A path the project already has comes back as an
    /// answer with <see cref="MemoryMoveAnswer.TakenBy"/> set, not an error; an unknown file or project with
    /// <see cref="ApiResult{T}.MemoryUnknown"/> set.
    /// </remarks>
    Task<ApiResult<MemoryMoveAnswer>> MoveMemoryFileAsync(
        Uri registry, string accessToken, Guid id, string project, string? path, bool merge, CancellationToken cancellationToken);

    /// <summary>The most files one <see cref="GetMemoryRelationsAsync"/> request may ask about (the registry's limit).</summary>
    const int MaxRelationFiles = 1000;

    /// <summary><c>POST /v1/memories/relations</c>: how each copy's base stands against the registry's current version of its file.</summary>
    /// <param name="files">At most <see cref="MaxRelationFiles"/> copies, each a path, the version it last synced (0 for none) and the file id it synced as.</param>
    /// <returns>One answer per copy, in the order asked.</returns>
    /// <remarks>Needs the <c>memory-base-relations</c> capability (registry#133). A read-only token may ask.</remarks>
    Task<ApiResult<IReadOnlyList<MemoryRelationAnswer>>> GetMemoryRelationsAsync(
        Uri registry, string accessToken, Guid projectId, IReadOnlyList<MemoryRelationQuestion> files, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/memories/template?path=</c>: the text a new memory note at <paramref name="path"/> starts from.</summary>
    /// <remarks>
    /// Needs the <c>memory-template</c> capability (registry#133). A path that cannot name a memory file comes back with
    /// <see cref="ApiResult{T}.Refused"/> set and the registry's title as the error.
    /// </remarks>
    Task<ApiResult<string>> GetMemoryTemplateAsync(Uri registry, string accessToken, string path, CancellationToken cancellationToken);
}

/// <summary>One copy a memory relations request asks about.</summary>
/// <param name="Path">Its path in the memory folder.</param>
/// <param name="BaseVersion">The version it last synced; 0 when it has none.</param>
/// <param name="Id">The file it synced as; <c>null</c> when the ledger does not say.</param>
internal sealed record MemoryRelationQuestion(string Path, int BaseVersion, Guid? Id);

/// <summary>How the registry's current version of a file stands against a copy's base (capability <c>memory-base-relations</c>).</summary>
internal enum MemoryRelation
{
    /// <summary>The current version is the base.</summary>
    Unchanged,

    /// <summary>It was edited from the base, directly or through later versions.</summary>
    BuildsOn,

    /// <summary>The base was edited from it.</summary>
    Older,

    /// <summary>Made without the base, there is no base, or the base was synced as another file.</summary>
    Parallel,

    /// <summary>The project has no file at the path.</summary>
    NotInRegistry,

    /// <summary>The file was erased with every version.</summary>
    Erased,
}

/// <summary>The registry's answer for one copy of a memory relations request.</summary>
internal sealed record MemoryRelationAnswer
{
    [JsonPropertyName("path")] public string Path { get; init; } = "";

    /// <summary>The file's id; <c>null</c> when the registry has none at the path.</summary>
    [JsonPropertyName("id")] public Guid? Id { get; init; }

    [JsonPropertyName("relation")] public MemoryRelation Relation { get; init; }

    [JsonPropertyName("currentVersion")] public int? CurrentVersion { get; init; }

    /// <summary>Whether the file is deleted for every machine.</summary>
    [JsonPropertyName("deletedEverywhere")] public bool DeletedEverywhere { get; init; }
}

/// <summary>What the registry answered to a memories move.</summary>
internal sealed record MemoryMoveAnswer
{
    /// <summary>The file's id now: its own, or after a merge the id of the file it went into, which its own id now reads.</summary>
    [JsonPropertyName("id")] public Guid Id { get; init; }

    /// <summary>Where it was.</summary>
    [JsonPropertyName("from")] public MemoryMoveOrigin? From { get; init; }

    [JsonPropertyName("projectId")] public Guid ProjectId { get; init; }
    [JsonPropertyName("projectName")] public string ProjectName { get; init; } = "";
    [JsonPropertyName("path")] public string Path { get; init; } = "";

    /// <summary>Whether it was merged into a file already at the path.</summary>
    [JsonPropertyName("merged")] public bool Merged { get; init; }

    /// <summary>Set when nothing moved because the project already has a file at the path: that file's id.</summary>
    [JsonIgnore] public Guid? TakenBy { get; init; }

    /// <summary>The registry's words for a refusal; <c>null</c> when it moved.</summary>
    [JsonIgnore] public string? Reason { get; init; }
}

/// <summary>Where a moved memory file was.</summary>
internal sealed record MemoryMoveOrigin
{
    [JsonPropertyName("projectId")] public Guid ProjectId { get; init; }
    [JsonPropertyName("projectName")] public string ProjectName { get; init; } = "";
    [JsonPropertyName("path")] public string Path { get; init; } = "";
}

/// <summary>What the registry answered to a memories delete.</summary>
internal sealed record MemoryDeleteAnswer
{
    /// <summary><c>deleted</c> (versions kept), <c>erased</c> (every version removed), or <c>unchanged</c> (it already was).</summary>
    [JsonPropertyName("change")] public string Change { get; init; } = "";

    /// <summary>How many versions the file keeps after a delete, or how many were erased.</summary>
    [JsonPropertyName("versions")] public int Versions { get; init; }
}

/// <summary>What the registry answered to a memory write.</summary>
/// <param name="Refusal">Why it stored nothing; <see cref="MemoryWriteRefusal.None"/> when it took the write.</param>
/// <param name="Version">The file's current version: the one written, or for a refusal the one there now.</param>
/// <param name="Change"><c>created</c>, <c>versioned</c> or <c>unchanged</c> when taken; <c>null</c> for a refusal.</param>
/// <param name="Message">For a refusal, the registry's reason.</param>
/// <param name="Id">The file's own id (registry ADR 0009) when taken; <c>null</c> for a refusal, or from a registry older than <c>memory-file-ids</c>.</param>
internal sealed record MemoryWriteAnswer(MemoryWriteRefusal Refusal, int Version, string? Change, string? Message = null, Guid? Id = null);

/// <summary>Why the registry refused a memory write it understood.</summary>
internal enum MemoryWriteRefusal
{
    None,

    /// <summary>The base was no longer the current version: it changed elsewhere meanwhile.</summary>
    Stale,

    /// <summary>A create named a path in use.</summary>
    Exists,
}

/// <summary>A project that has memory in the registry.</summary>
internal sealed record RemoteMemoryProject
{
    [JsonPropertyName("projectId")] public Guid ProjectId { get; init; }
    [JsonPropertyName("projectName")] public string ProjectName { get; init; } = "";

    /// <summary>The remote or folder the project was seen from; <c>null</c> from a registry without project names, whose name is the origin.</summary>
    [JsonPropertyName("projectOrigin")] public string? ProjectOrigin { get; init; }

    /// <summary>How many memory files it has, deleted ones included.</summary>
    [JsonPropertyName("files")] public int Files { get; init; }

    /// <summary>Whether it stands in for a memory folder nobody could place (registry ADR 0008), so no checkout of it exists to pull into.</summary>
    /// <remarks>Always false from a registry without <c>memory-stand-in</c>, which has no stand-ins.</remarks>
    [JsonPropertyName("standIn")] public bool StandIn { get; init; }
}

/// <summary>Where a memory file is filed now, as <c>GET /v1/memories/{id}</c> answers.</summary>
internal sealed record RemoteMemoryFileLocation
{
    /// <summary>The file's own id, which differs from the one asked for when that one was absorbed.</summary>
    [JsonPropertyName("id")] public Guid Id { get; init; }
    [JsonPropertyName("projectId")] public Guid ProjectId { get; init; }
    [JsonPropertyName("projectName")] public string ProjectName { get; init; } = "";
    [JsonPropertyName("path")] public string Path { get; init; } = "";
}

/// <summary>A project's memory files without their content, as the registry lists them.</summary>
internal sealed record RemoteMemoryProjectFiles
{
    [JsonPropertyName("projectId")] public Guid ProjectId { get; init; }
    [JsonPropertyName("projectName")] public string ProjectName { get; init; } = "";
    [JsonPropertyName("files")] public IReadOnlyList<RemoteMemoryListedFile> Files { get; init; } = [];
}

/// <summary>One memory file as the registry lists it: what it keeps of it, and which machines sent it.</summary>
internal sealed record RemoteMemoryListedFile
{
    /// <summary>The file's own id (registry ADR 0009); <c>null</c> from a registry without <c>memory-file-ids</c>.</summary>
    [JsonPropertyName("id")] public Guid? Id { get; init; }

    [JsonPropertyName("path")] public string Path { get; init; } = "";

    /// <summary>Every version the registry keeps, oldest first.</summary>
    [JsonPropertyName("versions")] public IReadOnlyList<RemoteMemoryVersion> Versions { get; init; } = [];

    /// <summary>One per machine and folder that has sent the file, or recorded a pull of it.</summary>
    /// <remarks>A machine that only pulled the file has one only when its CLI and the registry record pulls (<c>memory-pulled-copies</c>).</remarks>
    [JsonPropertyName("copies")] public IReadOnlyList<RemoteMemoryCopy> Copies { get; init; } = [];

    /// <summary>When a version was added or a copy changed.</summary>
    [JsonPropertyName("updatedAt")] public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>When the file was deleted from the registry for every machine (<c>memories delete</c>); <c>null</c> while it is not, and from a registry without <c>memory-delete</c>.</summary>
    [JsonPropertyName("deletedAt")] public DateTimeOffset? DeletedAt { get; init; }

    /// <summary>Whether every version was erased (<c>memories delete --all-versions</c>): the file is then a marker with no versions.</summary>
    [JsonPropertyName("erased")] public bool Erased { get; init; }
}

/// <summary>One version of a memory file, as the registry lists it.</summary>
internal sealed record RemoteMemoryVersion
{
    [JsonPropertyName("version")] public int Version { get; init; }

    /// <summary>The machine that sent it; <c>null</c> from a registry that does not say.</summary>
    [JsonPropertyName("machineId")] public Guid? MachineId { get; init; }

    /// <summary>When the registry received it: when its content was written, as no pull or copy record ever moves it; <c>null</c> from a registry that does not say.</summary>
    [JsonPropertyName("createdAt")] public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>When its content was written on the machine that sent it, or <see cref="CreatedAt"/> when that machine did not say (registry#227).</summary>
    /// <remarks><c>null</c> from a registry without <c>memory-written-at</c>.</remarks>
    [JsonPropertyName("writtenAt")] public DateTimeOffset? WrittenAt { get; init; }
}

/// <summary>A project's memory files with their content, as the registry answers it.</summary>
internal sealed record RemoteMemoryContent
{
    [JsonPropertyName("projectId")] public Guid ProjectId { get; init; }
    [JsonPropertyName("projectName")] public string ProjectName { get; init; } = "";
    [JsonPropertyName("files")] public IReadOnlyList<RemoteMemoryFile> Files { get; init; } = [];
}

/// <summary>One memory file's current version, with its bytes.</summary>
internal sealed record RemoteMemoryFile
{
    /// <summary>The file's own id (registry ADR 0009); <c>null</c> from a registry without <c>memory-file-ids</c>.</summary>
    [JsonPropertyName("id")] public Guid? Id { get; init; }

    /// <summary>Its path within the memory folder, with <c>/</c> separators. Checked before anything is written.</summary>
    [JsonPropertyName("path")] public string Path { get; init; } = "";

    [JsonPropertyName("version")] public int Version { get; init; }

    /// <summary>Uppercase hex SHA-256 of <see cref="Content"/>, checked after download.</summary>
    [JsonPropertyName("sha256")] public string Sha256 { get; init; } = "";

    [JsonPropertyName("content")] public byte[] Content { get; init; } = [];

    /// <summary>The machine that first sent this version: whose change it is.</summary>
    /// <remarks><see cref="Guid.Empty"/> from a registry older than protostar-cli#47.</remarks>
    [JsonPropertyName("machineId")] public Guid MachineId { get; init; }

    /// <summary>That machine's name; <c>null</c> once it is no longer registered, or from an older registry.</summary>
    [JsonPropertyName("machineName")] public string? MachineName { get; init; }

    /// <summary>When this version's content was written on the machine that sent it, or when the registry stored it when that machine did not say (registry#227).</summary>
    /// <remarks><c>null</c> from a registry without <c>memory-written-at</c>.</remarks>
    [JsonPropertyName("writtenAt")] public DateTimeOffset? WrittenAt { get; init; }

    /// <summary>Where this version came from as it was then: the machine's name and system (registry ADR 0012).</summary>
    /// <remarks><c>null</c> from a registry without <c>version-provenance</c>; only a machine id for a version from before it.</remarks>
    [JsonPropertyName("provenance")] public RegistryProvenance? Provenance { get; init; }

    /// <summary>Every version of the file with the version it was edited from, so a pull can tell which versions build on the one it has.</summary>
    /// <remarks>Empty from a registry older than protostar-cli#47.</remarks>
    [JsonPropertyName("history")] public IReadOnlyList<RemoteMemoryVersionBase> History { get; init; } = [];

    /// <summary>Whether this is the file's current version, rather than an earlier one asked for by number.</summary>
    [JsonPropertyName("current")] public bool Current { get; init; }

    /// <summary>Whether no machine's copy still has the file.</summary>
    [JsonPropertyName("deletedEverywhere")] public bool DeletedEverywhere { get; init; }

    /// <summary>The copies that deleted the file.</summary>
    [JsonPropertyName("deletedOn")] public IReadOnlyList<RemoteMemoryCopy> DeletedOn { get; init; } = [];
}

/// <summary>One version of a memory file and the version its sender had last synced when it sent it.</summary>
internal sealed record RemoteMemoryVersionBase
{
    [JsonPropertyName("version")] public int Version { get; init; }

    /// <summary><c>null</c> when the sender had no version of the file, or the registry does not know it.</summary>
    [JsonPropertyName("base")] public int? Base { get; init; }
}

/// <summary>One machine's copy of a memory file.</summary>
internal sealed record RemoteMemoryCopy
{
    [JsonPropertyName("machineId")] public Guid MachineId { get; init; }

    /// <summary>The machine's name, or <c>null</c> once it is no longer registered.</summary>
    [JsonPropertyName("machineName")] public string? MachineName { get; init; }

    [JsonPropertyName("folder")] public string Folder { get; init; } = "";

    /// <summary>The version the copy last sent.</summary>
    [JsonPropertyName("version")] public int Version { get; init; }

    /// <summary>When the file was found deleted there; <c>null</c> while it is present.</summary>
    [JsonPropertyName("deletedAt")] public DateTimeOffset? DeletedAt { get; init; }
}

/// <summary>One memory file a pull took: it is in the checkout now at <paramref name="Version"/>.</summary>
/// <param name="Path">Its path within the memory folder, with <c>/</c> separators.</param>
/// <param name="Version">The registry version the pull downloaded.</param>
internal sealed record PulledMemoryFile(string Path, int Version);

/// <summary>A harness memory folder as a push names it: the harness id and the folder's name as the harness wrote it.</summary>
internal sealed record MemoryHarnessFolder(string Harness, string Name);

/// <summary>One memory file to back up.</summary>
/// <param name="Path">Its path within the memory folder, with <c>/</c> separators.</param>
/// <param name="Content">Its bytes.</param>
/// <param name="BaseVersion">The version this machine last synced for the file, which it was edited from; <c>null</c> for a file new here.</param>
/// <param name="Id">
/// The id of the file <paramref name="BaseVersion"/> numbers; a registry with <c>memory-follows-link</c> ignores the base when
/// that is no longer the file at this path (registry#160). <c>null</c> when this machine never learned it.
/// </param>
/// <param name="WrittenAt">
/// When the file was last written here, its modification time, for a registry with <c>memory-written-at</c> (registry#227);
/// <c>null</c> otherwise, and then the request carries no such field.
/// </param>
internal sealed record MemoryUpload(string Path, byte[] Content, int? BaseVersion = null, Guid? Id = null, DateTimeOffset? WrittenAt = null);

/// <summary>What a memories push did, as the registry answers it.</summary>
internal sealed record MemoryPushResponse
{
    [JsonPropertyName("projectId")] public Guid ProjectId { get; init; }
    [JsonPropertyName("projectName")] public string ProjectName { get; init; } = "";

    /// <summary>The folder the registry filed this machine's copy by: the main worktree for git.</summary>
    [JsonPropertyName("folder")] public string Folder { get; init; } = "";

    [JsonPropertyName("files")] public IReadOnlyList<MemoryFileOutcome> Files { get; init; } = [];
}

/// <summary>One file's outcome.</summary>
internal sealed record MemoryFileOutcome
{
    [JsonPropertyName("path")] public string Path { get; init; } = "";

    /// <summary><c>created</c>, <c>versioned</c>, <c>unchanged</c>, <c>markedDeleted</c> or <c>unknown</c>.</summary>
    [JsonPropertyName("change")] public string Change { get; init; } = "";

    /// <summary>The version this machine's copy points at; <c>null</c> for <c>unknown</c>.</summary>
    [JsonPropertyName("version")] public int? Version { get; init; }

    /// <summary>The file's own id (registry ADR 0009); <c>null</c> for <c>unknown</c>, and from a registry without <c>memory-file-ids</c>.</summary>
    [JsonPropertyName("id")] public Guid? Id { get; init; }
}
