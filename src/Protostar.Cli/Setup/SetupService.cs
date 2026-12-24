using Protostar.Cli.Administration;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;
using Protostar.Cli.Machines;
using Protostar.Cli.Mcp;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Sync;

namespace Protostar.Cli.Setup;

/// <summary>Production <see cref="ISetupService"/>: composes the sign-in, hook, checkout, sync step, configuration, MCP registration and session services.</summary>
/// <remarks>
/// Each step only classifies the result of the services it calls: <see cref="SetupOutcome.Done"/> when that result
/// shows a change, <see cref="SetupOutcome.AlreadyDone"/> when it shows none. Hooks are installed into every detected
/// harness without prompting, as <c>install-hooks --yes</c> does. Skills, agents and memory are pushed and then pulled by
/// <see cref="ISyncSteps"/>, the same steps <c>protostar sync</c> runs, with the modules' own rules (never <c>--force</c>),
/// so a refused push or a conflict is reported and left for the user to resolve, never overwritten.
/// </remarks>
internal sealed class SetupService : ISetupService
{
    private readonly ISignInService _signIn;
    private readonly IHookInstallService _hooks;
    private readonly ISyncSteps _sync;
    private readonly ISessionSyncService _sessions;
    private readonly IDefaultRegistryStore _defaultRegistry;
    private readonly IMcpRegistrar _mcp;
    private readonly IClusterChoice _clusters;
    private readonly ICheckoutFinder _checkouts;
    private readonly IConfigurationService _configuration;
    private readonly INewItemFinder _newItems;
    private readonly IMachineIdentity _machine;
    private readonly IAccountMachines _account;
    private readonly ISetupPlanner _planner;
    private readonly IRegistryCapabilities? _capabilities;
    private readonly IAdministrationService? _administration;

    public SetupService(ISignInService signIn, IHookInstallService hooks, ISyncSteps sync, ISessionSyncService sessions,
        IDefaultRegistryStore defaultRegistry, IMcpRegistrar mcp, IClusterChoice clusters, ICheckoutFinder checkouts, IConfigurationService configuration,
        IMachineIdentity machine, INewItemFinder? newItems = null, IAccountMachines? account = null, ISetupPlanner? planner = null,
        IRegistryCapabilities? capabilities = null, IAdministrationService? administration = null)
    {
        _administration = administration;
        _capabilities = capabilities;
        _planner = planner ?? NoSetupPlanner.Instance;
        _machine = machine;
        _account = account ?? NoAccountMachines.Instance;
        _newItems = newItems ?? NoNewItems.Instance;
        _checkouts = checkouts;
        _configuration = configuration;
        _signIn = signIn;
        _hooks = hooks;
        _sync = sync;
        _sessions = sessions;
        _defaultRegistry = defaultRegistry;
        _mcp = mcp;
        _clusters = clusters;
    }

    /// <inheritdoc />
    public async Task<SetupResult> RunAsync(SetupRequest request, SetupInteraction interaction, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException ex)
        {
            return new SetupResult(null, ex.Message, []);
        }

        var steps = new List<SetupStepResult>();
        void Finish(SetupStepResult step)
        {
            steps.Add(step);
            interaction.StepFinished(step);
        }

