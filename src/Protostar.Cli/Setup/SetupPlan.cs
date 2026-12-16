using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;
using Protostar.Cli.Sync;

namespace Protostar.Cli.Setup;

/// <summary>What setup is about to write on this machine, found before it writes anything (cli#336).</summary>
/// <remarks>
/// Shown first, and on a terminal without <c>--yes</c> asked about once, so nobody finds files in a checkout before they
/// have seen that setup would put them there (council wave 4). The counts come from the same comparisons the list
/// commands make, so they say what is new or newer in the registry; the pull that follows keeps its own rules, and a
/// local edit it keeps is reported by its step.
/// </remarks>
internal sealed record SetupPlan
{
    /// <summary>Skills, agents and memory files that would come down, by kind and folder.</summary>
    public IReadOnlyList<PlannedWrite> Writes { get; init; } = [];

    /// <summary>The settings files the capture hooks would be added to or changed in.</summary>
    public IReadOnlyList<string> Hooks { get; init; } = [];

    /// <summary>What another machine added since this machine last synced; installed with the rest on a yes.</summary>
    public IReadOnlyList<NewItem> New { get; init; } = [];

    /// <summary>The machine <c>--settings-from</c> names, with its plan or why there is none; <c>null</c> without the flag.</summary>
    public SetupOffer? Settings { get; init; }

    /// <summary>The one other machine's settings, offered off by default as a line of the plan; <c>null</c> when none is offered.</summary>
    /// <remarks>
    /// Offered only when there is someone to ask, without <c>--yes</c> or <c>--settings-from</c>, and when one other machine's
    /// setup is the obvious match (<see cref="SetupOffer.Candidate"/>). The plan's one question turns it on (council wave 5):
    /// there is no second question. A comparison that failed is kept here, so the configuration step can say so, but not asked about.
    /// </remarks>
    public SetupOffer? Offer { get; init; }

    /// <summary>Whether <see cref="Offer"/> would change something here, so the plan shows it and its question can turn it on.</summary>
    public bool Offers => Offer?.Planned?.Value?.Chosen(force: false, flagged: true).Count > 0;

    /// <summary>Checkouts of the registry's projects that setup found, the one it runs in first; each is named in the plan, also with nothing to bring.</summary>
    public IReadOnlyList<FoundCheckout> Checkouts { get; init; } = [];

    /// <summary>Whether the plan writes nothing on this machine, so there is nothing to show or ask.</summary>
    public bool IsEmpty => Writes.Count == 0 && Hooks.Count == 0 && Settings is null && !Offers;
}

/// <summary>What would come down into one folder.</summary>
/// <param name="Kind">Skills, agents or memory files.</param>
/// <param name="Directory">Where they go.</param>
/// <param name="Project">The project they belong to; <c>null</c> for personal ones.</param>
/// <param name="New">How many are not here yet.</param>
/// <param name="Updated">How many are here and newer in the registry.</param>
internal sealed record PlannedWrite(PlannedKind Kind, string Directory, string? Project, int New, int Updated);

/// <summary>What a <see cref="PlannedWrite"/> brings.</summary>
internal enum PlannedKind
{
    Skill,
    Agent,
    Memory,
}

/// <summary>Finds what setup's pulls would bring down, without writing anything.</summary>
internal interface ISetupPlanner
{
    /// <summary>The skills, agents and memory files a sync in <paramref name="scope"/> would bring here, by folder.</summary>
    /// <remarks>Never fails: what the registry does not answer is left out, and the step that runs later says why.</remarks>
    Task<IReadOnlyList<PlannedWrite>> PlanAsync(SyncScope scope, CancellationToken cancellationToken);
}

/// <summary>An <see cref="ISetupPlanner"/> that finds nothing to bring down.</summary>
internal sealed class NoSetupPlanner : ISetupPlanner
{
    public static readonly NoSetupPlanner Instance = new();

    /// <inheritdoc />
    public Task<IReadOnlyList<PlannedWrite>> PlanAsync(SyncScope scope, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PlannedWrite>>([]);
}

/// <summary>Production <see cref="ISetupPlanner"/>: compares as <c>skills list</c>, <c>agents list</c> and <c>memories list</c> do.</summary>
internal sealed class SetupPlanner : ISetupPlanner
{
    private readonly ISkillPullService _skills;
    private readonly IAgentPullService _agents;
    private readonly IMemorySyncService _memory;
    private readonly IHarnessCatalog _catalog;

