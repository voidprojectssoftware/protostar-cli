using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Setup;

namespace Protostar.Cli.Sync;

/// <summary>Brings this machine level with the registry: pushes, then pulls, skills, agents and memory.</summary>
/// <remarks>
/// Backs <c>protostar sync</c>. It runs the same <see cref="ISyncSteps"/> as <c>protostar setup</c>, and nothing else: it
/// does not sign in, install hooks, register the MCP server or back up sessions. When the cluster it keeps to carries a
/// configuration, applying it is one more step after memory. Last, it backs up this machine's setup as its snapshot.
/// </remarks>
internal interface ISyncService
{
    /// <summary>Checks the stored session, settles the cluster, then runs the skills, agents and memory steps in that order, reporting each as it finishes.</summary>
    /// <remarks>Every step runs even when an earlier one failed, so a registry that drops mid-run, or a refusal, is named without hiding the rest.</remarks>
    /// <param name="stepStarted">Told the cluster (<see cref="SetupStep.Cluster"/>) and each step as it begins.</param>
    /// <param name="confirmConfiguration">Shows the plan for the cluster's configuration and answers it; <c>null</c> writes nothing, as without a terminal.</param>
    /// <param name="confirmNew">
    /// Asks once, before any step, whether to install what another machine added since this machine last synced (cli#307);
    /// called only when there is something. <c>null</c> installs them, as <c>--yes</c> and a run with no terminal do.
    /// </param>
    Task<SyncResult> RunAsync(
        SyncScope scope, Action<SetupStepResult> stepFinished, CancellationToken cancellationToken, Action<SetupStep>? stepStarted = null,
        Func<PullPlan, PullAnswer>? confirmConfiguration = null, Func<IReadOnlyList<NewItem>, bool>? confirmNew = null);
}

/// <summary>Why a sync did not run its steps.</summary>
internal enum SyncStop
{
    None,

    /// <summary>The <c>--registry</c> URL was not valid; see <see cref="SyncResult.Detail"/>.</summary>
    InvalidRegistry,

    /// <summary>No harness was found on this machine, so there is nowhere to bring anything.</summary>
    NoHarness,

    /// <summary>There is no usable session for the registry; <c>protostar setup</c> signs in.</summary>
    NotSignedIn,

    /// <summary>The registry could not be reached to check the session.</summary>
    RegistryUnreachable,

    /// <summary>The cluster cannot be used; see <see cref="SyncResult.ClusterProblem"/>.</summary>
    NoCluster,
}

/// <summary>The result of a sync.</summary>
/// <param name="Registry">The registry synced with; <c>null</c> when the URL was invalid.</param>
/// <param name="Stop">Why no step ran, or <see cref="SyncStop.None"/>.</param>
/// <param name="Detail">The invalid URL's reason, for <see cref="SyncStop.InvalidRegistry"/>, or why the access token in use does not work or the credential store could not be read, for <see cref="SyncStop.NotSignedIn"/>.</param>
/// <param name="Steps">The skills, agents and memory steps, in order; empty when <paramref name="Stop"/> is set.</param>
internal sealed record SyncResult(Uri? Registry, SyncStop Stop, string? Detail, IReadOnlyList<SetupStepResult> Steps)
{
    /// <summary>Whether nothing was pushed because the access token in use is read-only.</summary>
    public bool PullOnly { get; init; }

    /// <summary>The cluster the sync kept to and what there is to say about it; <c>null</c> when it synced everything.</summary>
    public ClusterReport? Cluster { get; init; }

    /// <summary>The cluster <c>--all</c> made this machine forget.</summary>
    public string? ForgotCluster { get; init; }

    /// <summary>What another machine added since this machine last synced; empty on its first sync.</summary>
    public IReadOnlyList<NewItem> New { get; init; } = [];

    /// <summary>Why nothing was synced, for <see cref="SyncStop.NoCluster"/>.</summary>
    public ClusterProblem? ClusterProblem { get; init; }

