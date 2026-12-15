using Protostar.Cli.Auth;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Memory;

/// <summary>Reads a project's memory from the registry with secrets redacted, for <c>protostar memories show</c> and the MCP server.</summary>
internal interface IMemoryReader
{
    /// <summary>The memory files <paramref name="request"/> names, or why there are none to give.</summary>
    /// <remarks>
    /// Read-only, and nothing on this machine is read but the git facts of the folder <c>.</c> stands for. A registry
    /// that does not list the <c>memory-redacted-read</c> capability is refused before any memory is asked for: it
    /// would ignore <c>redacted=true</c> and serve the stored bytes, secrets included.
    /// </remarks>
    Task<MemoryReadResult> ReadAsync(MemoryReadRequest request, CancellationToken cancellationToken);
}

/// <summary>Which memory to read.</summary>
/// <param name="Registry">The <c>--registry</c> option, or <c>null</c> for the environment or default.</param>
/// <param name="Project">The project's id, or text in its name, matched against the projects that have memory; or <c>.</c>, with <paramref name="Directory"/>.</param>
/// <param name="Path">Only this file, by its path in the memory folder; <c>null</c> for every file.</param>
/// <param name="Version">That version of <paramref name="Path"/>, which it needs; <c>null</c> for the current one.</param>
/// <param name="Directory">The folder <c>.</c> stands for; <c>null</c> when the caller has none, and <c>.</c> is then text like any other.</param>
/// <param name="Id">One file by its id (registry ADR 0009), or the start of it, instead of <paramref name="Project"/> and <paramref name="Path"/>; <c>null</c> to name it by those.</param>
internal sealed record MemoryReadRequest(string? Registry, string Project, string? Path, int? Version = null, string? Directory = null, MemoryFileId? Id = null);

/// <summary>Whether <see cref="IMemoryReader.ReadAsync"/> found what it was asked for.</summary>
internal enum MemoryReadOutcome
{
    Found,

    /// <summary>No project with memory matches, or it has no such file or version.</summary>
    NotFound,

    /// <summary>The name matches more than one project; <see cref="MemoryReadResult.Candidates"/> lists them.</summary>
    Ambiguous,

    /// <summary>The registry could not be asked; <see cref="MemoryReadResult.Failure"/> says why.</summary>
    Failed,
}

/// <summary>The result of reading a project's memory.</summary>
/// <param name="Detail">For <see cref="MemoryReadOutcome.Failed"/> or <see cref="MemoryReadOutcome.NotFound"/>, the reason in words.</param>
/// <param name="Candidates">For <see cref="MemoryReadOutcome.Ambiguous"/> and a project not found, the projects that have memory to choose from.</param>
internal sealed record MemoryReadResult(
    MemoryReadOutcome Outcome, SessionSyncFailure Failure, string? Detail, Uri? Registry, RemoteMemoryContent? Content,
    IReadOnlyList<RemoteMemoryProject> Candidates)
{
    public static MemoryReadResult Fail(SessionSyncFailure failure, string? detail, Uri? registry) =>
        new(MemoryReadOutcome.Failed, failure, detail, registry, null, []);

    public static MemoryReadResult NotFound(string detail, Uri registry, IReadOnlyList<RemoteMemoryProject>? candidates = null) =>
        new(MemoryReadOutcome.NotFound, SessionSyncFailure.None, detail, registry, null, candidates ?? []);
}

/// <summary>Production <see cref="IMemoryReader"/>.</summary>
internal sealed class MemoryReader : IMemoryReader
{
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IMemoryApi _api;
    private readonly IProjectFactsResolver _facts;
    private readonly IProjectApi _projects;
    private readonly IMachineIdentity _machine;

    public MemoryReader(
        IAccessTokenProvider tokens, IRegistryCapabilities capabilities, IMemoryApi api, IProjectFactsResolver facts, IProjectApi projects, IMachineIdentity machine)
    {
        _tokens = tokens;
        _capabilities = capabilities;
        _api = api;
        _facts = facts;
        _projects = projects;
        _machine = machine;
    }

