using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Setup;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Clusters;

/// <summary>The cluster this machine keeps to: takes one on, keeps its record true, and hands out the <see cref="ClusterFilter"/>.</summary>
internal interface IClusterChoice
{
    /// <summary>Settles which cluster a <c>sync</c> or <c>setup</c> keeps to and remembers it, before anything is pushed or pulled.</summary>
    /// <remarks>With a <see cref="ClusterOpening.Problem"/>, nothing was written and nothing may be synced.</remarks>
    Task<ClusterOpening> OpenAsync(ClusterRequest request, CancellationToken cancellationToken);

    /// <summary>What to tell the user once <paramref name="steps"/> have run: the opening's news, and what was backed up without being in the cluster.</summary>
    ClusterReport? Finish(ClusterOpening opening, IReadOnlyList<SetupStepResult> steps);

    /// <summary>The filter for a hook's push, from the remembered record alone; <c>null</c> when this machine keeps to no cluster.</summary>
    ClusterFilter? ForHook(string? registry);

    /// <summary>The remembered cluster, for <c>status</c>; <c>null</c> for none. With <paramref name="ask"/>, also whether the registry still has it.</summary>
    Task<ClusterStanding?> StandingAsync(Uri registry, bool ask, CancellationToken cancellationToken);
}

/// <summary>Which cluster <c>sync</c> was asked for.</summary>
/// <param name="Name">The cluster named; <c>null</c> to keep to the remembered one, if any.</param>
/// <param name="All"><c>--all</c>: forget the remembered one.</param>
internal sealed record ClusterPick(string? Name = null, bool All = false);

/// <summary>What <see cref="IClusterChoice.OpenAsync"/> needs.</summary>
/// <param name="RegistryOption">The <c>--registry</c> option as typed, repeated in the commands that are printed.</param>
/// <param name="ProjectStart">The folder the command runs in.</param>
internal sealed record ClusterRequest(Uri Registry, string? RegistryOption, string? HarnessHome, string? ProjectStart, ClusterPick Pick);

/// <summary>The cluster settled on.</summary>
/// <param name="Filter">What the steps may touch; <c>null</c> for everything.</param>
/// <param name="Report">What to say about it; <c>null</c> without a cluster.</param>
/// <param name="Problem">Why the run must stop.</param>
internal sealed record ClusterOpening(ClusterFilter? Filter = null, ClusterReport? Report = null, ClusterProblem? Problem = null)
{
    /// <summary>The cluster <c>--all</c> forgot.</summary>
    public string? Forgot { get; init; }

    /// <summary>The record this run wrote, and for which registry.</summary>
    public (Uri Registry, ChosenCluster Chosen)? Saved { get; init; }

    /// <summary>The configuration the cluster carries, which the run applies after its other steps; <c>null</c> for none.</summary>
    public RemoteClusterMember? Configuration { get; init; }
}

/// <summary>What there is to say about the cluster after a run. Everything but the name is news, said in the run that finds it.</summary>
internal sealed record ClusterReport(string Name)
{
    /// <summary>Whether this run made it this machine's cluster, in place of everything or of another cluster.</summary>
    public bool TakenOn { get; init; }

    /// <summary>The <c>--registry</c> option to repeat in printed commands.</summary>
    public string? RegistryOption { get; init; }

    public bool Empty { get; init; }

    /// <summary>How many personal skills and agents were already here and are left alone, in the run that took the cluster on.</summary>
    public (int Skills, int Agents) LeftAlone { get; init; }

    /// <summary>Members taken out of the cluster since the last sync. What is here of them stays.</summary>
    public IReadOnlyList<ClusterItem> TakenOut { get; init; } = [];

    /// <summary>This folder's project, when the cluster does not have it.</summary>
    public FolderMembership? Outside { get; init; }

    /// <summary>Personal skills and agents here that are backed up and not in the cluster, the first time each is seen.</summary>
    public IReadOnlyList<ClusterItem> NotInIt { get; init; } = [];
}

/// <summary>The remembered cluster as <c>status</c> shows it.</summary>
/// <param name="Name"><c>null</c> when the record cannot be read.</param>
/// <param name="Since">When this machine took it on.</param>
/// <param name="Problem">Why nothing syncs: it was deleted, or the record cannot be read.</param>
internal sealed record ClusterStanding(Guid? Id, string? Name, DateTimeOffset? Since, string? Problem);

