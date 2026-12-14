using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Sync;

/// <summary>A skill or agent another machine added to the registry since this machine last synced, not on this machine yet.</summary>
/// <param name="Kind"><see cref="ClusterItemKind.Skill"/> or <see cref="ClusterItemKind.Agent"/>.</param>
/// <param name="Name">The registry's name for it.</param>
/// <param name="ProjectId">Its project; <c>null</c> for a personal one.</param>
/// <param name="Project">Its project's name, for people; <c>null</c> for a personal one.</param>
/// <param name="Machine">The machine that pushed its current version, by name, or as an unregistered machine by the start of its id; <c>null</c> when the registry does not say.</param>
internal sealed record NewItem(ClusterItemKind Kind, string Name, Guid? ProjectId, string? Project, string? Machine);

/// <summary>Finds what another machine added to the registry since this machine last synced, before <c>sync</c> or <c>setup</c> pulls it (cli#307).</summary>
/// <remarks>
/// The baseline is the sync ledgers: an item no ledger entry of this machine names, for this registry, has never synced
/// here, so it is new. On a machine whose ledgers hold nothing for the registry, its first sync, everything is new and
/// nothing is returned: setup on a new laptop brings everything down and says so step by step, without a question per item.
/// An item this machine pushed itself is always in its ledger, and one whose current version this machine pushed is
/// not another machine's, so neither is returned.
/// </remarks>
internal interface INewItemFinder
{
    /// <summary>The skills and agents new from other machines that a pull in <paramref name="scope"/> would install; empty on a first sync.</summary>
    /// <remarks>Never fails: a listing the registry does not answer finds nothing, and the pull that follows says why.</remarks>
    Task<IReadOnlyList<NewItem>> FindAsync(SyncScope scope, CancellationToken cancellationToken);
}

/// <summary>An <see cref="INewItemFinder"/> that finds nothing: a pull then installs what it finds, as before cli#307.</summary>
internal sealed class NoNewItems : INewItemFinder
{
    public static readonly NoNewItems Instance = new();

    /// <inheritdoc />
    public Task<IReadOnlyList<NewItem>> FindAsync(SyncScope scope, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<NewItem>>([]);
}

/// <summary>Production <see cref="INewItemFinder"/>: compares, as <c>skills list</c> and <c>agents list</c> do, and reads the ledgers.</summary>
internal sealed class NewItemFinder : INewItemFinder
{
    private readonly ISkillPullService _skills;
    private readonly IAgentPullService _agents;
    private readonly ISkillLedger _skillLedger;
    private readonly IAgentLedger _agentLedger;
    private readonly IMachineIdentity _machine;

    public NewItemFinder(ISkillPullService skills, IAgentPullService agents, ISkillLedger skillLedger, IAgentLedger agentLedger, IMachineIdentity machine)
    {
        _skills = skills;
        _agents = agents;
        _skillLedger = skillLedger;
        _agentLedger = agentLedger;
        _machine = machine;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<NewItem>> FindAsync(SyncScope scope, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(scope.Registry);
        }
        catch (FormatException)
        {
            return [];
        }

        var skillsSynced = _skillLedger.Entries(registry).Values.Select(e => (e.Name, e.ProjectId)).ToHashSet();
        var agentsSynced = _agentLedger.Entries(registry).Values.Select(e => ((string?)e.Name, e.ProjectId)).ToHashSet();
        if (skillsSynced.Count + agentsSynced.Count == 0)
            return [];

        var thisMachine = _machine.Get().Id;
        bool Others(RegistryProvenance? provenance) => provenance?.MachineId is not { } id || id != thisMachine;
        var found = new List<NewItem>();
        foreach (var start in (string?[])[scope.ProjectStart, .. scope.Checkouts.Select(c => c.Directory)])
        {
            var skills = await _skills.CompareAsync(new SkillRemoteRequest(null, scope.HarnessHome, scope.Registry, start), cancellationToken);
            found.AddRange(skills.Skills
                .Where(c => c is { State: SkillSyncState.NotInstalled, Remote: { } r } && Others(r.Provenance) &&
                    !skillsSynced.Contains((r.Name, r.ProjectId)) && scope.Cluster?.Brings(ClusterItemKind.Skill, r.Name, r.ProjectId, r.Id) != false)
                .Select(c => new NewItem(ClusterItemKind.Skill, c.Remote!.Name, c.Remote.ProjectId, c.Remote.ProjectName, Machines.MachineLabels.PushedBy(c.Remote.Provenance))));

            var agents = await _agents.CompareAsync(new AgentRemoteRequest(null, scope.HarnessHome, scope.Registry, start), cancellationToken);
            found.AddRange(agents.Agents
                .Where(c => c is { State: AgentSyncState.NotInstalled, Remote: { } r } && Others(r.Provenance) &&
                    !agentsSynced.Contains((r.Name, r.ProjectId)) && scope.Cluster?.Brings(ClusterItemKind.Agent, r.Name, r.ProjectId, r.Id) != false)
                .Select(c => new NewItem(ClusterItemKind.Agent, c.Remote!.Name, c.Remote.ProjectId, c.Remote.ProjectName, Machines.MachineLabels.PushedBy(c.Remote.Provenance))));
        }

        // One per item, however many harnesses or checkouts would take it.
        return [.. found.DistinctBy(i => (i.Kind, i.Name, i.ProjectId)).OrderBy(i => i.Kind).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)];
    }
}