    /// <inheritdoc />
    public async Task<MemoryReadResult> ReadAsync(MemoryReadRequest request, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException ex)
        {
            return MemoryReadResult.Fail(SessionSyncFailure.InvalidRegistry, ex.Message, null);
        }

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } stored })
            return MemoryReadResult.Fail(SessionSyncService.SessionFailure(lookup.State), lookup.Problem, registry);

        // Strict: a registry too old to list capabilities is refused too, since it cannot say that it redacts.
        var check = await _capabilities.RequireListedAsync(
            registry, cancellationToken, request.Id is null ? [RegistryCapability.MemoryRedactedRead] : [RegistryCapability.MemoryRedactedRead, RegistryCapability.MemoryFileIds]);
        if (!check.Ok)
            return MemoryReadResult.Fail(SessionSyncService.CheckFailure(check), check.Detail, registry);

        (Guid Id, string Name) project;
        if (request.Id is { } id)
        {
            var (located, missing) = await MemoryProjects.LocateAsync(_api, registry, stored.AccessToken, id, cancellationToken);
            if (missing is not null)
                return missing;
            project = (located!.ProjectId, located.ProjectName);
            request = request with { Path = located.Path };
        }
        else
        {
            var (found, stopped) = await MemoryProjects.FindAsync(
                _api, _projects, _facts, _machine.Get().Id, registry, stored.AccessToken, request.Project, request.Directory,
                ProjectLookup.Applies(check, request.Project), cancellationToken);
            if (stopped is not null)
                return stopped;
            project = found;
        }

        var content = await _api.GetRedactedMemoryContentAsync(registry, stored.AccessToken, project.Id, request.Path, request.Version, cancellationToken);
        if (content.Ok)
            return new MemoryReadResult(MemoryReadOutcome.Found, SessionSyncFailure.None, null, registry, content.Value, []);
        // Refused: the path is not one a memory file could have, so there is no such file.
        // The registry names the project by its id; the user knows it by its name.
        return content.MemoryUnknown || content.Refused
            ? MemoryReadResult.NotFound(content.Error!.Replace(project.Id.ToString(), project.Name, StringComparison.OrdinalIgnoreCase), registry)
            : MemoryReadResult.Fail(SessionSyncFailure.RegistryUnreachable, content.Error, registry);
    }
}

/// <summary>Finds the project a memory command names, as <c>memories show</c>, <c>create</c> and <c>edit</c> take it.</summary>
internal static class MemoryProjects
{
    /// <summary>Where the memory file <paramref name="named"/> names is filed now, or the result to stop with when the registry has no file by it.</summary>
    /// <remarks>
    /// An id absorbed when a stand-in was replaced (registry ADR 0009) finds the file it was taken into. The start of an id
    /// is looked for in every project's list of files, and must start exactly one id.
    /// </remarks>
    public static async Task<(RemoteMemoryFileLocation? Located, MemoryReadResult? Stopped)> LocateAsync(
        IMemoryApi api, Uri registry, string token, MemoryFileId named, CancellationToken cancellationToken)
    {
        Guid id;
        if (named.Whole is { } whole)
        {
            id = whole;
        }
        else
        {
            var (found, stopped) = await ByStartAsync(api, registry, token, named, cancellationToken);
            if (stopped is not null)
                return (null, stopped);
            id = found;
        }

        var located = await api.LocateMemoryFileAsync(registry, token, id, cancellationToken);
        if (located.Ok)
            return (located.Value, null);
        return (null, located.MemoryUnknown
            ? MemoryReadResult.NotFound($"No memory file has the id {id}.", registry)
            : MemoryReadResult.Fail(SessionSyncFailure.RegistryUnreachable, located.Error, registry));
    }

    // The one file whose id starts with the text given, from every project's list.
    private static async Task<(Guid Id, MemoryReadResult? Stopped)> ByStartAsync(
        IMemoryApi api, Uri registry, string token, MemoryFileId start, CancellationToken cancellationToken)
    {
        var projects = await api.ListMemoryProjectsAsync(registry, token, cancellationToken);
        if (!projects.Ok)
            return (default, MemoryReadResult.Fail(SessionSyncFailure.RegistryUnreachable, projects.Error, registry));

        var matches = new List<Guid>();
        foreach (var project in projects.Value!)
        {
            var files = await api.ListMemoryFilesAsync(registry, token, project.ProjectId, cancellationToken);
            if (!files.Ok)
                return (default, MemoryReadResult.Fail(SessionSyncFailure.RegistryUnreachable, files.Error, registry));
            matches.AddRange(files.Value!.Files.Select(f => f.Id).OfType<Guid>().Where(start.Matches));
        }

        return matches.Distinct().ToList() switch
        {
            [var only] => (only, null),
            [] => (default, MemoryReadResult.NotFound($"No memory file has an id starting {start}.", registry)),
            var several => (default, MemoryReadResult.NotFound($"{several.Count} memory files have an id starting {start}. Give more of it.", registry)),
        };
    }

