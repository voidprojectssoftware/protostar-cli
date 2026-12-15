using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Setup;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Sync;

/// <summary>Where a push-then-pull run applies.</summary>
/// <param name="Registry">The <c>--registry</c> option; <c>null</c> falls back to the environment, the saved default, then the built-in one.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="ProjectStart">
/// The folder whose project skills and agents are pushed and pulled, and whose checkout gets its memory even before the
/// harness has opened it; <c>null</c> syncs global skills, personal agents and the memory of recorded checkouts only.
/// </param>
/// <param name="PullOnly">Do not push: the access token in use is read-only. The steps' push results are then <c>null</c>.</param>
internal sealed record SyncScope(string? Registry, string? HarnessHome, string? ProjectStart, bool PullOnly = false)
{
    /// <summary>The cluster asked for, which <see cref="IClusterChoice.OpenAsync"/> turns into <see cref="Cluster"/>.</summary>
    public ClusterPick Pick { get; init; } = new();

    /// <summary>What the cluster this machine keeps to lets through; <c>null</c> for everything. The steps pass it on and never read it.</summary>
    public ClusterFilter? Cluster { get; init; }

    /// <summary>Other checkouts of the registry's projects that setup found on this machine, besides the one <see cref="ProjectStart"/> is in.</summary>
    /// <remarks>Each gets its project's skills, agents and memory pulled into it. Nothing is pushed from them: only <see cref="ProjectStart"/>'s checkout is pushed, as before.</remarks>
    public IReadOnlyList<FoundCheckout> Checkouts { get; init; } = [];

    /// <summary>The checkout <see cref="ProjectStart"/> is in, when setup found it is in one of the registry's projects.</summary>
    /// <remarks>Only setup's plan reads it: the steps pull that checkout through <see cref="ProjectStart"/>.</remarks>
    public FoundCheckout? StartCheckout { get; init; }

    /// <summary>What another machine added since this machine last synced (<see cref="INewItemFinder"/>), which the steps report.</summary>
    public IReadOnlyList<NewItem> New { get; init; } = [];

    /// <summary>Whether to leave <see cref="New"/> in the registry: the person answered no to installing them here.</summary>
    public bool HoldNew { get; init; }

    /// <summary>The items of <paramref name="kind"/> a pull leaves alone, as the pull requests take them.</summary>
    internal IReadOnlyList<(string Name, Guid? ProjectId)> Held(ClusterItemKind kind) =>
        HoldNew ? [.. New.Where(i => i.Kind == kind).Select(i => (i.Name, i.ProjectId))] : [];
}

