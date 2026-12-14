using Protostar.Cli.Harness;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Clusters;

/// <summary>A skill or agent on this machine, as the cluster sees it.</summary>
/// <param name="Path">The skill's folder or the agent's file.</param>
/// <param name="ProjectRoot">The project folder it was found in; <c>null</c> for a personal one.</param>
internal sealed record LocalItem(ClusterItemKind Kind, string? Name, string Path, string? ProjectRoot)
{
    public static LocalItem Of(DiscoveredSkill skill) =>
        new(ClusterItemKind.Skill, skill.Name, skill.Path, skill.Scope == SkillScope.Project ? skill.ProjectRoot ?? skill.Path : null);

    public static LocalItem Of(DiscoveredAgent agent) =>
        new(ClusterItemKind.Agent, agent.Name, agent.Path, agent.Scope == AgentScope.Project ? agent.ProjectRoot : null);
}

/// <summary>Why the cluster this machine keeps to cannot be used, so nothing may be pushed or pulled.</summary>
/// <param name="Failure">The kind of failure; <see cref="SessionSyncFailure.NoCluster"/> when the registry was reached and the cluster is the problem.</param>
/// <param name="Message">What happened, for people.</param>
/// <param name="Ways">The commands that settle it, each with what it does; empty when there is nothing to choose.</param>
internal sealed record ClusterProblem(SessionSyncFailure Failure, string Message, IReadOnlyList<(string Command, string Does)> Ways)
{
    /// <summary>The message and the commands in one paragraph, for a log line.</summary>
    public string InOneLine => string.Join(' ', [Message, .. Ways.Select(w => $"`{w.Command}` {w.Does}.")]);
}

/// <summary>Which project a folder is in, and whether the cluster has it.</summary>
/// <param name="ProjectId">The project; <c>null</c> when the registry has none for the folder yet, which no cluster can have.</param>
internal sealed record FolderMembership(bool Included, Guid? ProjectId, string? ProjectName, ClusterProblem? Problem);

/// <summary>Decides what a push or pull on this machine may touch while it keeps to a cluster: the one place that does.</summary>
/// <remarks>
/// <para>
/// The sync steps and the hooks hand it to the skill, agent and memory services, which ask it about each item and apply
/// their own rules to what is left. Commands the user names items to (<c>skills push</c>, say) pass none.
/// </para>
/// <para>
/// <b>Pushed:</b> every personal skill and agent except those left alone (<see cref="ChosenCluster.LeftAlone"/>), and
/// everything of a member project. So what is made here later is backed up, and a copy of a member deleted or renamed in the
/// registry still reaches the rules for those. <b>Pulled:</b> members, and registry items this machine already has a copy of
/// that is not left alone, so a conflict in something made here is found.
/// </para>
/// <para>
/// A hook asks the registry only once there is something to send: the remembered record answers the rest. It then uses the
/// cluster as it is now, so one deleted since stops the push.
/// </para>
/// <para>
/// <b>Coverage.</b> A registry that lists <c>cluster-coverage</c> (registry#133) answers what the cluster covers, asked once where
/// the cluster is asked for. Membership is then decided from that answer: a personal copy is a member when a covered personal item
/// has the name it last synced as (from the ledger), or its own name when it never synced; a project is a member when the coverage
/// lists it. Without it, the remembered record decides, as before. What this machine leaves alone stays its own choice either way.
/// </para>
/// </remarks>
internal sealed class ClusterFilter
{
    private readonly ChosenCluster _chosen;
    private readonly HashSet<string> _leftAlone;
    private readonly HashSet<(ClusterItemKind, string)> _names;
    private readonly HashSet<(ClusterItemKind, string)> _here;
    private readonly Func<CancellationToken, Task<(RemoteCluster? Cluster, ClusterProblem? Problem)>> _find;
    private readonly Func<ProjectFacts, CancellationToken, Task<ApiResult<RemoteProject>>> _resolve;
    private readonly Func<string, ProjectFacts> _facts;
    private readonly Dictionary<string, FolderMembership> _folders = new(StringComparer.Ordinal);
    private (RemoteCluster? Cluster, ClusterProblem? Problem)? _current;
    private readonly Func<RemoteCluster, CancellationToken, Task<ClusterCoverage?>>? _cover;
    private readonly Func<LocalItem, string?> _syncedName;
    private ClusterCoverage? _coverage;
    private bool _covered;

