using System.Text.Json.Serialization;
using Protostar.Cli.Projects;

namespace Protostar.Cli.Registry;

/// <summary>The registry's project endpoints, as the CLI uses them.</summary>
/// <remarks>Never throws for an unreachable registry or a refused request; those come back as <see cref="ApiResult{T}.Error"/>.</remarks>
internal interface IProjectApi
{
    /// <summary><c>POST /v1/projects/resolve</c>: which project the folder described by <paramref name="facts"/> is in. Changes nothing.</summary>
    Task<ApiResult<RemoteProject>> ResolveProjectAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/projects/link</c>: links the folder to <paramref name="project"/>, an id or exact name.</summary>
    Task<ApiResult<ProjectLinkChange>> LinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, string project, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/projects/unlink</c>: unlinks the folder.</summary>
    Task<ApiResult<ProjectLinkChange>> UnlinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/projects</c>: the caller's projects, by name.</summary>
    Task<ApiResult<IReadOnlyList<RemoteProjectListing>>> ListProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken);

    /// <summary><c>PATCH /v1/projects/{project}</c>: gives <paramref name="project"/>, an id, name or whole origin, the name <paramref name="name"/>.</summary>
    /// <remarks>A name another project has is refused with the registry's message, which names that project.</remarks>
    Task<ApiResult<ProjectRename>> RenameProjectAsync(Uri registry, string accessToken, string project, string name, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/projects/lookup</c>: the project a typed <paramref name="project"/> names, or the candidates when it names none or several.</summary>
    /// <param name="project">An id, a short name, or text in a project's name or origin; never <c>.</c>, which only the CLI can resolve.</param>
    /// <param name="withMemory">Consider only projects with memory, as a memory read does.</param>
    /// <remarks>Needs the <c>project-lookup</c> capability (registry#133); callers check it first. A read-only token may ask.</remarks>
    Task<ProjectLookupResult> LookUpProjectAsync(Uri registry, string accessToken, string project, bool withMemory, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This project API does not look projects up.");
}

/// <summary>Which project the registry says a folder is in.</summary>
internal sealed record RemoteProject
{
    /// <summary>The project, or <c>null</c> when none exists yet: the first backup from the folder would create it.</summary>
    [JsonPropertyName("projectId")] public Guid? ProjectId { get; init; }

    /// <summary>Its short name, unique among the owner's projects (registry ADR 0010), or the name it would get.</summary>
    [JsonPropertyName("name")] public string Name { get; init; } = "";

    /// <summary>The remote or folder it was seen from, display only; <c>null</c> from a registry without project names.</summary>
    [JsonPropertyName("origin")] public string? Origin { get; init; }

    /// <summary><c>link</c>, <c>rootCommit</c>, <c>previousRootCommit</c>, <c>remote</c>, <c>folder</c> or <c>new</c>.</summary>
    [JsonPropertyName("recognisedBy")] public string RecognisedBy { get; init; } = "";

    /// <summary>The folder it is filed by: the main worktree for git.</summary>
    [JsonPropertyName("folder")] public string Folder { get; init; } = "";

    [JsonPropertyName("subpath")] public string? Subpath { get; init; }

    /// <summary>Projects a folder outside git looks like. Never applied by the registry.</summary>
    [JsonPropertyName("suggestions")] public IReadOnlyList<RemoteProjectSuggestion> Suggestions { get; init; } = [];
}

/// <summary>A project the registry suggests linking a folder to.</summary>
internal sealed record RemoteProjectSuggestion
{
    [JsonPropertyName("projectId")] public Guid ProjectId { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("reason")] public string Reason { get; init; } = "";
}

/// <summary>What a link or unlink did, and where the folder belongs now.</summary>
internal sealed record ProjectLinkChange
{
    /// <summary><c>linked</c>, <c>unlinked</c>, <c>separated</c> or <c>nothingToUnlink</c>.</summary>
    [JsonPropertyName("outcome")] public string Outcome { get; init; } = "";

    [JsonPropertyName("project")] public RemoteProject Project { get; init; } = new();

    /// <summary>The names of the project skills that moved with the folder, sorted; empty when none did, or from a registry too old to say.</summary>
    [JsonPropertyName("movedSkills")] public IReadOnlyList<string> MovedSkills { get; init; } = [];

    /// <summary>The names of the project agents that moved with the folder, sorted; empty when none did, or from a registry without agents.</summary>
    [JsonPropertyName("movedAgents")] public IReadOnlyList<string> MovedAgents { get; init; } = [];

    /// <summary>The memory files that moved with the folder, keeping their ids; empty when none did, and from a registry without <c>memory-follows-link</c>.</summary>
    [JsonPropertyName("movedMemory")] public IReadOnlyList<LinkedMemoryFile> MovedMemory { get; init; } = [];

    /// <summary>The memory files merged into the project's file at the same path, each with that file's id; empty when none were.</summary>
    [JsonPropertyName("mergedMemory")] public IReadOnlyList<LinkedMemoryFile> MergedMemory { get; init; } = [];
}

/// <summary>A memory file a link moved or merged: its id now, and its path.</summary>
internal sealed record LinkedMemoryFile
{
    [JsonPropertyName("id")] public Guid Id { get; init; }
    [JsonPropertyName("path")] public string Path { get; init; } = "";
}

/// <summary>One of the caller's projects, as <c>GET /v1/projects</c> lists it.</summary>
internal sealed record RemoteProjectListing
{
    [JsonPropertyName("id")] public Guid Id { get; init; }

    /// <summary>Its short name, unique among the owner's projects.</summary>
    [JsonPropertyName("name")] public string Name { get; init; } = "";

    /// <summary>The remote or folder it was seen from, display only.</summary>
    [JsonPropertyName("origin")] public string Origin { get; init; } = "";

    [JsonPropertyName("createdAt")] public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Each folder on each machine whose sessions are filed under it.</summary>
    [JsonPropertyName("folders")] public IReadOnlyList<RemoteProjectFolder> Folders { get; init; } = [];
}

/// <summary>A folder on a machine whose sessions are filed under a project.</summary>
internal sealed record RemoteProjectFolder
{
    [JsonPropertyName("machineId")] public Guid MachineId { get; init; }
    [JsonPropertyName("machine")] public string Machine { get; init; } = "";
    [JsonPropertyName("folder")] public string Folder { get; init; } = "";
    [JsonPropertyName("lastBackedUpAt")] public DateTimeOffset LastBackedUpAt { get; init; }

    /// <summary>The folder is linked to the project, rather than matched by its facts.</summary>
    [JsonPropertyName("linked")] public bool Linked { get; init; }
}

/// <summary>What a rename did, and the project as it is now.</summary>
internal sealed record ProjectRename
{
    /// <summary><c>renamed</c>, or <c>unchanged</c> when it already had the name.</summary>
    [JsonPropertyName("outcome")] public string Outcome { get; init; } = "";

    [JsonPropertyName("project")] public RemoteProjectListing Project { get; init; } = new();
}
