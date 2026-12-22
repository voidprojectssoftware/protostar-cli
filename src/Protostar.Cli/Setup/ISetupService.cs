using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Hooks;
using Protostar.Cli.Machines;
using Protostar.Cli.Mcp;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Protostar.Cli.Sync;

namespace Protostar.Cli.Setup;

/// <summary>Gets a machine ready in one run: sign in, install hooks, push and pull skills, agents and memory, register the MCP server, and back up sessions.</summary>
/// <remarks>
/// Backs <c>protostar setup</c>. Each step calls the same service its own command does (<see cref="ISignInService"/>,
/// <see cref="IHookInstallService"/>, <see cref="ISkillPushService"/> and <see cref="ISkillPullService"/>,
/// <see cref="IAgentPushService"/> and <see cref="IAgentPullService"/>,
/// <see cref="IMemorySyncService"/>, <see cref="ISessionSyncService"/>, <see cref="IMcpRegistrar"/>), so setup has
/// no second implementation of any of them. Every step is idempotent, so running setup again changes nothing and says so.
/// </remarks>
internal interface ISetupService
{
    /// <summary>Runs every step in order, reporting each through <paramref name="interaction"/> as it finishes.</summary>
    /// <remarks>
    /// The order is fixed: sign-in, hooks, checkouts found, skills, agents, memory, configuration, MCP, sessions. Skills, agents and memory keep to
    /// the cluster the last <c>sync NAME</c> named, if any, and the cluster gets a line of its own. Agents follow skills with the same
    /// push-then-pull rules, for personal agents and the agents of the project <see cref="SetupRequest.ProjectStart"/> is in. Hooks go in before skills are pulled so a
    /// skill used the moment it lands is already captured; the pull records each skill in the ledger, so that capture
    /// recognises it as unchanged and does not push it straight back. Within the skills step this machine's skills are
    /// pushed before the registry's are pulled, so a skill changed here is backed up rather than kept back by the pull
    /// as a local change. Memory is pushed, then pulled, after hooks for the same reason as skills: the pull records each file it
    /// writes in the memory ledger, so the hooks' background push does not send it back. A step that needs the registry is skipped when
    /// sign-in did not succeed. Every step runs even when an earlier one failed, so one run reports everything.
    /// <para>
    /// Checkouts of the registry's projects already on this machine are looked for under <see cref="SetupRequest.ProjectStart"/>
    /// and each of <see cref="SetupRequest.Projects"/>, two levels down (<see cref="CheckoutFinder"/>), and each one found gets its
    /// project's skills, agents and memory pulled into it by the same rules, so a local edit is never overwritten.
    /// </para>
    /// <para>
    /// The configuration step names the named configurations and the other machines' setups, then backs up this machine's
    /// Claude Code setup, as <c>configs push</c> does. On a terminal without <c>--yes</c>, when one other machine's setup is the
    /// obvious match (<see cref="SetupOffer.Candidate"/>), the plan lists what that would change here as a line that is off, and
    /// the plan's one question can turn it on (cli#307, cli#346). It never applies one otherwise: which machine to copy is the user's choice, and <c>configs pull</c> shows what it would change first.
    /// </para>
    /// </remarks>
    Task<SetupResult> RunAsync(SetupRequest request, SetupInteraction interaction, CancellationToken cancellationToken);
}

