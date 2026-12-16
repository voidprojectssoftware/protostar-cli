using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Projects;

/// <summary>Shows which project a folder is in, and links or unlinks it: <c>protostar projects</c>.</summary>
/// <remarks>
/// Facts come from <see cref="IProjectFactsResolver"/>, the resolver session backups use, and the registry answers
/// with the matching that files sessions. So what this shows is where the folder's sessions go.
/// </remarks>
internal interface IProjectService
{
    /// <summary>What can be worked out about <paramref name="directory"/> locally, and the registry's project for it when reachable.</summary>
    Task<ProjectShowResult> ShowAsync(string? registry, string directory, CancellationToken cancellationToken);

    /// <summary>Links the folder of <paramref name="directory"/> on this machine to <paramref name="project"/>, an id or exact name.</summary>
    /// <remarks>
    /// The folder's project skills may move with it; this machine's skill ledger records of them then name their new
    /// project (<see cref="MovedSkillLedger.Follow"/>), and so do its project agents' records (<see cref="MovedAgentLedger.Follow"/>).
    /// The same holds for <see cref="UnlinkAsync"/>. Project skills that synced as the earlier project's and stay behind are
    /// listed in the result with what becomes of each (<see cref="ProjectLinkResult.LeftSkills"/>), and so are project agents
    /// (<see cref="ProjectLinkResult.LeftAgents"/>).
    /// </remarks>
    Task<ProjectLinkResult> LinkAsync(string? registry, string directory, string project, CancellationToken cancellationToken);

    /// <summary>Unlinks the folder of <paramref name="directory"/> on this machine.</summary>
    Task<ProjectLinkResult> UnlinkAsync(string? registry, string directory, CancellationToken cancellationToken);

    /// <summary>Every project of the signed-in user, by short name.</summary>
    Task<ProjectListResult> ListAsync(string? registry, CancellationToken cancellationToken);

    /// <summary>Gives <paramref name="project"/> (an id, name or whole origin) the short name <paramref name="name"/>.</summary>
    /// <remarks>The registry folds the name to lowercase and refuses one another of the user's projects has. The old name is free at once.</remarks>
    Task<ProjectRenameResult> RenameAsync(string? registry, string project, string name, CancellationToken cancellationToken);
}

/// <summary>Why the registry's side of a project command is missing.</summary>
internal enum ProjectFailure
{
    None,
    InvalidRegistry,
    NotLoggedIn,
    SessionExpired,

    /// <summary>The registry could not be reached or refused the request; <c>Detail</c> says which.</summary>
    Failed,

    /// <summary>The registry speaks another API major or has no projects; <c>Detail</c> says which.</summary>
    Incompatible,

    /// <summary>The access token in use is read-only, so a rename is not sent.</summary>
    ReadOnlyToken,

    /// <summary>The registry answered and refused a rename (a taken or invalid name, or no such project); <c>Detail</c> is its message.</summary>
    Refused,
}

/// <summary>A folder's local facts and, when the registry answered, its project.</summary>
/// <param name="Facts">What git says about the folder, worked out locally.</param>
/// <param name="Registry">The registry asked, when it could be resolved.</param>
/// <param name="Project">The registry's answer, or <c>null</c> on failure.</param>
/// <param name="Failure">Why there is no answer.</param>
/// <param name="Detail">The failure's message.</param>
internal sealed record ProjectShowResult(ProjectFacts Facts, Uri? Registry, RemoteProject? Project, ProjectFailure Failure, string? Detail);

/// <summary>A link or unlink's result.</summary>
/// <param name="Facts">What git says about the folder.</param>
/// <param name="Registry">The registry asked.</param>
/// <param name="Change">What changed, or <c>null</c> on failure.</param>
/// <param name="Failure">Why it did not happen.</param>
/// <param name="Detail">The failure's message.</param>
/// <param name="LeftSkills">
/// The project skills in the folder that synced as the folder's earlier project's and did not move with it, so stay
/// behind (<see cref="LinkedSkillCopy"/>); <c>null</c> when the project did not change or none were left.
/// </param>
/// <param name="LeftAgents">
/// The project agents in the folder that synced as the folder's earlier project's and did not move with it, so stay
/// behind (<see cref="LinkedAgentCopy"/>); <c>null</c> when the project did not change or none were left.
/// </param>
/// <param name="LeftFrom">The earlier project's name, when <paramref name="LeftSkills"/> or <paramref name="LeftAgents"/> is set.</param>
internal sealed record ProjectLinkResult(
    ProjectFacts Facts, Uri? Registry, ProjectLinkChange? Change, ProjectFailure Failure, string? Detail,
    IReadOnlyList<SkillLeftBehind>? LeftSkills = null, string? LeftFrom = null, IReadOnlyList<AgentLeftBehind>? LeftAgents = null);