    /// <summary>The project <paramref name="project"/> names, or the result to stop with when there is none, or more than one.</summary>
    /// <param name="project">Its id, or text in its name, matched against the projects that have memory; or <c>.</c>, with <paramref name="directory"/>.</param>
    /// <param name="directory">The folder <c>.</c> stands for; <c>null</c> when the caller has none, and <c>.</c> is then text like any other.</param>
    /// <param name="lookUp">The registry lists <c>project-lookup</c>, so it decides what a name or id means (<see cref="ProjectLookup"/>).</param>
    /// <remarks>
    /// <c>.</c> resolves the folder's checkout as sessions are filed, so it finds a project that has no memory yet; a name
    /// or id finds only projects with memory.
    /// </remarks>
    public static Task<((Guid Id, string Name) Project, MemoryReadResult? Stopped)> FindAsync(
        IMemoryApi api, IProjectApi projects, IProjectFactsResolver facts, Guid machineId, Uri registry, string token, string project, string? directory,
        bool lookUp, CancellationToken cancellationToken) =>
        project == "." && directory is not null
            ? FolderProjectAsync(projects, facts, machineId, registry, token, directory, cancellationToken)
            : lookUp ? LookedUpProjectAsync(projects, registry, token, project, cancellationToken)
            : NamedProjectAsync(api, registry, token, project, cancellationToken);

    // The registry's lookup among projects with memory (registry#133): a refusal carries the candidates the CLI used to find itself.
    private static async Task<((Guid Id, string Name) Project, MemoryReadResult? Stopped)> LookedUpProjectAsync(
        IProjectApi projects, Uri registry, string token, string project, CancellationToken cancellationToken)
    {
        var found = await projects.LookUpProjectAsync(registry, token, project, withMemory: true, cancellationToken);
        var candidates = Candidates(found.Candidates);
        return found.Outcome switch
        {
            NameLookupOutcome.Found => ((found.Project!.Id, found.Project.Name), null),
            NameLookupOutcome.NotFound => (default, MemoryReadResult.NotFound($"No project with memory matches '{project}'.", registry, candidates)),
            NameLookupOutcome.Ambiguous => (default, new MemoryReadResult(MemoryReadOutcome.Ambiguous, SessionSyncFailure.None, null, registry, null, candidates)),
            _ => (default, MemoryReadResult.Fail(SessionSyncFailure.RegistryUnreachable, found.Error, registry)),
        };
    }

    /// <summary>The registry's lookup candidates as the memory commands list projects.</summary>
    /// <remarks>The lookup does not count files, so <see cref="RemoteMemoryProject.Files"/> is 0, which no output shows.</remarks>
    public static IReadOnlyList<RemoteMemoryProject> Candidates(IReadOnlyList<ProjectCandidate> candidates) =>
        [.. candidates.Select(c => new RemoteMemoryProject { ProjectId = c.Id, ProjectName = c.Name, ProjectOrigin = c.Origin })];

    private static async Task<((Guid Id, string Name) Project, MemoryReadResult? Stopped)> FolderProjectAsync(
        IProjectApi projects, IProjectFactsResolver facts, Guid machineId, Uri registry, string token, string directory, CancellationToken cancellationToken)
    {
        var resolved = await projects.ResolveProjectAsync(registry, token, machineId, facts.Resolve(Path.GetFullPath(directory)), cancellationToken);
        if (!resolved.Ok)
            return (default, MemoryReadResult.Fail(SessionSyncFailure.RegistryUnreachable, resolved.Error, registry));
        return resolved.Value!.ProjectId is { } id
            ? ((id, resolved.Value.Name), null)
            : (default, MemoryReadResult.NotFound($"This folder's project, {resolved.Value.Name}, has nothing in the registry. Name another with --project.", registry));
    }

    private static async Task<((Guid Id, string Name) Project, MemoryReadResult? Stopped)> NamedProjectAsync(IMemoryApi api, Uri registry, string token, string project, CancellationToken cancellationToken)
    {
        var projects = await api.ListMemoryProjectsAsync(registry, token, cancellationToken);
        if (!projects.Ok)
            return (default, MemoryReadResult.Fail(SessionSyncFailure.RegistryUnreachable, projects.Error, registry));

        // The registry's rule for a project filter (registry ADR 0010): an id matches exactly, a whole short name picks that
        // one project, and anything else is text in the name or the origin, ignoring case.
        var matches = Guid.TryParse(project, out var id)
            ? projects.Value!.Where(p => p.ProjectId == id).ToList()
            : projects.Value!.Where(p => string.Equals(p.ProjectName, project, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } named
                ? named
                : projects.Value!.Where(p => p.ProjectName.Contains(project, StringComparison.OrdinalIgnoreCase)
                    || p.ProjectOrigin?.Contains(project, StringComparison.OrdinalIgnoreCase) == true).ToList();
        if (matches.Count == 0)
            return (default, MemoryReadResult.NotFound($"No project with memory matches '{project}'.", registry, projects.Value!));
        if (matches.Count > 1)
        {
            // A whole origin that is exactly one project's picks it, as the registry's does.
            var exact = matches.Where(p => string.Equals(p.ProjectOrigin, project, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count != 1)
                return (default, new MemoryReadResult(MemoryReadOutcome.Ambiguous, SessionSyncFailure.None, null, registry, null, matches));
            matches = exact;
        }

        return ((matches[0].ProjectId, matches[0].ProjectName), null);
    }
}