/// <summary>What <c>protostar setup</c> was asked to do.</summary>
/// <param name="Registry">The <c>--registry</c> option; <c>null</c> falls back to the environment, the saved default, then the built-in one.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="SignIn">How to run the browser sign-in when one is needed.</param>
/// <param name="Yes">Back up pending sessions without asking.</param>
/// <param name="CanAsk">Whether there is a terminal to ask on; without one and without <paramref name="Yes"/>, the backup is skipped.</param>
/// <param name="ProjectStart">The folder whose project skills and agents are pushed and pulled, as the <c>skills</c> and <c>agents</c> push and pull commands do; <c>null</c> syncs global skills and personal agents only.</param>
internal sealed record SetupRequest(
    string? Registry, string? HarnessHome, SignInOptions SignIn, bool Yes, bool CanAsk, string? ProjectStart)
{
    /// <summary>An access token to sign in with instead of the browser, from <c>--token</c> or <c>--token-stdin</c>; <c>null</c> for none.</summary>
    /// <remarks>It replaces any session stored for the registry, as <c>auth login --token</c> does.</remarks>
    public string? Token { get; init; }

    /// <summary>More folders to look for checkouts in, from <c>--projects</c>, besides <see cref="ProjectStart"/>.</summary>
    public IReadOnlyList<string> Projects { get; init; } = [];

    /// <summary>The name to give this machine once signed in, from <c>--machine-name</c>; <c>null</c> keeps the one it has.</summary>
    /// <remarks>The steps after sign-in register the machine under it.</remarks>
    public string? MachineName { get; init; }

    /// <summary>The machine whose settings to apply here, from <c>--settings-from</c>; <c>null</c> applies none of another machine's.</summary>
    /// <remarks>Shown in the plan as <c>configs pull --machine NAME</c> previews it, and written with a yes to the plan or <c>--yes</c> (cli#336).</remarks>
    public string? SettingsFrom { get; init; }
}

/// <summary>The presentation side of a setup run, injected so the service never touches the console.</summary>
/// <param name="StepFinished">Called once per step, in order, as soon as it finishes.</param>
/// <param name="ConfirmBackup">Asks whether to back up the pending sessions now; only called when <see cref="SetupRequest.CanAsk"/> and not <see cref="SetupRequest.Yes"/>.</param>
/// <param name="RunBackup">Runs the backup it is handed in the foreground, with progress, and returns its result.</param>
internal sealed record SetupInteraction(
    Action<SetupStepResult> StepFinished,
    Func<SessionBacklog, bool> ConfirmBackup,
    Func<SessionBacklog, Func<IProgress<SessionSyncProgress>?, Task<SessionSyncResult>>, Task<SessionSyncResult>> RunBackup)
{
    /// <summary>Shows what setup is about to write, and asks to go ahead when the second argument is true; returns the answer.</summary>
    /// <remarks>
    /// Asked only on a terminal without <c>--yes</c> or <c>--json</c>, and only when the plan writes something. A no stops setup
    /// before it writes anything. <see cref="PlanAnswer.Also"/> goes ahead and applies <see cref="SetupPlan.Offer"/> too; a
    /// plan that was not asked about goes ahead with <see cref="PlanAnswer.Yes"/>.
    /// </remarks>
    public Func<SetupPlan, bool, PlanAnswer> ShowPlan { get; init; } = (_, _) => PlanAnswer.Yes;

    /// <summary>Called as each step begins, so a slow one can be named while it runs.</summary>
    public Action<SetupStep> StepStarted { get; init; } = _ => { };

    /// <summary>Shows the plan for the cluster's configuration and answers it; without one, nothing is written, as without a terminal.</summary>
    public Func<PullPlan, PullAnswer> ConfirmConfiguration { get; init; } = _ => PullAnswer.NoTerminal;
}

/// <summary>What setup did with another machine's setup it offered to apply here (cli#307).</summary>
/// <param name="Machine">The machine whose setup it is, by name.</param>
/// <remarks>The same plan and apply as <c>configs pull --machine NAME</c>, never with <c>--force</c>. Offered only on a terminal, without <c>--yes</c>, in the plan (<see cref="SetupPlan.Offer"/>).</remarks>
internal sealed record SetupOffer(string Machine)
{
    /// <summary>How much newer than every other snapshot the newest must be to count as the obvious one to offer.</summary>
    internal static readonly TimeSpan ClearlyNewest = TimeSpan.FromDays(30);

    /// <summary>The plan, or why there is none.</summary>
    public ConfigRun<PullPlan>? Planned { get; init; }

    /// <summary>Whether the person asked for it with <c>--settings-from</c>, rather than setup offering it.</summary>
    public bool Asked { get; init; }

    /// <summary>The answer to the offer; <c>null</c> when nothing would change here, so nothing was asked.</summary>
    public PullAnswer? Answer { get; init; }

    /// <summary>What was written; <c>null</c> when nothing was.</summary>
    public ConfigPulled? Pulled { get; init; }

    /// <summary>Whether something was written here.</summary>
    public bool Applied => Pulled?.Outcomes.Any(o => o.Done) == true;