        var signIn = await SignInAsync(registry, request.SignIn, request.Token, cancellationToken);
        // None when signed in; otherwise why the steps that need the registry are skipped.
        var whyNotSignedIn = signIn.Outcome is SetupOutcome.Done or SetupOutcome.AlreadyDone ? SetupSkip.None
            : signIn.SessionCheck?.Verification == SessionVerification.Unreachable || signIn.SignIn?.Failure == SignInFailure.RegistryUnreachable
                ? SetupSkip.RegistryUnreachable
                : SetupSkip.NotSignedIn;
        // After the sign-in, since a token's machine is known only once the registry has described the token. Before the
        // account's machines are read, so the sign-in line names this machine as this run registers it.
        // Before anything is written here or there: a registry older than this protostar uses (cli#372), or on another API major
        // (cli#394), stops setup with the reason. A sign-in or session check that asked /v1/meta has already refused it.
        if (whyNotSignedIn == SetupSkip.None && _capabilities is not null)
            await _capabilities.RequireAsync(registry, cancellationToken);
        if (whyNotSignedIn == SetupSkip.None && request.MachineName is { } name && name != _machine.Get().Name)
            _machine.Rename(name);
        if (whyNotSignedIn == SetupSkip.None)
            signIn = signIn with { AccountMachines = await _account.CountAsync(registry, cancellationToken) };
        // Registry ADR 0020: the first account on a new registry administers it, said where the person first connects. Only after a browser
        // sign-in in this run, and nothing from a registry too old to say.
        if (signIn is { Outcome: SetupOutcome.Done, SignIn: { Token: null } } && _administration is not null)
            signIn = signIn with { Administrator = (await _administration.SignedInAccountAsync(registry, cancellationToken))?.IsAdministrator == true };
        Finish(signIn);

        var pullOnly = (signIn.SignIn?.Token ?? signIn.SessionCheck?.Token) is { ReadOnly: true };
        var scope = new SyncScope(request.Registry, request.HarnessHome, request.ProjectStart, pullOnly);

        // Everything up to the plan only reads: the cluster, the checkouts, the sync state and what is new. Their steps are
        // reported after the hooks, in the order they always had, so the plan is the first thing after the sign-in (cli#336).
        var cluster = new ClusterOpening();
        var whyNoSync = whyNotSignedIn;
        var looked = new List<SetupStepResult>();
        if (whyNotSignedIn == SetupSkip.None)
        {
            interaction.StepStarted(SetupStep.Cluster);
            cluster = await _clusters.OpenAsync(new ClusterRequest(registry, request.Registry, request.HarnessHome, request.ProjectStart, new ClusterPick()), cancellationToken);
            scope = scope with { Cluster = cluster.Filter };
            if (cluster.Problem is not null)
            {
                whyNoSync = SetupSkip.NoCluster;
                looked.Add(new SetupStepResult(SetupStep.Cluster, SetupOutcome.Failed) { ClusterProblem = cluster.Problem });
            }
        }

        CheckoutSearch? search = null;
        if (whyNoSync == SetupSkip.None)
        {
            interaction.StepStarted(SetupStep.Checkouts);
            string[] roots = [.. new[] { request.ProjectStart }.OfType<string>(), .. request.Projects];
            search = await _checkouts.FindAsync(registry, roots, request.ProjectStart, cancellationToken);
            scope = scope with { Checkouts = search.Found, StartCheckout = search.Start };
            // Said when there is something to say: checkouts found, folders the user named, or a registry that did not answer.
            if (search.Found.Count > 0 || request.Projects.Count > 0 || search.Error is not null)
                looked.Add(new SetupStepResult(SetupStep.Checkouts, search switch
                {
                    { Error: not null } => SetupOutcome.Failed,
                    { Found.Count: 0 } => SetupOutcome.Skipped,
                    _ => SetupOutcome.AlreadyDone,
                }, search is { Error: null, Found.Count: 0 } ? SetupSkip.NoCheckouts : SetupSkip.None) { Checkouts = search });
        }

        // One sync-state request for both steps and every checkout, as in sync. What another machine added since this machine
        // last synced is part of the plan, so the plan's one question covers it (cli#307, cli#336).
        if (whyNoSync == SetupSkip.None)
        {
            await _sync.PrimeAsync(scope, cancellationToken);
            scope = await SyncService.NewItemsAsync(_newItems, scope, null, cancellationToken);
        }