/// <summary>Pushes then pulls skills, agents and memory, one module at a time, for <c>setup</c> and <c>sync</c>.</summary>
/// <remarks>
/// Each step only composes the module's own push and pull services and classifies what they did, so the rules (never
/// over a local file, tombstones, dismissals, unsynced copies) stay in the modules (ADR 0003). Nothing is forced: what
/// only the user can settle comes back as <see cref="SetupOutcome.NeedsDecision"/>.
/// </remarks>
internal interface ISyncSteps
{
    /// <summary>Asks the registry once how every skill and agent copy in <paramref name="scope"/> stands, so the steps that follow need not ask.</summary>
    /// <remarks>
    /// Only a registry that lists <c>sync-state</c> is asked (registry ADR 0007); with an older one, or no session, this does
    /// nothing and each step decides with the CLI's own rules, as before. Never fails: a step that finds no answer decides
    /// the old way. A fake that does not prime does nothing.
    /// </remarks>
    Task PrimeAsync(SyncScope scope, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Pushes this machine's skills, then pulls the registry's, as <c>skills push</c> and <c>skills pull</c> do.</summary>
    Task<SetupStepResult> SkillsAsync(SyncScope scope, CancellationToken cancellationToken);

    /// <summary>Pushes this machine's agents, then pulls the registry's, as <c>agents push</c> and <c>agents pull</c> do.</summary>
    Task<SetupStepResult> AgentsAsync(SyncScope scope, CancellationToken cancellationToken);

    /// <summary>Pushes this machine's memory, then pulls the registry's, as <c>memories push</c> and <c>memories pull</c> do.</summary>
    Task<SetupStepResult> MemoryAsync(SyncScope scope, CancellationToken cancellationToken);

    /// <summary>Applies the configuration the cluster carries, as <c>configs pull NAME</c> does: a preview, then <paramref name="ask"/>, then the writes.</summary>
    /// <param name="scope">Where to apply it.</param>
    /// <param name="cluster">The cluster's name, for the report.</param>
    /// <param name="configuration">The configuration the cluster carries.</param>
    /// <param name="ask">Shows the plan and answers it; called only when something would be written.</param>
    /// <param name="cancellationToken">Cancels the planning.</param>
    /// <remarks>Never with <c>--force</c>: an entry changed here and in the configuration is left for the person.</remarks>
    Task<SetupStepResult> ConfigurationAsync(
        SyncScope scope, string cluster, RemoteClusterMember configuration, Func<PullPlan, PullAnswer> ask, CancellationToken cancellationToken);

    /// <summary>Backs up this machine's setup as its snapshot, as <c>configs push</c> does, unless it is unchanged since its last backup.</summary>
    /// <remarks>
    /// Never filtered by <see cref="SyncScope.Cluster"/>: a snapshot is this machine's own record (registry ADR 0004). Skipped,
    /// as expected, with a read-only access token. A fake that does not back up says the setup is unchanged.
    /// </remarks>
    Task<SetupStepResult> SetupBackupAsync(SyncScope scope, CancellationToken cancellationToken) =>
        Task.FromResult(new SetupStepResult(SetupStep.Configuration, SetupOutcome.AlreadyDone));
}

/// <summary>Production <see cref="ISyncSteps"/>.</summary>
internal sealed class SyncSteps : ISyncSteps
{
    private readonly ISkillPushService _skillPush;
    private readonly ISkillPullService _skillPull;
    private readonly IAgentPushService _agentPush;
    private readonly IAgentPullService _agentPull;
    private readonly IMemorySyncService _memory;
    private readonly IConfigurationService _configurations;
    private readonly IAccessTokenProvider _tokens;
    private readonly ISyncStateAnswers _answers;

    public SyncSteps(ISkillPushService skillPush, ISkillPullService skillPull, IAgentPushService agentPush, IAgentPullService agentPull,
        IMemorySyncService memory, IConfigurationService configurations, IAccessTokenProvider tokens, ISyncStateAnswers answers)
    {
        _tokens = tokens;
        _answers = answers;
        _skillPush = skillPush;
        _skillPull = skillPull;
        _agentPush = agentPush;
        _agentPull = agentPull;
        _memory = memory;
        _configurations = configurations;
    }

    // One question per copy the skills and agents steps will look at: this folder's and each other checkout's, global and
    // personal ones included (the same question twice is asked once). Asked before either step pushes, so the push and
    // the pull of both modules find every answer here and the whole sync sends one sync-state request.
    /// <inheritdoc />
    public async Task PrimeAsync(SyncScope scope, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(scope.Registry);
        }
        catch (FormatException)
        {
            return;
        }

        if (!await _answers.DecidesAsync(registry, cancellationToken))
            return;
        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return;

        var questions = new List<SyncStateQuestion>();
        foreach (var start in (string?[])[scope.ProjectStart, .. scope.Checkouts.Select(c => c.Directory)])
        {
            questions.AddRange(await _skillPush.SyncStateQuestionsAsync(
                new SkillPushRequest([], null, scope.HarnessHome, start, scope.Registry) { Cluster = scope.Cluster }, session.AccessToken, cancellationToken));
            questions.AddRange(await _agentPush.SyncStateQuestionsAsync(
                new AgentPushRequest([], null, scope.HarnessHome, start, scope.Registry) { Cluster = scope.Cluster }, session.AccessToken, cancellationToken));
        }

        await _answers.AskAsync(registry, session.AccessToken, questions, cancellationToken);
    }