    /// <summary>Whether a write failed.</summary>
    public bool Failed => Pulled?.Failed.Count > 0;

    /// <summary>Whether an entry was skipped only because this machine lacks an optional tool (<see cref="ConfigPulled.Skipped"/>).</summary>
    public bool Skipped => Pulled?.Skipped.Count > 0;

    /// <summary>The setup to offer: the one other machine's, or the newest when every other is <see cref="ClearlyNewest"/> older; <c>null</c> when only the person can choose.</summary>
    public static RemoteSnapshot? Candidate(IReadOnlyList<RemoteSnapshot> others)
    {
        var newest = others.OrderByDescending(s => s.PushedAt).FirstOrDefault();
        return newest is not null && others.All(s => s == newest || newest.PushedAt - s.PushedAt >= ClearlyNewest) ? newest : null;
    }
}

/// <summary>The steps of a setup run, in the order they run.</summary>
internal enum SetupStep
{
    SignIn,

    /// <summary>Working out what setup is about to write, before it writes anything. Never reported as a step: the plan is shown instead.</summary>
    Plan,
    Hooks,
    /// <summary>What there is to say about the cluster this machine keeps to: after memory, or before skills when it cannot be used. Not reported without one.</summary>
    Cluster,

    /// <summary>Checkouts of the registry's projects found on this machine, which then get their project's skills, agents and memory. Not reported when none was found and no folder was named.</summary>
    Checkouts,

    Skills,

    /// <summary>Pushing this machine's agents (personal, and the folder's project's), then pulling the registry's, after skills and by the same rules.</summary>
    Agents,

    /// <summary>Pushing this machine's memory, then bringing the registry's to this machine's checkouts.</summary>
    Memory,

    /// <summary>Applying the configuration this machine's cluster carries, after a preview (cli#215). Not reported without one.</summary>
    /// <remarks>Before <see cref="Configuration"/>, so setup's backup records what was applied.</remarks>
    ClusterConfiguration,

    /// <summary>Backing up this machine's Claude Code setup, and naming the configurations and other machines' setups that could be applied here.</summary>
    Configuration,

    /// <summary>Registering <c>protostar mcp</c> with Claude Code, once; it needs no registry.</summary>
    Mcp,
    Sessions,
}

/// <summary>How a step ended.</summary>
internal enum SetupOutcome
{
    /// <summary>The step changed something on this machine or in the registry.</summary>
    Done,

    /// <summary>Nothing needed changing.</summary>
    AlreadyDone,

    /// <summary>The step ran, but something it found is left for the user to choose; see <see cref="SetupStepResult.Decisions"/>.</summary>
    /// <remarks>
    /// Not a failure: running setup again cannot settle it, only the user's choice can, so it does not change the exit code.
    /// It takes precedence over <see cref="Done"/> and <see cref="AlreadyDone"/>, so the step never reads as finished while
    /// a choice is open.
    /// </remarks>
    NeedsDecision,

    /// <summary>Not run; see <see cref="SetupStepResult.Skip"/>.</summary>
    Skipped,

    /// <summary>The step failed; the payload says why.</summary>
    Failed,
}

/// <summary>Why a step was skipped.</summary>
internal enum SetupSkip
{
    None,

    /// <summary>The step needs the registry and sign-in did not succeed.</summary>
    NotSignedIn,

    /// <summary>The step needs the registry, and sign-in failed because the registry could not be reached.</summary>
    RegistryUnreachable,

    /// <summary>No supported harness was found on this machine.</summary>
    NoHarness,

    /// <summary>The user answered no to backing up sessions now.</summary>
    Declined,

    /// <summary>There was no terminal to ask on and <c>--yes</c> was not given.</summary>
    NoTerminal,

    /// <summary>The <c>claude</c> command was not found: the MCP server's registration, or the entries of another machine's settings that go through it, are printed as commands instead. Optional, so amber, never a failure.</summary>
    NoClaudeCommand,

    /// <summary>The access token in use is read-only, so nothing can be backed up.</summary>
    ReadOnlyToken,

    /// <summary>The cluster this machine keeps to cannot be used; the <see cref="SetupStep.Cluster"/> step says why.</summary>
    NoCluster,