/// <summary>The user's projects, or why they could not be listed.</summary>
/// <param name="Registry">The registry asked, when it could be resolved.</param>
/// <param name="Projects">The projects, sorted by name; <c>null</c> on failure.</param>
/// <param name="Failure">Why there is no answer.</param>
/// <param name="Detail">The failure's message.</param>
internal sealed record ProjectListResult(Uri? Registry, IReadOnlyList<RemoteProjectListing>? Projects, ProjectFailure Failure, string? Detail);

/// <summary>A rename's result.</summary>
/// <param name="Registry">The registry asked, when it could be resolved.</param>
/// <param name="Rename">What the registry did; <c>null</c> on failure.</param>
/// <param name="Failure">Why it did not happen.</param>
/// <param name="Detail">The failure's message, the registry's own when it refused (a taken name names its holder).</param>
internal sealed record ProjectRenameResult(Uri? Registry, ProjectRename? Rename, ProjectFailure Failure, string? Detail);

/// <summary>Production <see cref="IProjectService"/>.</summary>
internal sealed class ProjectService : IProjectService
{
    private readonly IProjectFactsResolver _facts;
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IProjectApi _api;
    private readonly IMachineIdentity _machine;
    private readonly ISkillLedger _ledger;
    private readonly IAgentLedger _agentLedger;
    private readonly ISkillService _skills;
    private readonly IRegistryApi _registry;
    private readonly IHarnessCatalog _catalog;
    private readonly IAgentApi _agents;
    private readonly ISyncStateAnswers _answers;

    public ProjectService(
        IProjectFactsResolver facts, IAccessTokenProvider tokens, IRegistryCapabilities capabilities, IProjectApi api, IMachineIdentity machine, ISkillLedger ledger,
        IAgentLedger agentLedger, ISkillService skills, IRegistryApi registry,
        IHarnessCatalog catalog, IAgentApi agents, ISyncStateAnswers answers)
    {
        _answers = answers;
        _catalog = catalog;
        _agents = agents;
        _agentLedger = agentLedger;
        _skills = skills;
        _registry = registry;
        _facts = facts;
        _tokens = tokens;
        _capabilities = capabilities;
        _api = api;
        _machine = machine;
        _ledger = ledger;
    }

    /// <inheritdoc />
    public async Task<ProjectShowResult> ShowAsync(string? registry, string directory, CancellationToken cancellationToken)
    {
        var facts = _facts.Resolve(Path.GetFullPath(directory));
        var (uri, token, failure, detail) = await ConnectAsync(registry, cancellationToken);
        if (failure != ProjectFailure.None)
            return new ProjectShowResult(facts, uri, null, failure, detail);

        var resolved = await _api.ResolveProjectAsync(uri!, token!, _machine.Get().Id, facts, cancellationToken);
        return resolved.Ok
            ? new ProjectShowResult(facts, uri, resolved.Value, ProjectFailure.None, null)
            : new ProjectShowResult(facts, uri, null, ProjectFailure.Failed, resolved.Error);
    }