    /// <param name="chosen">The remembered cluster.</param>
    /// <param name="here">The personal skills and agents on this machine; only <see cref="Brings"/> needs them.</param>
    /// <param name="find">Asks the registry for the cluster as it is now; called at most once.</param>
    /// <param name="resolve">Asks the registry which project a folder is in.</param>
    /// <param name="facts">Reads a folder's facts.</param>
    /// <param name="coverage">What the cluster covers, when the registry already answered it (<c>cluster-coverage</c>).</param>
    /// <param name="cover">Asks the registry what the cluster covers, after <paramref name="find"/>; <c>null</c> answers for a registry without it.</param>
    /// <param name="syncedName">The name a local copy last synced as, from the ledger; <c>null</c> for one that never synced.</param>
    public ClusterFilter(
        ChosenCluster chosen, IEnumerable<LocalItem> here,
        Func<CancellationToken, Task<(RemoteCluster? Cluster, ClusterProblem? Problem)>> find,
        Func<ProjectFacts, CancellationToken, Task<ApiResult<RemoteProject>>> resolve, Func<string, ProjectFacts> facts,
        ClusterCoverage? coverage = null, Func<RemoteCluster, CancellationToken, Task<ClusterCoverage?>>? cover = null, Func<LocalItem, string?>? syncedName = null)
    {
        _coverage = coverage;
        _covered = coverage is not null;
        _cover = cover;
        _syncedName = syncedName ?? (_ => null);
        _chosen = chosen;
        _leftAlone = new HashSet<string>(chosen.LeftAlone, StringComparer.Ordinal);
        _names = [.. chosen.Members.Where(m => m.Kind != ClusterItemKind.Project).Select(m => (m.Kind, m.Name))];
        _here = [.. here.Where(i => i.Name is not null && !LeavesAlone(i)).Select(i => (i.Kind, i.Name!))];
        _find = find;
        _resolve = resolve;
        _facts = facts;
    }

    /// <summary>Whether a personal item is in the cluster by its name. Never true for a project's item, whose project is what counts.</summary>
    public bool IsMember(LocalItem item) =>
        item.ProjectRoot is null && item.Name is { } name && (_coverage is { } coverage ? Covers(coverage, item, name) : _names.Contains((item.Kind, name)));

    // A personal copy the coverage lists: by the name it last synced as, or its own when it never synced.
    private bool Covers(ClusterCoverage coverage, LocalItem item, string name)
    {
        var synced = _syncedName(item) ?? name;
        return Covered(coverage, item.Kind).Any(c => c.ProjectId is null && c.Name == synced);
    }

    /// <summary>Whether a personal item is one this machine neither pushes, pulls nor reports. Offline.</summary>
    /// <remarks>Being in the cluster wins, so an item left alone and added to the cluster later is synced.</remarks>
    public bool LeavesAlone(LocalItem item) => item.ProjectRoot is null && _leftAlone.Contains(ClusterChoice.Normalize(item.Path)) && !IsMember(item);

    /// <summary>Whether a pull brings the registry's item of this name: a personal one, or one of <paramref name="projectId"/>.</summary>
    /// <param name="id">The registry item's id, when known: the coverage is matched by it.</param>
    public bool Brings(ClusterItemKind kind, string name, Guid? projectId, Guid? id = null) =>
        _coverage is { } coverage
            ? Covered(coverage, kind).Any(c => id is { } wanted ? c.Id == wanted : c.Name == name && c.ProjectId == projectId)
              || projectId is null && _here.Contains((kind, name))
            : projectId is not null ? HasProject(projectId) : _names.Contains((kind, name)) || _here.Contains((kind, name));

    /// <summary>Whether a pull says nothing of a copy here that no registry item claims: one left alone, or of a project the cluster does not have.</summary>
    public bool PassesOver(LocalItem item, Guid? projectId) => item.ProjectRoot is null ? LeavesAlone(item) : !HasProject(projectId);