    /// <summary>No checkout of the registry's projects was found in the folders looked in; not a problem, as most folders hold none.</summary>
    NoCheckouts,
}

/// <summary>Sessions on this machine the registry does not have yet.</summary>
/// <param name="Sessions">Sessions with something pending, counting a subagent under its parent session.</param>
/// <param name="Transcripts">Transcript files with something pending, subagents included.</param>
/// <param name="Bytes">Bytes still to upload across them.</param>
internal sealed record SessionBacklog(int Sessions, int Transcripts, long Bytes);

/// <summary>A conflict copy still to be merged into the memory file it is beside.</summary>
/// <param name="Directory">The checkout the memory belongs to.</param>
/// <param name="MemoryFolder">The harness memory folder holding both files.</param>
/// <param name="Copy">The copy's path within <paramref name="MemoryFolder"/>.</param>
/// <param name="FromThisPull">Whether this run's pull wrote it, so the pull's own lines already describe it.</param>
internal sealed record MemoryConflict(string Directory, string MemoryFolder, string Copy, bool FromThisPull);

/// <summary>One step's outcome, with the result of the service it called.</summary>
/// <remarks>Only the payloads that belong to <see cref="Step"/> are set; the presenter reads them to describe the step.</remarks>
internal sealed record SetupStepResult(SetupStep Step, SetupOutcome Outcome, SetupSkip Skip = SetupSkip.None)
{
    /// <summary>The stored session's check, for <see cref="SetupStep.SignIn"/>.</summary>
    public SessionCheck? SessionCheck { get; init; }

    /// <summary>The browser or access-token sign-in, for <see cref="SetupStep.SignIn"/> when one ran.</summary>
    public SignInResult? SignIn { get; init; }

    /// <summary>For <see cref="SetupStep.SignIn"/> when signed in: how many machines and connected apps the account has; <c>null</c> when not known.</summary>
    public AccountMachineCount? AccountMachines { get; init; }

    /// <summary>For <see cref="SetupStep.SignIn"/> after a browser sign-in in this run: the account administers the registry.</summary>
    public bool Administrator { get; init; }

    /// <summary>For <see cref="SetupStep.SignIn"/>: an access token was given, but the one in <c>PROTOSTAR_TOKEN</c> would still be used, so nothing was stored.</summary>
    public bool TokenOverridden { get; init; }

    /// <summary>The hook install, for <see cref="SetupStep.Hooks"/>.</summary>
    public HookRunResult? Hooks { get; init; }

    /// <summary>What there is to say about the cluster, for <see cref="SetupStep.Cluster"/> when it was used.</summary>
    public ClusterReport? Cluster { get; init; }

    /// <summary>Why it could not be used, for <see cref="SetupStep.Cluster"/>.</summary>
    public ClusterProblem? ClusterProblem { get; init; }

    /// <summary>The push of this machine's skills, for <see cref="SetupStep.Skills"/> when signed in with more than a read-only access token; it runs before <see cref="Skills"/>.</summary>
    public SkillPushRunResult? SkillPush { get; init; }

    /// <summary>The skill pull, for <see cref="SetupStep.Skills"/>.</summary>
    public SkillPullRunResult? Skills { get; init; }

    /// <summary>The push of this machine's agents (personal, and the folder's project's), for <see cref="SetupStep.Agents"/> when signed in with more than a read-only access token; it runs before <see cref="AgentPull"/>.</summary>
    public AgentPushRunResult? AgentPush { get; init; }

    /// <summary>The agent pull, for <see cref="SetupStep.Agents"/>.</summary>
    public AgentPullRunResult? AgentPull { get; init; }

    /// <summary>The push of this machine's memory, for <see cref="SetupStep.Memory"/> when signed in with more than a read-only access token; it runs before <see cref="MemoryPull"/>.</summary>
    public MemoryPushResult? MemoryPush { get; init; }

    /// <summary>The memories pull, for <see cref="SetupStep.Memory"/> when signed in.</summary>
    public MemoryPullResult? MemoryPull { get; init; }

    /// <summary>Where checkouts were looked for and which were found, for <see cref="SetupStep.Checkouts"/>, and for <see cref="SetupStep.Skills"/> and <see cref="SetupStep.Agents"/> to say where a decision in one is settled.</summary>
    public CheckoutSearch? Checkouts { get; init; }

