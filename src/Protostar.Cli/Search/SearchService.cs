using Protostar.Cli.Auth;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Search;

/// <summary>Searches the user's backed-up sessions and memory, or custom agents, in the registry: <c>protostar search</c>.</summary>
internal interface ISearchService
{
    /// <summary>The hits for <paramref name="request"/>, best match first, or why there are none to give.</summary>
    Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken);
}

/// <summary>A <c>protostar search</c>.</summary>
/// <param name="Registry">The <c>--registry</c> option, or <c>null</c> for the default.</param>
/// <param name="Text">The query.</param>
/// <param name="Kind"><c>session</c>, <c>memory</c> or <c>agent</c>, or <c>null</c> for sessions and memory.</param>
/// <param name="Project">A project id or name text, <c>.</c> for the current folder's project, or <c>null</c> for every project.</param>
/// <param name="Limit">The most hits, 1 to 100.</param>
/// <param name="Directory">The folder <c>.</c> stands for.</param>
internal sealed record SearchRequest(string? Registry, string Text, string? Kind, string? Project, int Limit, string Directory);

/// <summary>A search's hits, or why it could not run.</summary>
/// <param name="Failure">Why the search did not run, or <see cref="SessionSyncFailure.None"/>.</param>
/// <param name="Detail">The failure's message, when it has one of its own.</param>
/// <param name="Registry">The registry asked, when it could be resolved.</param>
/// <param name="Hits">The hits, best first; empty on failure or when nothing matched.</param>
/// <param name="FolderProject">For <c>--project .</c>, the name of the project the folder resolved to.</param>
internal sealed record SearchResult(
    SessionSyncFailure Failure, string? Detail, Uri? Registry, IReadOnlyList<SearchHit> Hits, string? FolderProject = null)
{
    /// <summary>Set when the registry's project lookup (<c>project-lookup</c>) refused <c>--project</c>, so nothing was searched.</summary>
    public NameLookupOutcome? Refused { get; init; }

    /// <summary>For <see cref="Refused"/>, the projects the registry offered.</summary>
    public IReadOnlyList<ProjectCandidate> Candidates { get; init; } = [];

    /// <summary>Whether a memory hit's date is when it was written on the machine that sent it (<c>memory-written-at</c>, registry#227).</summary>
    public bool MemoryWrittenAt { get; init; }
}

/// <summary>Production <see cref="ISearchService"/>.</summary>
/// <remarks>
/// <para>
/// Read-only: it never registers the machine or changes the registry. The registry does the searching, the
/// ranking and the redaction; nothing is read from disk but the git facts of the folder <c>--project .</c> names.
/// </para>
/// <para>
/// The capability check (<see cref="IRegistryCapabilities.RequireAsync"/>): a registry that lists capabilities without
/// <c>search</c> is refused without asking it to search. One that lists none predates the list, so it is asked anyway,
/// and a bare 404 from it means the same thing (<see cref="ISearchApi.RegistryTooOldForSearch"/>). Searching agents
/// needs <c>agent-search</c> listed, strictly: a registry from before it ignores <c>kind=agent</c>'s meaning or refuses
/// it, so one that cannot say it has it is not asked.
/// </para>
/// <para>
/// <c>--project .</c> is resolved with the resolver session backups use, so it names the project this folder's
/// sessions are filed under, and is sent as that project's id. A registry that lists <c>project-lookup</c> resolves any other
/// value first, and the id is sent, as <c>sessions list</c> does; an older one is passed the value as given, which it matches
/// by substring. A folder whose project the registry has not made yet has nothing backed up, so it gives no hits.
/// </para>
/// </remarks>
internal sealed class SearchService : ISearchService
{
    /// <summary>The kind that searches custom agents rather than sessions and memory.</summary>
    internal const string AgentKind = "agent";

    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly ISearchApi _api;
    private readonly IProjectFactsResolver _facts;
    private readonly IProjectApi _projects;
    private readonly IMachineIdentity _machine;

    public SearchService(
        IAccessTokenProvider tokens, IRegistryCapabilities capabilities, ISearchApi api, IProjectFactsResolver facts, IProjectApi projects, IMachineIdentity machine)
    {
        _tokens = tokens;
        _capabilities = capabilities;
        _api = api;
        _facts = facts;
        _projects = projects;
        _machine = machine;
    }

    /// <inheritdoc />
    public async Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException ex)
        {
            return new SearchResult(SessionSyncFailure.InvalidRegistry, ex.Message, null, []);
        }

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } stored })
        {
            var failure = lookup.State switch
            {
                SessionState.None => SessionSyncFailure.NotLoggedIn,
                SessionState.RegistryUnreachable => SessionSyncFailure.RegistryUnreachable,
                _ => SessionSyncFailure.SessionExpired,
            };
            return new SearchResult(failure, lookup.Problem, registry, []);
        }

        var check = await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Search);
        if (check.Ok && request.Kind == AgentKind)
            check = await _capabilities.RequireListedAsync(registry, cancellationToken, RegistryCapability.AgentSearch);
        if (!check.Ok)
            return new SearchResult(SessionSyncService.CheckFailure(check), check.Detail, registry, []);

        var project = request.Project;
        string? folderProject = null;
        if (project == ".")
        {
            var facts = _facts.Resolve(Path.GetFullPath(request.Directory));
            var resolved = await _projects.ResolveProjectAsync(registry, stored.AccessToken, _machine.Get().Id, facts, cancellationToken);
            if (!resolved.Ok)
                return new SearchResult(SessionSyncFailure.RegistryUnreachable, resolved.Error, registry, []);
            folderProject = resolved.Value!.Name;
            if (resolved.Value.ProjectId is not { } id)
                return new SearchResult(SessionSyncFailure.None, null, registry, [], folderProject);
            project = id.ToString();
        }

        else if (ProjectLookup.Applies(check, project))
        {
            // Resolved by the registry when it lists project-lookup (registry#133) and sent as the id: a whole short name wins,
            // and text several projects share stops with them, where the search itself would search every one.
            var found = await _projects.LookUpProjectAsync(registry, stored.AccessToken, project!, withMemory: false, cancellationToken);
            if (found.Outcome is NameLookupOutcome.Ambiguous or NameLookupOutcome.NotFound)
                return new SearchResult(SessionSyncFailure.None, null, registry, []) { Refused = found.Outcome, Candidates = found.Candidates };
            if (found.Outcome != NameLookupOutcome.Found)
                return new SearchResult(SessionSyncFailure.RegistryUnreachable, found.Error, registry, []);
            project = found.Project!.Id.ToString();
        }

        var hits = await _api.SearchAsync(registry, stored.AccessToken, new SearchQuery(request.Text, request.Kind, project, request.Limit), cancellationToken);
        if (hits.Ok)
            return new SearchResult(SessionSyncFailure.None, null, registry, hits.Value!, folderProject)
            {
                MemoryWrittenAt = check.Supports(RegistryCapability.MemoryWrittenAt) == CapabilitySupport.Listed,
            };
        return hits.Error == ISearchApi.RegistryTooOldForSearch
            ? new SearchResult(SessionSyncFailure.Incompatible, hits.Error, registry, [])
            : new SearchResult(SessionSyncFailure.RegistryUnreachable, hits.Error, registry, []);
    }
}