    // Push before pull, so a skill changed here is backed up before the pull compares it: otherwise the pull would
    // keep it as "local changes" and leave it un-backed-up. A push the registry refused as stale is recorded by the push
    // service, so the pull that follows shows the copy as changed here and in the registry and keeps it. That, a
    // conflict, and a copy of a skill deleted or renamed in the registry that the pull keeps (it renames an unedited one
    // to follow a rename) need the user's decision: the step says so, but they are not failures, since running again
    // would not change them.
    /// <inheritdoc />
    public async Task<SetupStepResult> SkillsAsync(SyncScope scope, CancellationToken cancellationToken)
    {
        var push = scope.PullOnly ? null : await _skillPush.PushAsync(
            new SkillPushRequest([], null, scope.HarnessHome, scope.ProjectStart, scope.Registry) { Cluster = scope.Cluster }, cancellationToken);
        var pull = await _skillPull.PullAsync(
            new SkillPullRequest([], null, scope.HarnessHome, scope.Registry, Force: false, scope.ProjectStart) { Cluster = scope.Cluster, Held = scope.Held(ClusterItemKind.Skill) }, cancellationToken);
        foreach (var checkout in pull.Failure == SkillPullRunFailure.None ? scope.Checkouts : [])
        {
            var there = await _skillPull.PullAsync(
                new SkillPullRequest([], null, scope.HarnessHome, scope.Registry, Force: false, checkout.Directory) { Cluster = scope.Cluster, Held = scope.Held(ClusterItemKind.Skill) }, cancellationToken);
            pull = there.Failure != SkillPullRunFailure.None
                ? there with { Entries = pull.Entries }
                : pull with { Entries = [.. pull.Entries.Where(e => !Handled(e.Status == SkillPullStatus.OtherProject, e.Project, checkout)), .. there.Entries.Where(e => e.Status != SkillPullStatus.OtherProject && In(e.Path, e.Project, checkout))], Warning = pull.Warning ?? there.Warning };
        }

        var outcome = pull switch
        {
            { Failure: SkillPullRunFailure.NoHarness } => SetupOutcome.Skipped,
            _ when pull.Failure != SkillPullRunFailure.None || pull.Entries.Any(e => e.Status == SkillPullStatus.Failed) => SetupOutcome.Failed,
            _ when push is not null && (push.Failure != SkillPushRunFailure.None || push.Entries.Any(e => e.Outcome.Status == SkillPushStatus.Failed)) => SetupOutcome.Failed,
            _ when push?.Entries.Any(e => e.Outcome.Status == SkillPushStatus.Created) == true ||
                pull.Entries.Any(e => e.Status is SkillPullStatus.Installed or SkillPullStatus.Updated or SkillPullStatus.FollowedRename) => SetupOutcome.Done,
            _ => SetupOutcome.AlreadyDone,
        };
        var step = new SetupStepResult(SetupStep.Skills, outcome, outcome == SetupOutcome.Skipped ? SetupSkip.NoHarness : SetupSkip.None)
        {
            SkillPush = push,
            Skills = pull,
            New = [.. scope.New.Where(i => i.Kind == ClusterItemKind.Skill)],
            HeldNew = scope.HoldNew,
        };
        return WithDecisions(step);
    }