    /// <summary>The backup of this machine's setup, for <see cref="SetupStep.Configuration"/>; <c>null</c> with a read-only access token, which backs nothing up.</summary>
    public ConfigRun<ConfigPush>? ConfigPush { get; init; }

    /// <summary>The other machines' setups and the named configurations, for <see cref="SetupStep.Configuration"/>.</summary>
    public ConfigRun<ConfigListing>? OtherSetups { get; init; }

    /// <summary>The other machine's setup setup offered to apply here, for <see cref="SetupStep.Configuration"/>; <c>null</c> when none was offered.</summary>
    public SetupOffer? Offer { get; init; }

    /// <summary>The configuration this machine's cluster carries, which setup applies, for <see cref="SetupStep.Configuration"/>; <c>null</c> without one.</summary>
    /// <remarks>It is not among those left for the person to choose.</remarks>
    public string? CarriedConfiguration { get; init; }

    /// <summary>What was done with the configuration the cluster carries, for <see cref="SetupStep.ClusterConfiguration"/>.</summary>
    public ClusterConfigurationResult? ClusterConfiguration { get; init; }

    /// <summary>The MCP server registration, for <see cref="SetupStep.Mcp"/>.</summary>
    public McpRegistrationResult? McpRegistration { get; init; }

    /// <summary>The offline backup status, for <see cref="SetupStep.Sessions"/>.</summary>
    public SessionStatusResult? SessionStatus { get; init; }

    /// <summary>What was pending before any backup, for <see cref="SetupStep.Sessions"/>.</summary>
    public SessionBacklog? Backlog { get; init; }

    /// <summary>Whether this run left no working capture hooks, for <see cref="SetupStep.Sessions"/>, which otherwise says they carry on from here.</summary>
    public bool NoHooks { get; init; }

    /// <summary>The backup, for <see cref="SetupStep.Sessions"/> when one ran.</summary>
    public SessionSyncResult? Backup { get; init; }

    /// <summary>For <see cref="SetupStep.Skills"/> and <see cref="SetupStep.Agents"/>: what another machine added since this machine last synced (cli#307).</summary>
    /// <remarks>Installed by the pull unless <see cref="NewItem.Declined"/>; empty on a machine's first sync, when everything is new.</remarks>
    public IReadOnlyList<NewItem> New { get; init; } = [];

    /// <summary>The items of <see cref="New"/> left in the registry, because the person answered no, on this run or an earlier one.</summary>
    public IEnumerable<NewItem> HeldNew => New.Where(i => i.Declined);

    /// <summary>The skills the pull kept or left alone that only the user can settle, in pull order; empty for other steps.</summary>
    /// <remarks>
    /// Changed here and in the registry, deleted or renamed in the registry but kept here, kept for local changes the push
    /// did not back up, and a conflict with a folder or a same-name twin. None of them changes on a second run. A removed
    /// skill's copy the user dismissed (<c>protostar skills dismiss</c>) is settled, so it is not one. Nor is a copy with
    /// local changes when no push ran (a read-only access token): pushing it is not open to this machine, so the pull
    /// keeping it is the whole answer, and a pull-only machine is never left with a decision it cannot take (cli#257).
    /// </remarks>
    public IReadOnlyList<SkillPullEntry> SkillDecisions =>
        Skills?.Entries.Where(e => !e.Dismissed && (e.Status is SkillPullStatus.ChangedBoth or SkillPullStatus.RemovedInRegistry
            or SkillPullStatus.Conflict || (e.Status == SkillPullStatus.LocalChanges && SkillPush is not null))).ToList() ?? [];

    /// <summary>The agents the pull kept or left alone that only the user can settle, as <see cref="SkillDecisions"/> for skills.</summary>
    public IReadOnlyList<AgentPullEntry> AgentDecisions =>
        AgentPull?.Entries.Where(e => !e.Dismissed && (e.Status is AgentPullStatus.ChangedBoth or AgentPullStatus.RemovedInRegistry
            or AgentPullStatus.Conflict || (e.Status == AgentPullStatus.LocalChanges && AgentPush is not null))).ToList() ?? [];