    /// <summary>Whether a project is in the cluster, as of the last sync.</summary>
    public bool HasProject(Guid? projectId) =>
        _coverage is { } coverage ? coverage.Projects.Any(p => p.Id == projectId) : _chosen.Members.Any(m => m.Kind == ClusterItemKind.Project && m.Id == projectId);

    /// <summary>Which of <paramref name="items"/>, about to be pushed, the cluster does not let through, asking the registry.</summary>
    /// <remarks>Not asked at all for no items, so a hook with nothing to send stays offline.</remarks>
    public async Task<(IReadOnlySet<LocalItem> Outside, ClusterProblem? Problem)> OutsideAsync(IReadOnlyCollection<LocalItem> items, CancellationToken cancellationToken)
    {
        var outside = new HashSet<LocalItem>();
        if (items.Count == 0)
            return (outside, null);

        var (cluster, problem) = await CurrentAsync(cancellationToken);
        if (problem is not null)
            return (outside, problem);
        foreach (var item in items)
        {
            if (item.ProjectRoot is null)
            {
                // Taken out of the cluster since the last sync. Deleted looks the same from here, and is not to be sent either.
                var wasMember = item.Name is { } name && _names.Contains((item.Kind, name));
                if (_coverage is { } coverage ? wasMember && !Covers(coverage, item, item.Name!)
                    : IsMember(item) && !_chosen.Members.Any(m => m.Kind == item.Kind && m.Name == item.Name && Ids(cluster!, m.Kind).Contains(m.Id)))
                    outside.Add(item);
                continue;
            }

            var folder = await FolderAsync(_facts(item.ProjectRoot), cancellationToken);
            if (folder.Problem is not null)
                return (outside, folder.Problem);
            if (!folder.Included)
                outside.Add(item);
        }

        return (outside, null);
    }

    /// <summary>Which project the folder described by <paramref name="facts"/> is in and whether the cluster has it; asked once per folder.</summary>
    public async Task<FolderMembership> FolderAsync(ProjectFacts facts, CancellationToken cancellationToken)
    {
        if (_folders.TryGetValue(facts.WorkingDirectory, out var known))
            return known;

        var (cluster, problem) = await CurrentAsync(cancellationToken);
        if (problem is not null)
            return new FolderMembership(false, null, null, problem);
        var resolved = await _resolve(facts, cancellationToken);
        return _folders[facts.WorkingDirectory] = resolved.Ok
            ? new FolderMembership(
                resolved.Value!.ProjectId is { } id && (_coverage is { } coverage ? coverage.Projects.Any(p => p.Id == id) : Ids(cluster!, ClusterItemKind.Project).Contains(id)),
                resolved.Value.ProjectId, resolved.Value.Name, null)
            : new FolderMembership(false, null, null, new ClusterProblem(SessionSyncFailure.RegistryUnreachable,
                $"Could not tell which project {facts.Directory} is in, so not whether it is in the cluster {cluster!.Name}: {resolved.Error}", []));
    }

    // The cluster as it is now, and what it covers when the registry says, each asked at most once.
    private async Task<(RemoteCluster? Cluster, ClusterProblem? Problem)> CurrentAsync(CancellationToken cancellationToken)
    {
        _current ??= await _find(cancellationToken);
        if (!_covered && _current.Value is { Cluster: { } cluster, Problem: null } && _cover is not null)
        {
            _covered = true;
            _coverage = await _cover(cluster, cancellationToken);
        }

        return _current.Value;
    }

    private static IEnumerable<ClusterCoveredItem> Covered(ClusterCoverage coverage, ClusterItemKind kind) => kind switch
    {
        ClusterItemKind.Skill => coverage.Skills,
        ClusterItemKind.Agent => coverage.Agents,
        _ => [],
    };

    private static IEnumerable<Guid> Ids(RemoteCluster cluster, ClusterItemKind kind) => (kind switch
    {
        ClusterItemKind.Skill => cluster.Skills,
        ClusterItemKind.Agent => cluster.Agents,
        _ => cluster.Projects,
    }).Select(m => m.Id);
}