        interaction.StepStarted(SetupStep.Plan);
        // The other machines' setups before the plan, which may offer one of them (cli#346); the configuration step names them.
        var others = whyNotSignedIn == SetupSkip.None ? await _configuration.OtherSetupsAsync(request.Registry, cancellationToken) : null;
        var plan = await PlanAsync(request, scope, search, others, whyNoSync, whyNotSignedIn, cancellationToken);
        var answer = interaction.ShowPlan(plan, request.CanAsk && !request.Yes && !plan.IsEmpty);
        if (answer == PlanAnswer.No)
            return new SetupResult(registry, null, steps) { Plan = plan, Declined = true };
        // With no one to ask and no --yes, a plan that writes something is not carried out: setup signed in, showed it, and
        // stops, as `configs pull` and the deletes do. A person who wanted only to sign in found hooks, skills and memory in
        // their checkouts (council wave 6). A plan that writes nothing goes ahead, as it does on a terminal, unasked.
        if (!request.Yes && !request.CanAsk && !plan.IsEmpty)
            return new SetupResult(registry, null, steps) { Plan = plan, NeedsYes = true };

        interaction.StepStarted(SetupStep.Hooks);
        var hooks = InstallHooks(request.HarnessHome);
        Finish(hooks);
        looked.ForEach(Finish);

        interaction.StepStarted(SetupStep.Skills);
        // The found checkouts go with the steps, so a decision in one can say where to settle it.
        Finish(whyNoSync == SetupSkip.None
            ? await _sync.SkillsAsync(scope, cancellationToken) with { Checkouts = search }
            : new SetupStepResult(SetupStep.Skills, SetupOutcome.Skipped, whyNoSync));

        interaction.StepStarted(SetupStep.Agents);
        Finish(whyNoSync == SetupSkip.None
            ? await _sync.AgentsAsync(scope, cancellationToken) with { Checkouts = search }
            : new SetupStepResult(SetupStep.Agents, SetupOutcome.Skipped, whyNoSync));

        interaction.StepStarted(SetupStep.Memory);
        Finish(whyNoSync == SetupSkip.None
            ? await _sync.MemoryAsync(scope, cancellationToken)
            : new SetupStepResult(SetupStep.Memory, SetupOutcome.Skipped, whyNoSync));

        if (_clusters.Finish(cluster, steps) is { } report)
            Finish(new SetupStepResult(SetupStep.Cluster, SetupOutcome.AlreadyDone) { Cluster = report });

        // As sync does: only a cluster that carries a configuration applies one (registry ADR 0004). Before the backup, so the
        // backup records what was applied.
        string? carried = null;
        if (whyNoSync == SetupSkip.None && cluster is { Configuration: { } configuration, Report: { } kept })
        {
            carried = configuration.Name;
            interaction.StepStarted(SetupStep.ClusterConfiguration);
            Finish(await _sync.ConfigurationAsync(scope, kept.Name, configuration, interaction.ConfirmConfiguration, cancellationToken));
        }

        interaction.StepStarted(SetupStep.Configuration);
        Finish(await ConfigurationAsync(request, whyNotSignedIn, pullOnly, others, plan, answer == PlanAnswer.Also, cancellationToken) with { CarriedConfiguration = carried });

        interaction.StepStarted(SetupStep.Mcp);
        Finish(RegisterMcp(request.HarnessHome));

        interaction.StepStarted(SetupStep.Sessions);
        Finish(await BackUpSessionsAsync(request, pullOnly ? SetupSkip.ReadOnlyToken : whyNotSignedIn, interaction, cancellationToken) with
        {
            NoHooks = hooks.Outcome is SetupOutcome.Skipped or SetupOutcome.Failed,
        });