/// <summary>Production <see cref="IClusterChoice"/>.</summary>
/// <remarks>
/// Members are matched to local items by their current name, because the skill and agent lists carry no ids. The record
/// keeps each member's id with its last name, so a member that left the cluster is told from one that was renamed.
/// </remarks>
internal sealed class ClusterChoice : IClusterChoice
{
    private readonly IClusterService _clusters;
    private readonly IClusterStore _store;
    private readonly IHarnessCatalog _catalog;
    private readonly IAccessTokenProvider _tokens;
    private readonly ISyncStateAnswers _answers;
    private readonly ISkillLedger _skillLedger;
    private readonly IAgentLedger _agentLedger;
    private readonly IProjectApi _projects;
    private readonly IProjectFactsResolver _facts;
    private readonly IMachineIdentity _machine;

    public ClusterChoice(
        IClusterService clusters, IClusterStore store, IHarnessCatalog catalog, IAccessTokenProvider tokens, ISyncStateAnswers answers,
        ISkillLedger skillLedger, IAgentLedger agentLedger, IProjectApi projects, IProjectFactsResolver facts, IMachineIdentity machine)
    {
        _clusters = clusters;
        _store = store;
        _catalog = catalog;
        _tokens = tokens;
        _answers = answers;
        _skillLedger = skillLedger;
        _agentLedger = agentLedger;
        _projects = projects;
        _facts = facts;
        _machine = machine;
    }

    /// <inheritdoc />
    public async Task<ClusterOpening> OpenAsync(ClusterRequest request, CancellationToken cancellationToken)
    {
        var opening = await SettleAsync(request, cancellationToken);
        return opening.Problem is { } problem && request.RegistryOption is { } url
            ? Stop(problem with { Ways = [.. problem.Ways.Select(w => ($"{w.Command} --registry {ShellWord.Quote(url) ?? "URL"}", w.Does))] })
            : opening;
    }

    private async Task<ClusterOpening> SettleAsync(ClusterRequest request, CancellationToken cancellationToken)
    {
        var registry = request.Registry;
        var stored = _store.Load(registry);
        if (request.Pick.All)
            return _store.Forget(registry) ? new ClusterOpening { Forgot = stored.Cluster?.Name } : Stop(NotWritten);

        RemoteCluster cluster;
        if (request.Pick.Name is { } name)
        {
            var shown = await _clusters.ShowAsync(registry.ToString(), name, cancellationToken);
            if (shown.Value is not { } named)
                return Stop(Problem(shown, $"sync {name}"));
            cluster = named;
        }
        else if (!stored.Readable)
        {
            return Stop(Unreadable);
        }
        else if (stored.Cluster is null)
        {
            return new ClusterOpening();
        }
        else
        {
            var (found, problem) = await FindAsync(registry, stored.Cluster, cancellationToken);
            if (problem is not null)
                return Stop(problem);
            cluster = found!;
        }

        var here = Here(request.HarnessHome);
        var reconciled = stored.Cluster is { } kept && kept.Id == cluster.Id
            ? await KeepAsync(registry, kept, cluster, here, cancellationToken)
            : await TakeOnAsync(registry, cluster, here, cancellationToken);
        if (reconciled.Problem is not null)
            return reconciled;

        var chosen = reconciled.Saved!.Value.Chosen;
        // Asked once, beside the cluster, when the registry lists cluster-coverage (registry#133); a failed answer leaves the record to decide.
        var coverage = (await _clusters.CoverageAsync(registry.ToString(), cluster.Name, cancellationToken)).Value;
        var filter = new ClusterFilter(
            chosen, here, _ => Task.FromResult<(RemoteCluster?, ClusterProblem?)>((cluster, null)), Resolver(registry), _facts.Resolve,
            coverage, syncedName: SyncedName(registry));
        var report = reconciled.Report! with { RegistryOption = request.RegistryOption, Empty = chosen.Members.Count == 0 };
        if (request.ProjectStart is { } start)
        {
            var facts = _facts.Resolve(Path.GetFullPath(start));
            var folder = await filter.FolderAsync(facts, cancellationToken);
            if (folder.Problem is { } unknown)
                return Stop(unknown);
            if (!folder.Included && (facts.IsGit || folder.ProjectId is not null && !IsHome(facts.Directory)))
                report = report with { Outside = folder };
        }

        // Before anything is pushed or pulled: without the record, a hook would back up everything.
        return _store.Save(registry, chosen)
            ? reconciled with { Filter = filter, Report = report, Configuration = coverage is null ? cluster.Configurations.FirstOrDefault() : coverage.Configuration }
            : Stop(NotWritten);
    }