    // The agents' copy of SkillsAsync: personal agents, and the agents of the project the folder is in, by the same rules
    // (ADR 0003; cli#143). A registry without agents or agent downloads is skipped, not failed: running again would not
    // change it, only updating the registry would.
    /// <inheritdoc />
    public async Task<SetupStepResult> AgentsAsync(SyncScope scope, CancellationToken cancellationToken)
    {
        var push = scope.PullOnly ? null : await _agentPush.PushAsync(
            new AgentPushRequest([], null, scope.HarnessHome, scope.ProjectStart, scope.Registry) { Cluster = scope.Cluster }, cancellationToken);
        var pull = await _agentPull.PullAsync(
            new AgentPullRequest([], null, scope.HarnessHome, scope.Registry, Force: false, scope.ProjectStart) { Cluster = scope.Cluster, Held = scope.Held(ClusterItemKind.Agent) }, cancellationToken);
        foreach (var checkout in pull.Failure == AgentPullRunFailure.None ? scope.Checkouts : [])
        {
            var there = await _agentPull.PullAsync(
                new AgentPullRequest([], null, scope.HarnessHome, scope.Registry, Force: false, checkout.Directory) { Cluster = scope.Cluster, Held = scope.Held(ClusterItemKind.Agent) }, cancellationToken);
            pull = there.Failure != AgentPullRunFailure.None
                ? there with { Entries = pull.Entries }
                : pull with { Entries = [.. pull.Entries.Where(e => !Handled(e.Status == AgentPullStatus.OtherProject, e.Project, checkout)), .. there.Entries.Where(e => e.Status != AgentPullStatus.OtherProject && In(e.Path, e.Project, checkout))], Warning = pull.Warning ?? there.Warning };
        }

        var outcome = pull switch
        {
            { Failure: AgentPullRunFailure.NoHarness or AgentPullRunFailure.RegistryTooOld } => SetupOutcome.Skipped,
            _ when pull.Failure != AgentPullRunFailure.None || pull.Entries.Any(e => e.Status == AgentPullStatus.Failed) => SetupOutcome.Failed,
            _ when push is not null && (push.Failure != AgentPushRunFailure.None || push.Entries.Any(e => e.Outcome.Status == AgentPushStatus.Failed)) => SetupOutcome.Failed,
            _ when push?.Entries.Any(e => e.Outcome.Status == AgentPushStatus.Created) == true ||
                pull.Entries.Any(e => e.Status is AgentPullStatus.Installed or AgentPullStatus.Updated or AgentPullStatus.FollowedRename) => SetupOutcome.Done,
            _ => SetupOutcome.AlreadyDone,
        };
        var skip = pull.Failure switch
        {
            AgentPullRunFailure.NoHarness => SetupSkip.NoHarness,
            AgentPullRunFailure.RegistryTooOld => SetupSkip.RegistryTooOld,
            _ => SetupSkip.None,
        };
        return WithDecisions(new SetupStepResult(SetupStep.Agents, outcome, skip)
        {
            AgentPush = push,
            AgentPull = pull,
            New = [.. scope.New.Where(i => i.Kind == ClusterItemKind.Agent)],
            HeldNew = scope.HoldNew,
        });
    }

    // Push before pull for the same reason as skills: a file changed here reaches the registry first, so the pull sees it
    // as this machine's latest version rather than a local change. A file changed here and on another machine is kept and
    // the other version written beside it by the pull; merging the two is the user's decision.
    /// <inheritdoc />
    public async Task<SetupStepResult> MemoryAsync(SyncScope scope, CancellationToken cancellationToken)
    {
        var push = scope.PullOnly ? null : await _memory.PushAsync(
            new MemoryPushRequest(scope.Registry, scope.HarnessHome, Start: scope.ProjectStart) { Cluster = scope.Cluster }, cancellationToken);
        var pull = await _memory.PullAsync(new MemoryPullRequest(scope.Registry, scope.HarnessHome, [.. scope.Checkouts.Select(c => c.Directory)], scope.ProjectStart) { Cluster = scope.Cluster }, cancellationToken);
        var outcome = pull switch
        {
            { NoHarness: true } => SetupOutcome.Skipped,
            { Complete: false } => SetupOutcome.Failed,
            _ when push is { Complete: false } => SetupOutcome.Failed,
            _ when push?.Folders.Any(f => f.Uploaded + f.Deleted > 0) == true || pull.Written > 0 || pull.Updated > 0 => SetupOutcome.Done,
            _ => SetupOutcome.AlreadyDone,
        };
        var step = new SetupStepResult(SetupStep.Memory, outcome, outcome == SetupOutcome.Skipped ? SetupSkip.NoHarness : SetupSkip.None)
        {
            MemoryPush = push,
            MemoryPull = pull,
        };
        return WithDecisions(step);
    }