    public SetupPlanner(ISkillPullService skills, IAgentPullService agents, IMemorySyncService memory, IHarnessCatalog catalog)
    {
        _catalog = catalog;
        _skills = skills;
        _agents = agents;
        _memory = memory;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PlannedWrite>> PlanAsync(SyncScope scope, CancellationToken cancellationToken)
    {
        var writes = new List<PlannedWrite>();
        // Personal items from the first comparison only, project items from each checkout's, the one setup runs in
        // included (cli#344): every folder once.
        var starts = new List<(string? Start, FoundCheckout? Checkout)> { (scope.ProjectStart, null) };
        starts.AddRange(Checkouts(scope).Select(c => ((string?)c.Directory, (FoundCheckout?)c)));
        var held = scope.New.Where(i => i.Declined).Select(i => (i.Kind, i.Name, i.ProjectId)).ToHashSet();

        foreach (var (start, checkout) in starts)
        {
            bool Wanted(Guid? projectId) => checkout is null ? projectId is null : projectId == checkout.ProjectId;

            var skills = await _skills.CompareAsync(new SkillRemoteRequest(null, scope.HarnessHome, scope.Registry, start), cancellationToken);
            writes.AddRange(skills.Skills
                .Where(c => c is { State: SkillSyncState.NotInstalled or SkillSyncState.UpdateAvailable, Remote: { } r } && Wanted(r.ProjectId) &&
                    scope.Cluster?.Brings(ClusterItemKind.Skill, r.Name, r.ProjectId, r.Id) != false && !held.Contains((ClusterItemKind.Skill, r.Name, r.ProjectId)))
                .Select(c => (c, Directory: c.Harness is ISkillCapability capability && c.Harness.TryLocate(scope.HarnessHome, out var location)
                    ? checkout is null ? capability.GlobalSkillsDirectory(location) : capability.ProjectSkillsDirectory(checkout.Directory)
                    : null))
                .Where(x => x.Directory is not null)
                .GroupBy(x => x.Directory!)
                .Select(g => new PlannedWrite(PlannedKind.Skill, g.Key, checkout?.ProjectName,
                    g.Count(x => x.c.State == SkillSyncState.NotInstalled), g.Count(x => x.c.State == SkillSyncState.UpdateAvailable))));

            var agents = await _agents.CompareAsync(new AgentRemoteRequest(null, scope.HarnessHome, scope.Registry, start), cancellationToken);
            writes.AddRange(agents.Agents
                .Where(c => c is { State: AgentSyncState.NotInstalled or AgentSyncState.UpdateAvailable, Remote: { } r } && Wanted(r.ProjectId) &&
                    scope.Cluster?.Brings(ClusterItemKind.Agent, r.Name, r.ProjectId, r.Id) != false && !held.Contains((ClusterItemKind.Agent, r.Name, r.ProjectId)))
                .Select(c => (c, Directory: c.Harness is IAgentCapability capability && c.Harness.TryLocate(scope.HarnessHome, out var location)
                    ? checkout is null ? capability.GlobalAgentsDirectory(location) : capability.ProjectAgentsDirectory(checkout.Directory)
                    : null))
                .Where(x => x.Directory is not null)
                .GroupBy(x => x.Directory!)
                .Select(g => new PlannedWrite(PlannedKind.Agent, g.Key, checkout?.ProjectName,
                    g.Count(x => x.c.State == AgentSyncState.NotInstalled), g.Count(x => x.c.State == AgentSyncState.UpdateAvailable))));
        }

        writes.AddRange(await MemoryAsync(scope, cancellationToken));
        return writes;
    }

    // The registry's memory files of each checkout's project that this machine has no copy of. Memory goes to the harness's
    // folder for the checkout, not into the checkout, so the destination is that folder.
    private async Task<IEnumerable<PlannedWrite>> MemoryAsync(SyncScope scope, CancellationToken cancellationToken)
    {
        var checkouts = Checkouts(scope).ToList();
        if (checkouts.Count == 0)
            return [];
        var listed = await _memory.ListAsync(
            new MemoryListRequest(scope.Registry, scope.HarnessHome, null, LocalOnly: false, scope.ProjectStart ?? Environment.CurrentDirectory), cancellationToken);
        if (listed.Failure != Sessions.SessionSyncFailure.None)
            return [];

        var writes = new List<PlannedWrite>();
        foreach (var checkout in checkouts)
        {
            var files = listed.Projects.Where(p => p.ProjectId == checkout.ProjectId).SelectMany(p => p.Files)
                .Count(f => f.DeletedAt is null && !f.Copies.Any(c => c.ThisMachine && c.State is not null));
            if (files == 0)
                continue;
            var folder = MemoryFolder(scope.HarnessHome, checkout.Directory);
            if (folder is not null)
                writes.Add(new PlannedWrite(PlannedKind.Memory, folder, checkout.ProjectName, files, 0));
        }

        return writes;
    }

    // The checkout setup runs in first, then the others it found.
    private static IEnumerable<FoundCheckout> Checkouts(SyncScope scope) =>
        scope.StartCheckout is { } start ? [start, .. scope.Checkouts] : scope.Checkouts;

    private string? MemoryFolder(string? harnessHome, string checkout)
    {
        foreach (var harness in _catalog.All)
        {
            if (harness is IMemoryCapability memory && harness.TryLocate(harnessHome, out var location))
                return memory.MemoryFolderFor(location, checkout);
        }

        return null;
    }
}