    /// <summary>The skills with local changes a pull kept when no push ran (a read-only access token): kept, and not a decision.</summary>
    public IReadOnlyList<SkillPullEntry> KeptSkills =>
        SkillPush is null ? Skills?.Entries.Where(e => e.Status == SkillPullStatus.LocalChanges).ToList() ?? [] : [];

    /// <summary>The agents with local changes a pull kept when no push ran, as <see cref="KeptSkills"/> for skills.</summary>
    public IReadOnlyList<AgentPullEntry> KeptAgents =>
        AgentPush is null ? AgentPull?.Entries.Where(e => e.Status == AgentPullStatus.LocalChanges).ToList() ?? [] : [];

    /// <summary>Every open memory conflict: this machine's file kept, another machine's version beside it to merge by hand.</summary>
    /// <remarks>Those this pull made, then those an earlier one left and the push found still there, so a conflict stays open until its copy is gone.</remarks>
    public IReadOnlyList<MemoryConflict> MemoryDecisions =>
    [
        .. (MemoryPull?.Folders ?? [])
            .SelectMany(f => f.Notes.Where(n => n.Kind == MemoryPullNoteKind.Conflicted).Select(n => new MemoryConflict(f.Directory, f.MemoryFolder, n.Detail!, FromThisPull: true)))
            .Concat((MemoryPush?.Folders ?? []).SelectMany(f => f.Conflicts.Select(c => new MemoryConflict(f.Directory, f.MemoryFolder, c, FromThisPull: false))))
            .DistinctBy(c => (c.Directory, c.Copy)),
    ];

    /// <summary>How many items in this step only the user can settle.</summary>
    public int Decisions => SkillDecisions.Count + AgentDecisions.Count + MemoryDecisions.Count + (ClusterConfiguration?.Decisions ?? 0);
}

/// <summary>Every step's outcome, in order.</summary>
/// <param name="Registry">The registry setup ran against; <c>null</c> when <see cref="InvalidRegistry"/> stopped it first.</param>
/// <param name="InvalidRegistry">Why the registry URL was rejected before any step ran; <c>null</c> otherwise.</param>
internal sealed record SetupResult(Uri? Registry, string? InvalidRegistry, IReadOnlyList<SetupStepResult> Steps)
{
    /// <summary>What setup was about to write when it showed its plan; <c>null</c> when it stopped before one.</summary>
    public SetupPlan? Plan { get; init; }

    /// <summary>Whether the person answered no to the plan, so nothing after the sign-in ran.</summary>
    public bool Declined { get; init; }

    /// <summary>Whether there was no one to ask and no <c>--yes</c>, so nothing after the sign-in ran though the plan had something to write.</summary>
    public bool NeedsYes { get; init; }

    /// <summary>True when the run went ahead, no step failed and there was a harness to set up. Any other skipped step is not a failure.</summary>
    public bool Succeeded => InvalidRegistry is null && !NeedsYes && !NoHarness && Steps.All(s => s.Outcome != SetupOutcome.Failed);

    /// <summary>True when there was no harness to set up, so at most the sign-in was done.</summary>
    /// <remarks>Read from the hooks step, the one step that looks for a harness whether or not sign-in worked.</remarks>
    public bool NoHarness => Steps.Any(s => s is { Step: SetupStep.Hooks, Skip: SetupSkip.NoHarness });

    /// <summary>True when the run changed nothing and left nothing open: every step was already done or skipped.</summary>
    public bool NothingChanged => Succeeded && Steps.All(s => s.Outcome is SetupOutcome.AlreadyDone or SetupOutcome.Skipped);

    /// <summary>How many skills need the user's decision, across every step.</summary>
    public int SkillDecisions => Steps.Sum(s => s.SkillDecisions.Count);

    /// <summary>How many agents need the user's decision.</summary>
    public int AgentDecisions => Steps.Sum(s => s.AgentDecisions.Count);

    /// <summary>How many memory files were left as conflicts to merge by hand.</summary>
    public int MemoryDecisions => Steps.Sum(s => s.MemoryDecisions.Count);

    /// <summary>How many choices the cluster's configuration left open.</summary>
    public int ConfigurationDecisions => Steps.Sum(s => s.ClusterConfiguration?.Decisions ?? 0);
}