        return new SetupResult(registry, null, steps) { Plan = plan };
    }

    // What the run is about to write here: the hooks, what the pulls bring down, and the settings --settings-from names or,
    // without it, those of the one obvious other machine, off until the plan's question turns them on.
    private async Task<SetupPlan> PlanAsync(SetupRequest request, SyncScope scope, CheckoutSearch? search, ConfigRun<ConfigListing>? others,
        SetupSkip whyNoSync, SetupSkip whyNotSignedIn, CancellationToken cancellationToken)
    {
        var hooks = _hooks.Install(new HookInstallOptions { RootOverride = request.HarnessHome, DryRun = true });
        var plan = new SetupPlan
        {
            Hooks = [.. hooks.Results.Where(r => r.Change is { Change: not HookChange.Unchanged }).Select(r => r.Change!.SettingsPath).Distinct(StringComparer.Ordinal)],
            New = scope.New,
            Checkouts = search is null ? [] : [.. new[] { search.Start }.OfType<FoundCheckout>(), .. search.Found],
        };
        if (whyNoSync == SetupSkip.None)
            plan = plan with { Writes = await _planner.PlanAsync(scope, cancellationToken) };
        if (whyNotSignedIn == SetupSkip.None && request.SettingsFrom is { } machine)
        {
            plan = plan with
            {
                Settings = new SetupOffer(machine)
                {
                    Planned = await _configuration.PlanPullAsync(request.Registry, request.HarnessHome, ConfigSide.OfMachine(machine), cancellationToken),
                    Asked = true,
                },
            };
        }
        // Only with someone to ask: never under --yes, --json or no-input, so `setup --yes` in CI copies no laptop's settings (cli#340).
        else if (request.CanAsk && !request.Yes && others?.Value is { } listing && SetupOffer.Candidate(listing.Snapshots) is { } candidate)
        {
            plan = plan with
            {
                Offer = new SetupOffer(candidate.MachineName)
                {
                    Planned = await _configuration.PlanPullAsync(request.Registry, request.HarnessHome, ConfigSide.OfMachine(candidate.MachineId.ToString()), cancellationToken),
                },
            };
        }

        return plan;
    }

    private async Task<SetupStepResult> SignInAsync(Uri registry, SignInOptions options, string? token, CancellationToken cancellationToken)
    {
        var check = await _signIn.CheckAsync(registry, cancellationToken);
        if (token is not null)
        {
            // The environment's token would still be used after this one was stored, as `auth login` says.
            if (check.FromEnvironment)
                return new SetupStepResult(SetupStep.SignIn, SetupOutcome.Failed) { SessionCheck = check, TokenOverridden = true };
            var signedIn = await _signIn.SignInWithTokenAsync(registry, token, cancellationToken);
            return new SetupStepResult(SetupStep.SignIn, signedIn.Succeeded ? SetupOutcome.Done : SetupOutcome.Failed) { SessionCheck = check, SignIn = signedIn };
        }

        switch (check.Verification)
        {
            case SessionVerification.Verified:
                // A fresh sign-in saves the default itself; an existing session still makes this registry the one hooks use.
                return _defaultRegistry.Save(registry)
                    ? new SetupStepResult(SetupStep.SignIn, SetupOutcome.AlreadyDone) { SessionCheck = check }
                    : new SetupStepResult(SetupStep.SignIn, SetupOutcome.Failed)
                    {
                        SessionCheck = check,
                        SignIn = new SignInResult(SignInFailure.SaveFailed, null, registry, check.Login),
                    };
            case SessionVerification.Unreachable:
                // Signing in again would fail the same way; say the registry is down rather than open a browser.
                return new SetupStepResult(SetupStep.SignIn, SetupOutcome.Failed) { SessionCheck = check };
            case SessionVerification.Unreadable:
                // The machine may well be signed in, and a sign-in could not be saved over a file that was not read.
                return new SetupStepResult(SetupStep.SignIn, SetupOutcome.Failed) { SessionCheck = check };
            case SessionVerification.Rejected when check.FromEnvironment:
                // The access token would still be used after a browser sign-in, and a container has no browser.
                return new SetupStepResult(SetupStep.SignIn, SetupOutcome.Failed) { SessionCheck = check };
        }

        var result = await _signIn.SignInAsync(registry, options, cancellationToken);
        return new SetupStepResult(SetupStep.SignIn, result.Succeeded ? SetupOutcome.Done : SetupOutcome.Failed)
        {
            SessionCheck = check,
            SignIn = result,
        };
    }

    private SetupStepResult InstallHooks(string? harnessHome)
    {
        var result = _hooks.Install(new HookInstallOptions { RootOverride = harnessHome });
        var outcome = result switch
        {
            { Failure: not HookRunFailure.None } => SetupOutcome.Failed,
            { Results.Count: 0 } => SetupOutcome.Skipped,
            _ when result.Results.Any(r => r.Failed) => SetupOutcome.Failed,
            _ when result.Results.All(r => r.Change!.Change == HookChange.Unchanged) => SetupOutcome.AlreadyDone,
            _ => SetupOutcome.Done,
        };
        return new SetupStepResult(SetupStep.Hooks, outcome, outcome == SetupOutcome.Skipped ? SetupSkip.NoHarness : SetupSkip.None)
        {
            Hooks = result,
        };
    }


    // Names the other machines' setups, applies the settings the plan listed and its answer chose, then backs up this machine's
    // setup (not with a read-only access token, which backs nothing up), so the backup records what was applied. Choosing among
    // several machines is left to `configs pull`: it needs the user to pick the machine.
    private async Task<SetupStepResult> ConfigurationAsync(
        SetupRequest request, SetupSkip whyNot, bool pullOnly, ConfigRun<ConfigListing>? others, SetupPlan plan, bool bringOffered, CancellationToken cancellationToken)
    {
        // Not signed in, so the other setups were not asked for.
        if (others is null)
            return new SetupStepResult(SetupStep.Configuration, SetupOutcome.Skipped, whyNot);

        SetupStepResult? NotRun<T>(ConfigRun<T> run) => run switch
        {
            { Ok: true } => null,
            { Refusal.Type: ConfigurationService.NoHarness } => new SetupStepResult(SetupStep.Configuration, SetupOutcome.Skipped, SetupSkip.NoHarness),
            _ => new SetupStepResult(SetupStep.Configuration, SetupOutcome.Failed),
        };

        // --settings-from was shown in the plan and answered with it: a yes there, or --yes, writes it (setup that could ask no one
        // stopped after the plan). The one obvious machine's, offered off in the plan, is written only when the plan's answer
        // turned it on.
        var offer = plan.Settings is { } settingsFrom ? ApplySettings(settingsFrom)
            : plan.Offer is { } offered && plan.Offers ? bringOffered ? ApplySettings(offered) : offered with { Answer = PullAnswer.Declined }
            : plan.Offer;

        // The same backup as sync's, so nothing is sent when the setup is unchanged since its last backup.
        var push = pullOnly ? null : await _configuration.BackUpAsync(request.Registry, request.HarnessHome, cancellationToken);
        if (push is not null && SyncSteps.BackupStep(push) is { Outcome: SetupOutcome.Skipped or SetupOutcome.Failed } pushStopped)
            return pushStopped with { OtherSetups = others, Offer = offer };
        if (NotRun(others) is { } listStopped)
            return listStopped with { ConfigPush = push, OtherSetups = others };

        // With a read-only access token nothing was backed up, so unless the offer wrote something the step did not run, as
        // intended: never "already done" (cli#307).
        var (outcome, skip) = (push, offer) switch
        {
            (_, { Failed: true }) => (SetupOutcome.Failed, SetupSkip.None),
            (_, { Asked: true, Planned.Ok: false }) => (SetupOutcome.Failed, SetupSkip.None),
            (_, { Skipped: true }) => (SetupOutcome.Skipped, SetupSkip.NoClaudeCommand),
            ({ Value.Created: true }, _) or (_, { Applied: true }) => (SetupOutcome.Done, SetupSkip.None),
            (null, _) => (SetupOutcome.Skipped, SetupSkip.ReadOnlyToken),
            _ => (SetupOutcome.AlreadyDone, SetupSkip.None),
        };
        return new SetupStepResult(SetupStep.Configuration, outcome, skip)
        {
            ConfigPush = push,
            OtherSetups = others,
            Offer = offer,
        };
    }

    // The settings --settings-from names, written as `configs pull --machine NAME --yes` writes them: entries tied to that machine
    // included, since the plan marked each one, and never with --force.
    private SetupOffer ApplySettings(SetupOffer settings) =>
        settings.Planned?.Value is not { } plan || plan.Chosen(force: false, flagged: true).Count == 0
            ? settings
            : settings with { Answer = PullAnswer.Write, Pulled = _configuration.ApplyPull(plan, force: false, flagged: true) };

    // Needs no registry, so it runs signed in or not. A missing `claude` is a skip, not a failure: the step prints the
    // command, and running setup again on this machine would not change it.
    private SetupStepResult RegisterMcp(string? harnessHome)
    {
        var result = _mcp.Register(harnessHome);
        var (outcome, skip) = result.Outcome switch
        {
            McpRegistrationOutcome.Registered => (SetupOutcome.Done, SetupSkip.None),
            McpRegistrationOutcome.AlreadyRegistered => (SetupOutcome.AlreadyDone, SetupSkip.None),
            McpRegistrationOutcome.NoClaudeCommand => (SetupOutcome.Skipped, SetupSkip.NoClaudeCommand),
            _ => (SetupOutcome.Failed, SetupSkip.None),
        };
        return new SetupStepResult(SetupStep.Mcp, outcome, skip) { McpRegistration = result };
    }

    private async Task<SetupStepResult> BackUpSessionsAsync(
        SetupRequest request, SetupSkip whyNot, SetupInteraction interaction, CancellationToken cancellationToken)
    {
        var status = _sessions.Status(request.Registry, null, request.HarnessHome);
        if (status.Failure != SessionSyncFailure.None)
            return new SetupStepResult(SetupStep.Sessions, SetupOutcome.Failed) { SessionStatus = status };

        var backlog = Backlog(status.Transcripts);
        SetupStepResult Step(SetupOutcome outcome, SetupSkip skip = SetupSkip.None) =>
            new(SetupStep.Sessions, outcome, skip) { SessionStatus = status, Backlog = backlog };

        if (backlog.Transcripts == 0)
            return Step(SetupOutcome.AlreadyDone, whyNot == SetupSkip.ReadOnlyToken ? whyNot : SetupSkip.None);
        if (whyNot != SetupSkip.None)
            return Step(SetupOutcome.Skipped, whyNot);

        // A first backup can be many gigabytes, so it never starts without a yes: the flag, or an answer on a terminal.
        if (!request.Yes)
        {
            if (!request.CanAsk)
                return Step(SetupOutcome.Skipped, SetupSkip.NoTerminal);
            if (!interaction.ConfirmBackup(backlog))
                return Step(SetupOutcome.Skipped, SetupSkip.Declined);
        }

        var sync = new SessionSyncRequest(request.Registry, null, request.HarnessHome, null, null, null, MaxUploads: SessionSyncService.DefaultMaxUploads);
        var result = await interaction.RunBackup(backlog, progress => _sessions.SyncAsync(sync, progress, cancellationToken));
        return Step(result.Complete ? SetupOutcome.Done : SetupOutcome.Failed) with { Backup = result };
    }

    // A subagent's transcript belongs to its parent's session, so a session with pending subagents counts once.
    private static SessionBacklog Backlog(IReadOnlyList<TranscriptStatus> transcripts)
    {
        var pending = transcripts.Where(t => t.BytesPending > 0).ToList();
        var sessions = pending
            .Select(t => t.Transcript.Kind == TranscriptKind.Subagent ? t.Transcript.ParentKey ?? t.Transcript.Key : t.Transcript.Key)
            .Distinct(StringComparer.Ordinal)
            .Count();
        return new SessionBacklog(sessions, pending.Count, pending.Sum(t => t.BytesPending));
    }
}