    // A pull run in a found checkout also reports the global items the first pull did, and every other project as elsewhere:
    // only what it did in that checkout is kept, and the first pull's "elsewhere" line for that project goes, as it now has one.
    private static bool In(string path, string? project, FoundCheckout checkout) =>
        project is not null && CheckoutScan.Holds(checkout.Directory, path);

    private static bool Handled(bool elsewhere, string? project, FoundCheckout checkout) =>
        elsewhere && string.Equals(project, checkout.ProjectName, StringComparison.Ordinal);

    /// <inheritdoc />
    public async Task<SetupStepResult> ConfigurationAsync(
        SyncScope scope, string cluster, RemoteClusterMember configuration, Func<PullPlan, PullAnswer> ask, CancellationToken cancellationToken)
    {
        var result = new ClusterConfigurationResult(cluster, configuration.Name)
        {
            Planned = await _configurations.PlanPullAsync(scope.Registry, scope.HarnessHome, ConfigSide.Named(configuration.Name), cancellationToken),
        };
        SetupStepResult Step(SetupOutcome outcome, SetupSkip skip = SetupSkip.None) =>
            WithDecisions(new SetupStepResult(SetupStep.ClusterConfiguration, outcome, skip) { ClusterConfiguration = result });

        if (result.Planned.Value is not { } plan)
            return Step(SetupOutcome.Failed);
        if (plan.Chosen(force: false, flagged: true).Count == 0)
            return Step(SetupOutcome.AlreadyDone);

        result = result with { Answer = ask(plan) };
        switch (result.Answer)
        {
            case PullAnswer.NoTerminal:
                return Step(SetupOutcome.NeedsDecision);
            case PullAnswer.Declined:
                return Step(SetupOutcome.Skipped, SetupSkip.Declined);
        }

        result = result with { Pulled = _configurations.ApplyPull(plan, force: false, flagged: result.Answer == PullAnswer.Write) };
        return result.Pulled.Failed.Count > 0 ? Step(SetupOutcome.Failed)
            : result.Pulled.Skipped.Count > 0 ? Step(SetupOutcome.Skipped, SetupSkip.NoClaudeCommand)
            : Step(result.Pulled.Outcomes.Count > 0 ? SetupOutcome.Done : SetupOutcome.AlreadyDone);
    }

    /// <inheritdoc />
    public async Task<SetupStepResult> SetupBackupAsync(SyncScope scope, CancellationToken cancellationToken) =>
        scope.PullOnly
            ? new SetupStepResult(SetupStep.Configuration, SetupOutcome.Skipped, SetupSkip.ReadOnlyToken)
            : BackupStep(await _configurations.BackUpAsync(scope.Registry, scope.HarnessHome, cancellationToken));

    /// <summary>The Configuration step for a backup of this machine's setup, for <c>sync</c> and <c>setup</c> alike.</summary>
    /// <remarks>A registry too old for snapshots, or no Claude Code here, is a skip: running again would not change it.</remarks>
    internal static SetupStepResult BackupStep(ConfigRun<ConfigPush> push)
    {
        var (outcome, skip) = push switch
        {
            { Value: { Created: true } } => (SetupOutcome.Done, SetupSkip.None),
            { Ok: true } => (SetupOutcome.AlreadyDone, SetupSkip.None),
            { Refusal.Type: ConfigurationService.NoHarness } => (SetupOutcome.Skipped, SetupSkip.NoHarness),
            { Failure: SessionSyncFailure.Incompatible } => (SetupOutcome.Skipped, SetupSkip.RegistryTooOld),
            _ => (SetupOutcome.Failed, SetupSkip.None),
        };
        return new SetupStepResult(SetupStep.Configuration, outcome, skip) { ConfigPush = push };
    }

    // A choice still open never reads as finished; a failure stays a failure.
    private static SetupStepResult WithDecisions(SetupStepResult step) =>
        step.Outcome is SetupOutcome.Done or SetupOutcome.AlreadyDone && step.Decisions > 0
            ? step with { Outcome = SetupOutcome.NeedsDecision }
            : step;
}