    /// <summary>True when the steps ran, none failed, nothing was refused and nothing is left for the user to decide.</summary>
    /// <remarks>Not the same as level with the registry: something may have been left out, which is neither a failure nor a decision.</remarks>
    public bool Succeeded => Stop == SyncStop.None && NotBackedUp.Count == 0 &&
        Steps.All(s => s.Outcome is SetupOutcome.Done or SetupOutcome.AlreadyDone or SetupOutcome.Skipped);

    /// <summary>Skills and agents the push refused or could not tell from a same-name twin, unless the pull already made a decision of them.</summary>
    /// <remarks>Their step is not failed, as in <c>setup</c>, but their own push commands exit 1 for them, so a sync does too.</remarks>
    public IReadOnlyList<string> NotBackedUp =>
    [
        .. Steps.SelectMany(s => (s.SkillPush?.Entries ?? [])
            .Where(e => e.Outcome.Status is SkillPushStatus.Refused or SkillPushStatus.Conflict && s.SkillDecisions.All(d => d.Name != e.Skill.Name))
            .Select(e => $"Skill {e.Skill.Name}: {e.Outcome.Message}")),
        .. Steps.SelectMany(s => (s.AgentPush?.Entries ?? [])
            .Where(e => e.Outcome.Status is AgentPushStatus.Refused or AgentPushStatus.Conflict && s.AgentDecisions.All(d => d.Name != e.Agent.Name))
            .Select(e => $"Agent {e.Agent.Name ?? e.Agent.RelativePath}: {e.Outcome.Message}")),
    ];
}

/// <summary>Production <see cref="ISyncService"/>.</summary>
internal sealed class SyncService : ISyncService
{
    private readonly ISignInService _signIn;
    private readonly ISyncSteps _steps;
    private readonly IHarnessCatalog _catalog;
    private readonly IClusterChoice _clusters;
    private readonly INewItemFinder _newItems;
    private readonly ICheckoutFinder? _checkouts;

    public SyncService(ISignInService signIn, ISyncSteps steps, IHarnessCatalog catalog, IClusterChoice clusters, INewItemFinder? newItems = null,
        ICheckoutFinder? checkouts = null)
    {
        _checkouts = checkouts;
        _newItems = newItems ?? NoNewItems.Instance;
        _signIn = signIn;
        _steps = steps;
        _catalog = catalog;
        _clusters = clusters;
    }