    /// <inheritdoc />
    public ClusterReport? Finish(ClusterOpening opening, IReadOnlyList<SetupStepResult> steps)
    {
        if (opening is not { Filter: { } filter, Report: { } report, Saved: var (registry, chosen) })
            return null;

        var fresh = steps
            .SelectMany(s => (s.SkillPush?.Entries ?? [])
                .Where(e => e.Outcome.Status is SkillPushStatus.Created or SkillPushStatus.Unchanged).Select(e => LocalItem.Of(e.Skill))
                .Concat((s.AgentPush?.Entries ?? [])
                    .Where(e => e.Outcome.Status is AgentPushStatus.Created or AgentPushStatus.Unchanged).Select(e => LocalItem.Of(e.Agent))))
            .Where(i => i.ProjectRoot is null && !filter.IsMember(i) && !chosen.Mentioned.Contains(Normalize(i.Path)))
            .ToList();
        if (fresh.Count == 0)
            return report;

        // A record that cannot be written only means the command is printed again.
        _store.Save(registry, chosen with { Mentioned = [.. chosen.Mentioned, .. fresh.Select(i => Normalize(i.Path))] });
        return report with { NotInIt = [.. fresh.Select(i => new ClusterItem(i.Kind, i.Name!))] };
    }

    /// <inheritdoc />
    public ClusterFilter? ForHook(string? registryOption)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException)
        {
            // The push itself reports the bad URL.
            return null;
        }

        var stored = _store.Load(registry);
        if (stored is { Readable: true, Cluster: null })
            return null;
        var chosen = stored.Cluster ?? new ChosenCluster(Guid.Empty, "", default, [], [], []);
        return new ClusterFilter(
            chosen, [],
            async cancellation => stored.Readable ? await FindAsync(registry, chosen, cancellation) : (null, Unreadable),
            Resolver(registry), _facts.Resolve,
            cover: async (cluster, cancellation) => (await _clusters.CoverageAsync(registry.ToString(), cluster.Name, cancellation)).Value,
            syncedName: SyncedName(registry));
    }

    /// <inheritdoc />
    public async Task<ClusterStanding?> StandingAsync(Uri registry, bool ask, CancellationToken cancellationToken)
    {
        var stored = _store.Load(registry);
        if (!stored.Readable)
            return new ClusterStanding(null, null, null, Unreadable.InOneLine);
        if (stored.Cluster is not { } chosen)
            return null;

        var (cluster, problem) = ask ? await FindAsync(registry, chosen, cancellationToken) : (null, null);
        return new ClusterStanding(chosen.Id, cluster?.Name ?? chosen.Name, chosen.Since, problem is { Failure: SessionSyncFailure.NoCluster } ? problem.InOneLine : null);
    }

    /// <summary>A path as the record keeps it.</summary>
    internal static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    // ── the record ────────────────────────────────────────────────────────────────

    // What is here and not in the cluster is left alone, except a copy of a member the registry renamed since it synced: that
    // one is still the member, and the pull renames it.
    private async Task<ClusterOpening> TakeOnAsync(Uri registry, RemoteCluster cluster, IReadOnlyList<LocalItem> here, CancellationToken cancellationToken)
    {
        var members = Members(cluster);
        var others = here.Where(i => !IsNamed(members, i)).ToList();
        var (removals, problem) = await RemovalsAsync(registry, others, cancellationToken);
        if (problem is not null)
            return Stop(problem);

        var leftAlone = others
            .Where(i => !(removals!.GetValueOrDefault(i)?.RenamedTo is { } now && IsNamed(members, i with { Name = now })))
            .ToList();
        return new ClusterOpening(Report: new ClusterReport(cluster.Name)
        {
            TakenOn = true,
            LeftAlone = (leftAlone.Count(i => i.Kind == ClusterItemKind.Skill), leftAlone.Count(i => i.Kind == ClusterItemKind.Agent)),
        })
        {
            Saved = (registry, new ChosenCluster(cluster.Id, cluster.Name, DateTimeOffset.UtcNow, members, [.. leftAlone.Select(i => Normalize(i.Path))], [])),
        };
    }

    // Members that left the cluster are left alone from here on, except copies of items deleted or renamed in the registry,
    // which the push and pull report by their own rules. A path that is gone or is a member's now is dropped from the record,
    // so something made there later counts as new.
    private async Task<ClusterOpening> KeepAsync(
        Uri registry, ChosenCluster chosen, RemoteCluster cluster, IReadOnlyList<LocalItem> here, CancellationToken cancellationToken)
    {
        var members = Members(cluster);
        var gone = chosen.Members.Where(m => !members.Any(now => now.Kind == m.Kind && now.Id == m.Id)).ToList();
        var copies = here.Where(i => IsNamed(gone, i) && !IsNamed(members, i)).ToList();
        var (removals, problem) = await RemovalsAsync(registry, copies, cancellationToken);
        if (problem is not null)
            return Stop(problem);

        var takenOut = copies.Where(i => !removals!.ContainsKey(i)).ToList();
        var membersHere = here.Where(i => IsNamed(members, i)).Select(i => Normalize(i.Path)).ToHashSet(StringComparer.Ordinal);
        bool Stands(string path) => (Directory.Exists(path) || File.Exists(path)) && !membersHere.Contains(path);
        return new ClusterOpening(Report: new ClusterReport(cluster.Name)
        {
            TakenOut =
            [
                .. takenOut.Select(i => new ClusterItem(i.Kind, i.Name!)).Distinct(),
                .. gone.Where(m => m.Kind is ClusterItemKind.Project or ClusterItemKind.Configuration).Select(m => new ClusterItem(m.Kind, m.Name)),
            ],
        })
        {
            Saved = (registry, chosen with
            {
                Name = cluster.Name,
                Members = members,
                LeftAlone = [.. chosen.LeftAlone.Where(Stands).Union(takenOut.Select(i => Normalize(i.Path)), StringComparer.Ordinal)],
                Mentioned = [.. chosen.Mentioned.Where(Stands)],
            }),
        };
    }

    private sealed record Removal(string? RenamedTo);

    // For each item that is a copy of a personal skill or agent deleted or renamed in the registry since it synced, what
    // happened to it, as the registry's sync-state answer for the copy says (registry ADR 0007). Asks only when an item has a
    // sync record to ask about; a copy that cannot be read is not asked about, and so not taken for a removed one.
    private async Task<(Dictionary<LocalItem, Removal>? Removals, ClusterProblem? Problem)> RemovalsAsync(
        Uri registry, IReadOnlyList<LocalItem> items, CancellationToken cancellationToken)
    {
        var removals = new Dictionary<LocalItem, Removal>();
        var asked = new List<(LocalItem Item, SyncStateQuestion Question, string Name)>();
        foreach (var item in items)
        {
            if (item.Kind == ClusterItemKind.Skill && _skillLedger.Get(registry, item.Path) is { ProjectId: null } skill && SkillHash(item.Path) is { } skillHash)
                asked.Add((item, SkillSyncQuestions.Recorded(skill, item.Name!, skillHash, inProject: false, null), skill.Name ?? item.Name!));
            else if (item.Kind == ClusterItemKind.Agent && _agentLedger.Get(registry, item.Path) is { ProjectId: null } agent && AgentHash(item.Path) is { } agentHash)
                asked.Add((item, AgentSyncQuestions.Recorded(agent, agentHash, inProject: false, null), agent.Name));
        }

        if (asked.Count == 0)
            return (removals, null);

        if ((await _tokens.GetSessionAsync(registry, cancellationToken)) is not { State: SessionState.Current, Session.AccessToken: { } token })
            return (null, new ClusterProblem(SessionSyncFailure.SessionExpired, "The sign-in could not be used to ask the registry what is in it.", []));
        var answered = await _answers.AskAsync(registry, token, asked.Select(a => a.Question), cancellationToken);
        if (answered.Book is not { } book)
            return (null, NotAsked(answered.Error));
        foreach (var (item, question, name) in asked)
        {
            if (book.Of(question) is not { } answer)
                continue;
            var removal = item.Kind == ClusterItemKind.Skill
                ? SkillSyncQuestions.Removal(answer, name, null) is { } skillRemoval ? new Removal(skillRemoval.RenamedTo) : null
                : AgentSyncQuestions.Removal(answer, name, null) is { } agentRemoval ? new Removal(agentRemoval.RenamedTo) : null;
            if (removal is not null)
                removals[item] = removal;
        }

        return (removals, null);
    }

    private static string? SkillHash(string path)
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

    private static string? AgentHash(string path)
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

    private List<LocalItem> Here(string? harnessHome)
    {
        var items = new List<LocalItem>();
        foreach (var harness in _catalog.All)
        {
            if (!harness.TryLocate(harnessHome, out var location))
                continue;
            if (harness is ISkillCapability skills)
                items.AddRange(skills.DiscoverSkills(location, projectStart: null).Select(LocalItem.Of));
            if (harness is IAgentCapability agents)
                items.AddRange(agents.DiscoverAgents(location, projectStart: null).Select(LocalItem.Of));
        }

        return items;
    }

    private static List<ChosenMember> Members(RemoteCluster cluster) =>
    [
        .. cluster.Skills.Select(m => new ChosenMember(ClusterItemKind.Skill, m.Id, m.Name)),
        .. cluster.Agents.Select(m => new ChosenMember(ClusterItemKind.Agent, m.Id, m.Name)),
        .. cluster.Projects.Select(m => new ChosenMember(ClusterItemKind.Project, m.Id, m.Name)),
        .. cluster.Configurations.Select(m => new ChosenMember(ClusterItemKind.Configuration, m.Id, m.Name)),
    ];

    private static bool IsNamed(IReadOnlyList<ChosenMember> members, LocalItem item) => members.Any(m => m.Kind == item.Kind && m.Name == item.Name);

    // Sessions run in the home folder make it a project, but nobody thinks of it as a checkout.
    private static bool IsHome(string folder) =>
        HomeFolder.Find() is { } home && Normalize(folder) == Normalize(home);

    // ── the registry ──────────────────────────────────────────────────────────────

    // By id, so a renamed cluster is still the one this machine keeps to.
    private async Task<(RemoteCluster? Cluster, ClusterProblem? Problem)> FindAsync(Uri registry, ChosenCluster chosen, CancellationToken cancellationToken)
    {
        var run = await _clusters.ListAsync(registry.ToString(), cancellationToken);
        if (run.Value is not { } clusters)
            return (null, Problem(run, "sync"));
        return clusters.FirstOrDefault(c => c.Id == chosen.Id) is { } cluster
            ? (cluster, null)
            : (null, new ClusterProblem(SessionSyncFailure.NoCluster, $"The cluster {chosen.Name}, which this machine keeps to, was deleted from the registry.", WaysOn));
    }

    // The name a personal copy last synced as, which the registry's coverage lists it under until it is renamed there.
    private Func<LocalItem, string?> SyncedName(Uri registry) => item => item.Kind switch
    {
        ClusterItemKind.Skill => _skillLedger.Get(registry, item.Path) is { ProjectId: null, Name: { } name } ? name : null,
        ClusterItemKind.Agent => _agentLedger.Get(registry, item.Path) is { ProjectId: null } entry ? entry.Name : null,
        _ => null,
    };

    private Func<ProjectFacts, CancellationToken, Task<ApiResult<RemoteProject>>> Resolver(Uri registry) => async (facts, cancellationToken) =>
    {
        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        return lookup is { State: SessionState.Current, Session: { } session }
            ? await _projects.ResolveProjectAsync(registry, session.AccessToken, _machine.Get().Id, facts, cancellationToken)
            : ApiResult<RemoteProject>.Fail(lookup.Problem ?? "the sign-in cannot be used.");
    };

    // ── problems ──────────────────────────────────────────────────────────────────

    private static readonly (string, string)[] WaysOn =
        [("protostar sync OTHER", "keeps to another cluster"), ("protostar sync --all", "goes back to everything")];

    private static readonly ClusterProblem Unreadable = new(
        SessionSyncFailure.NoCluster, "The record of which cluster this machine keeps to cannot be read.",
        [("protostar sync NAME", "keeps to that cluster"), ("protostar sync --all", "goes back to everything")]);

    private static ClusterProblem NotWritten => new(
        SessionSyncFailure.NoCluster, $"Which cluster to keep to could not be written to {ProtostarPaths.ConfigDir()}.", []);

    private static ClusterProblem NotAsked(string? error) =>
        new(SessionSyncFailure.RegistryUnreachable, $"Could not ask the registry how the copies here stand. {error}".TrimEnd(), []);

    private static ClusterOpening Stop(ClusterProblem problem) => new(Problem: problem);

    private static ClusterProblem Problem<T>(ClusterRun<T> run, string command) => run switch
    {
        { Refusal: { Type: ClusterRefusal.UnknownCluster } refusal } => new ClusterProblem(SessionSyncFailure.NoCluster, refusal.Title,
        [
            ("protostar clusters list", "shows the ones you have"),
            .. command.Equals("sync all", StringComparison.OrdinalIgnoreCase) ? new[] { ("protostar sync --all", "syncs everything") } : [],
        ]),
        { Refusal: { } refusal } => new ClusterProblem(SessionSyncFailure.RegistryUnreachable, refusal.Title, []),
        { Failure: SessionSyncFailure.RegistryUnreachable } => new ClusterProblem(run.Failure, "Could not reach the registry to ask for the cluster.", []),
        { Failure: SessionSyncFailure.NotLoggedIn } => new ClusterProblem(run.Failure, "Not signed in.", [("protostar auth login", "signs in")]),
        { Failure: SessionSyncFailure.SessionExpired, Detail: null } => new ClusterProblem(run.Failure, "The sign-in has expired.", [("protostar auth login", "signs in again")]),
        _ => new ClusterProblem(run.Failure, run.Detail ?? "The registry could not be asked for the cluster.", []),
    };
}