    /// <inheritdoc />
    public Task<ProjectLinkResult> LinkAsync(string? registry, string directory, string project, CancellationToken cancellationToken) =>
        ChangeAsync(registry, directory, (uri, token, machine, facts) => _api.LinkFolderAsync(uri, token, machine, facts, project, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<ProjectLinkResult> UnlinkAsync(string? registry, string directory, CancellationToken cancellationToken) =>
        ChangeAsync(registry, directory, (uri, token, machine, facts) => _api.UnlinkFolderAsync(uri, token, machine, facts, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public async Task<ProjectListResult> ListAsync(string? registry, CancellationToken cancellationToken)
    {
        var (uri, token, failure, detail) = await ConnectAsync(registry, cancellationToken, RegistryCapability.ProjectNames);
        if (failure != ProjectFailure.None)
            return new ProjectListResult(uri, null, failure, detail);

        var listed = await _api.ListProjectsAsync(uri!, token!, cancellationToken);
        return listed.Ok
            ? new ProjectListResult(uri, listed.Value!.OrderBy(p => p.Name, StringComparer.Ordinal).ToList(), ProjectFailure.None, null)
            : new ProjectListResult(uri, null, ProjectFailure.Failed, listed.Error);
    }

    /// <inheritdoc />
    public async Task<ProjectRenameResult> RenameAsync(string? registry, string project, string name, CancellationToken cancellationToken)
    {
        var (uri, token, failure, detail) = await ConnectAsync(registry, cancellationToken, writes: true, RegistryCapability.ProjectNames);
        if (failure != ProjectFailure.None)
            return new ProjectRenameResult(uri, null, failure, detail);

        var renamed = await _api.RenameProjectAsync(uri!, token!, project, name, cancellationToken);
        return renamed.Ok
            ? new ProjectRenameResult(uri, renamed.Value, ProjectFailure.None, null)
            : new ProjectRenameResult(uri, null, Unreached(renamed.Error) ? ProjectFailure.Failed : ProjectFailure.Refused, renamed.Error);
    }

    private async Task<ProjectLinkResult> ChangeAsync(
        string? registry, string directory, Func<Uri, string, Guid, ProjectFacts, Task<ApiResult<ProjectLinkChange>>> change,
        CancellationToken cancellationToken)
    {
        var facts = _facts.Resolve(Path.GetFullPath(directory));
        var (uri, token, failure, detail) = await ConnectAsync(registry, cancellationToken);
        if (failure != ProjectFailure.None)
            return new ProjectLinkResult(facts, uri, null, failure, detail);

        // Where the folder belongs before the change, so this machine's records of the skills that move with it can
        // follow them. If the registry cannot say, the records are left for the next `skills list` or `pull` to fix.
        var machine = _machine.Get().Id;
        var before = await _api.ResolveProjectAsync(uri!, token!, machine, facts, cancellationToken);
        var changed = await change(uri!, token!, machine, facts);
        if (!changed.Ok)
            return new ProjectLinkResult(facts, uri, null, ProjectFailure.Failed, changed.Error);

        if (changed.Value!.MovedSkills.Count > 0 && before.Value?.ProjectId is { } from && changed.Value.Project.ProjectId is { } to)
            MovedSkillLedger.Follow(_ledger, uri!, changed.Value.MovedSkills, from, to);
        if (changed.Value.MovedAgents.Count > 0 && before.Value?.ProjectId is { } agentsFrom && changed.Value.Project.ProjectId is { } agentsTo)
            MovedAgentLedger.Follow(_agentLedger, uri!, changed.Value.MovedAgents, agentsFrom, agentsTo);

        if (before.Value is not { ProjectId: { } earlier } || earlier == changed.Value.Project.ProjectId)
            return new ProjectLinkResult(facts, uri, changed.Value, ProjectFailure.None, null);

        var skillCopies = SkillsLeftBehind(uri!, directory, earlier, changed.Value);
        var agentCopies = AgentsLeftBehind(uri!, directory, earlier, changed.Value);
        var book = skillCopies.Count + agentCopies.Count > 0
            ? await _answers.AskAsync(uri!, token!, LeftBehindQuestions(skillCopies, agentCopies, changed.Value.Project.ProjectId), cancellationToken)
            : null;
        var left = await SkillFatesAsync(uri!, token!, skillCopies, changed.Value, book, cancellationToken);
        var leftAgents = await AgentFatesAsync(uri!, token!, agentCopies, changed.Value, book, cancellationToken);
        return new ProjectLinkResult(facts, uri, changed.Value, ProjectFailure.None, null,
            left.Count > 0 ? left : null, left.Count + leftAgents.Count > 0 ? before.Value!.Name : null, leftAgents.Count > 0 ? leftAgents : null);
    }

    private sealed record LeftSkillCopy(DiscoveredSkill Skill, SkillLedgerEntry Recorded);

    private sealed record LeftAgentCopy(DiscoveredAgent Agent, AgentLedgerEntry Recorded);

    // The folder's project skills whose records still name the project it was in: pulled while linked there, they stay
    // behind (only skills pushed from the folder move, registry#43), and the rule push, pull and remote share settles what
    // becomes of each. Worked out here so the user hears it when the move happens, not first from a hook nobody sees
    // (cli#129).
    private List<LeftSkillCopy> SkillsLeftBehind(Uri registry, string directory, Guid earlier, ProjectLinkChange change) =>
        _skills.Discover(null, null, Path.GetFullPath(directory)).Skills
            .Where(s => s.Scope == SkillScope.Project && !change.MovedSkills.Contains(s.Name, StringComparer.Ordinal))
            .Select(s => (Skill: s, Recorded: _ledger.Get(registry, s.Path)))
            .Where(c => c.Recorded?.ProjectId == earlier)
            .Select(c => new LeftSkillCopy(c.Skill, c.Recorded!))
            .ToList();

    // The folder's project agents whose records still name the project it was in, settled as SkillsLeftBehind's are.
    private List<LeftAgentCopy> AgentsLeftBehind(Uri registry, string directory, Guid earlier, ProjectLinkChange change)
    {
        var start = Path.GetFullPath(directory);
        return _catalog.All
            .Where(h => h is IAgentCapability)
            .SelectMany(h => h.TryLocate(null, out var location) ? ((IAgentCapability)h).DiscoverAgents(location, start) : [])
            .Where(a => a.Scope == AgentScope.Project && a.Name is { } name && !change.MovedAgents.Contains(name, StringComparer.Ordinal))
            .Select(a => (Agent: a, Recorded: _agentLedger.Get(registry, a.Path)))
            .Where(c => c.Recorded is { ContentHash.Length: > 0 } recorded && recorded.ProjectId == earlier)
            .Select(c => new LeftAgentCopy(c.Agent, c.Recorded!))
            .ToList();
    }

    // Every left-behind copy as the registry is asked about it (sync-state, registry#132): as its record says it synced, with
    // the folder's project now, so the answer carries what becomes of it. Built only when the registry decides sync state.
    // A copy that cannot be read, or a skill record from before names were kept, is not asked: the CLI's rule settles it.
    private static IEnumerable<SyncStateQuestion> LeftBehindQuestions(List<LeftSkillCopy> skills, List<LeftAgentCopy> agents, Guid? folderProject)
    {
        foreach (var copy in skills)
        {
            if (SkillQuestion(copy, folderProject) is { } question)
                yield return question;
        }

        foreach (var copy in agents)
        {
            if (AgentQuestion(copy, folderProject) is { } question)
                yield return question;
        }
    }

    private static SyncStateQuestion? SkillQuestion(LeftSkillCopy copy, Guid? folderProject) =>
        copy.Recorded.Name is not null && RegistryHashOrNull(copy.Skill.Path) is { } hash
            ? SkillSyncQuestions.Recorded(copy.Recorded, copy.Skill.Name, hash, inProject: true, folderProject)
            : null;

    private static SyncStateQuestion? AgentQuestion(LeftAgentCopy copy, Guid? folderProject) =>
        AgentHashOrNull(copy.Agent.Path) is { } hash ? AgentSyncQuestions.Recorded(copy.Recorded, hash, inProject: true, folderProject) : null;

    // What becomes of each skill copy left behind: the registry's answer where it gave one, else the CLI's copy of the rule
    // (LinkedSkillCopy), for a registry without sync-state. That costs one list request, and only when a copy needs it.
    private async Task<IReadOnlyList<SkillLeftBehind>> SkillFatesAsync(
        Uri registry, string token, List<LeftSkillCopy> copies, ProjectLinkChange change, SyncStateBook? book, CancellationToken cancellationToken)
    {
        var folder = change.Project.ProjectId;
        RegistrySkillList? list = null;
        var left = new List<SkillLeftBehind>();
        foreach (var copy in copies)
        {
            if (book?.Of(SkillQuestion(copy, folder))?.LeftBehind is { } fate)
            {
                left.Add(new SkillLeftBehind(copy.Skill.Name, Skill(fate)));
                continue;
            }

            list ??= await _registry.ListSkillsAsync(registry, token, cancellationToken);
            left.Add(new SkillLeftBehind(copy.Skill.Name, LinkedSkillCopy.FateOf(copy.Recorded, HashOrNull(copy.Skill.Path), folder, list)));
        }

        return [.. left.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)];
    }

    // As SkillFatesAsync, for agents (LinkedAgentCopy).
    private async Task<IReadOnlyList<AgentLeftBehind>> AgentFatesAsync(
        Uri registry, string token, List<LeftAgentCopy> copies, ProjectLinkChange change, SyncStateBook? book, CancellationToken cancellationToken)
    {
        var folder = change.Project.ProjectId;
        RegistryAgentList? list = null;
        var left = new List<AgentLeftBehind>();
        foreach (var copy in copies)
        {
            if (book?.Of(AgentQuestion(copy, folder))?.LeftBehind is { } fate)
            {
                left.Add(new AgentLeftBehind(copy.Agent.Name!, Agent(fate)));
                continue;
            }

            list ??= await _agents.ListAgentsAsync(registry, token, cancellationToken);
            left.Add(new AgentLeftBehind(copy.Agent.Name!, LinkedAgentCopy.FateOf(copy.Recorded, AgentHashOrNull(copy.Agent.Path), folder, list)));
        }

        return [.. left.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static LeftSkillFate Skill(LeftBehindFate fate) => fate switch
    {
        LeftBehindFate.StillLinked => LeftSkillFate.StillLinked,
        LeftBehindFate.ChangedHere => LeftSkillFate.ChangedHere,
        LeftBehindFate.FolderHasOwn => LeftSkillFate.FolderHasOwn,
        LeftBehindFate.GoneFromProject => LeftSkillFate.GoneFromProject,
        _ => LeftSkillFate.Removed,
    };

    private static LeftAgentFate Agent(LeftBehindFate fate) => fate switch
    {
        LeftBehindFate.StillLinked => LeftAgentFate.StillLinked,
        LeftBehindFate.ChangedHere => LeftAgentFate.ChangedHere,
        LeftBehindFate.FolderHasOwn => LeftAgentFate.FolderHasOwn,
        LeftBehindFate.GoneFromProject => LeftAgentFate.GoneFromProject,
        _ => LeftAgentFate.Removed,
    };

    // The registry's hash of a skill copy, as sync-state compares it; null when it cannot be read.
    private static string? RegistryHashOrNull(string path)
    {
        try
        {
            return SkillFileReader.RegistryHash(SkillFileReader.Read(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? AgentHashOrNull(string path)
    {
        try
        {
            return AgentPushService.Hash(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // An unreadable copy hashes to nothing, which no record matches: it counts as changed, as push would find it.
    private static string? HashOrNull(string path)
    {
        try
        {
            return SkillFileReader.Hash(SkillFileReader.Read(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // needed: the capabilities beyond projects the command relies on; a registry without one is refused before it is asked.
    // A failure the registry never answered, as RegistryApi words it; any other is the registry's own refusal.
    private static bool Unreached(string? error) =>
        error is null || error.StartsWith("Could not reach the registry", StringComparison.Ordinal) || error.StartsWith("The registry returned 5", StringComparison.Ordinal);

    private Task<(Uri? Registry, string? Token, ProjectFailure Failure, string? Detail)> ConnectAsync(
        string? registry, CancellationToken cancellationToken, params string[] needed) =>
        ConnectAsync(registry, cancellationToken, writes: false, needed);

    // writes: the command changes something, so a read-only access token is refused before the registry is asked.
    private async Task<(Uri? Registry, string? Token, ProjectFailure Failure, string? Detail)> ConnectAsync(
        string? registry, CancellationToken cancellationToken, bool writes, params string[] needed)
    {
        Uri uri;
        try
        {
            uri = RegistryEndpoint.Resolve(registry);
        }
        catch (FormatException ex)
        {
            return (null, null, ProjectFailure.InvalidRegistry, ex.Message);
        }

        var lookup = await _tokens.GetSessionAsync(uri, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } stored })
        {
            return lookup.State switch
            {
                SessionState.None => (uri, null, ProjectFailure.NotLoggedIn, null),
                // Failed with no detail reads "could not reach" the registry.
                SessionState.RegistryUnreachable => (uri, null, ProjectFailure.Failed, null),
                _ => (uri, null, ProjectFailure.SessionExpired, lookup.Problem),
            };
        }

        if (writes && lookup.ReadOnly)
            return (uri, null, ProjectFailure.ReadOnlyToken, null);

        var check = await _capabilities.RequireAsync(uri, cancellationToken, [RegistryCapability.Projects, .. needed]);
        return check.Failure switch
        {
            RegistryCheckFailure.None => (uri, stored.AccessToken, ProjectFailure.None, null),
            RegistryCheckFailure.Unreachable => (uri, null, ProjectFailure.Failed, null),
            _ => (uri, null, ProjectFailure.Incompatible, check.Detail),
        };
    }
}