    /// <inheritdoc />
    public async Task<SyncResult> RunAsync(
        SyncScope scope, Action<SetupStepResult> stepFinished, CancellationToken cancellationToken, Action<SetupStep>? stepStarted = null,
        Func<PullPlan, PullAnswer>? confirmConfiguration = null, Func<IReadOnlyList<NewItem>, bool>? confirmNew = null)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(scope.Registry);
        }
        catch (FormatException ex)
        {
            return new SyncResult(null, SyncStop.InvalidRegistry, ex.Message, []);
        }

        // Checked once up front, so a machine never signed in gets one line naming setup instead of three failed steps.
        var check = await _signIn.CheckAsync(registry, cancellationToken);
        if (check.Verification != SessionVerification.Verified)
        {
            var stop = check.Verification == SessionVerification.Unreachable ? SyncStop.RegistryUnreachable : SyncStop.NotSignedIn;
            return new SyncResult(registry, stop, check.Problem, []);
        }

        // Every step would be skipped, which is not success: a Dockerfile or entrypoint has only the exit code to go by.
        if (!_catalog.All.Any(h => h.TryLocate(scope.HarnessHome, out _)))
            return new SyncResult(registry, SyncStop.NoHarness, null, []);

        // Not tried at all, rather than refused once per step: the summary says it once.
        var pullOnly = check.Token is { ReadOnly: true };
        stepStarted?.Invoke(SetupStep.Cluster);
        var cluster = await _clusters.OpenAsync(new ClusterRequest(registry, scope.Registry, scope.HarnessHome, scope.ProjectStart, scope.Pick), cancellationToken);
        if (cluster.Problem is not null)
            return new SyncResult(registry, SyncStop.NoCluster, null, []) { ClusterProblem = cluster.Problem };

        scope = scope with { PullOnly = pullOnly, Cluster = cluster.Filter };
        var steps = new List<SetupStepResult>();

        // Run in a folder above the checkouts, such as ~/repos, sync brings each checkout below it its project's skills,
        // agents and memory, as setup does, and says which it found (cli#346). In a checkout, the steps bring that one.
        if (_checkouts is not null && scope.ProjectStart is { } start)
        {
            stepStarted?.Invoke(SetupStep.Checkouts);
            if (await _checkouts.FindBelowAsync(registry, start, cancellationToken) is { } search && (search.Found.Count > 0 || search.Error is not null))
            {
                scope = scope with { Checkouts = search.Found };
                var found = new SetupStepResult(SetupStep.Checkouts, search.Error is null ? SetupOutcome.AlreadyDone : SetupOutcome.Failed) { Checkouts = search };
                steps.Add(found);
                stepFinished(found);
            }
        }

        await _steps.PrimeAsync(scope, cancellationToken);
        scope = await NewItemsAsync(_newItems, scope, confirmNew, cancellationToken);
        foreach (var (step, run) in new (SetupStep, Func<SyncScope, CancellationToken, Task<SetupStepResult>>)[]
        {
            (SetupStep.Skills, _steps.SkillsAsync), (SetupStep.Agents, _steps.AgentsAsync), (SetupStep.Memory, _steps.MemoryAsync),
        })
        {
            stepStarted?.Invoke(step);
            var result = await run(scope, cancellationToken);
            steps.Add(result);
            stepFinished(result);
        }

        // Last, and only with a cluster that carries one: plain sync never applies a configuration (registry ADR 0004).
        if (cluster is { Configuration: { } configuration, Report: { } kept })
        {
            stepStarted?.Invoke(SetupStep.ClusterConfiguration);
            var applied = await _steps.ConfigurationAsync(scope, kept.Name, configuration, confirmConfiguration ?? (_ => PullAnswer.NoTerminal), cancellationToken);
            steps.Add(applied);
            stepFinished(applied);
        }

        // After the cluster's configuration, so the snapshot records what was applied; never filtered by the cluster, as it
        // is this machine's own record (registry ADR 0004), and nothing is sent when it is unchanged since its last backup.
        stepStarted?.Invoke(SetupStep.Configuration);
        var backup = await _steps.SetupBackupAsync(scope, cancellationToken);
        steps.Add(backup);
        stepFinished(backup);
        return new SyncResult(registry, SyncStop.None, null, steps)
        {
            PullOnly = pullOnly,
            Cluster = _clusters.Finish(cluster, steps),
            ForgotCluster = cluster.Forgot,
            New = scope.New,
        };
    }

    /// <summary>Finds what another machine added since this machine last synced, and asks once whether to install it; <c>setup</c> uses it too.</summary>
    /// <remarks>
    /// Only what was not declined before is asked about. A no is remembered, so the next sync leaves the same versions out
    /// without asking (cli#316); with no one to ask (<paramref name="confirm"/> <c>null</c>) the undecided ones are installed.
    /// </remarks>
    internal static async Task<SyncScope> NewItemsAsync(
        INewItemFinder finder, SyncScope scope, Func<IReadOnlyList<NewItem>, bool>? confirm, CancellationToken cancellationToken)
    {
        var found = await finder.FindAsync(scope, cancellationToken);
        if (found.Count == 0)
            return scope;

        var undecided = found.Where(i => !i.Declined).ToList();
        if (undecided.Count > 0 && confirm?.Invoke(undecided) == false)
        {
            finder.Decline(scope, undecided);
            found = [.. found.Select(i => i.Declined ? i : i with { Declined = true })];
        }
        return scope with { New = found };
    }
}
