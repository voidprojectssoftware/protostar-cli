using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;
using Protostar.Cli.Mcp;
using Protostar.Cli.Sessions;
using Protostar.Cli.Sync;

namespace Protostar.Cli.Setup;

/// <summary>Production <see cref="ISetupService"/>: composes the sign-in, hook, sync step, MCP registration and session services.</summary>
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

    public SetupService(ISignInService signIn, IHookInstallService hooks, ISyncSteps sync, ISessionSyncService sessions,
        IDefaultRegistryStore defaultRegistry, IMcpRegistrar mcp, IClusterChoice clusters)
    {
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

        var signIn = await SignInAsync(registry, request.SignIn, cancellationToken);
        Finish(signIn);
        // None when signed in; otherwise why the steps that need the registry are skipped.
        var whyNotSignedIn = signIn.Outcome is SetupOutcome.Done or SetupOutcome.AlreadyDone ? SetupSkip.None
            : signIn.SessionCheck?.Verification == SessionVerification.Unreachable || signIn.SignIn?.Failure == SignInFailure.RegistryUnreachable
                ? SetupSkip.RegistryUnreachable
                : SetupSkip.NotSignedIn;

        interaction.StepStarted(SetupStep.Hooks);
        var hooks = InstallHooks(request.HarnessHome);
        Finish(hooks);

        var pullOnly = signIn.SessionCheck?.Token is { ReadOnly: true };
        var scope = new SyncScope(request.Registry, request.HarnessHome, request.ProjectStart, pullOnly);

        var cluster = new ClusterOpening();
        var whyNoSync = whyNotSignedIn;
        if (whyNotSignedIn == SetupSkip.None)
        {
            interaction.StepStarted(SetupStep.Cluster);
            cluster = await _clusters.OpenAsync(new ClusterRequest(registry, request.Registry, request.HarnessHome, request.ProjectStart, new ClusterPick()), cancellationToken);
            scope = scope with { Cluster = cluster.Filter };
            if (cluster.Problem is not null)
            {
                whyNoSync = SetupSkip.NoCluster;
                Finish(new SetupStepResult(SetupStep.Cluster, SetupOutcome.Failed) { ClusterProblem = cluster.Problem });
            }
        }

        interaction.StepStarted(SetupStep.Skills);
        Finish(whyNoSync == SetupSkip.None
            ? await _sync.SkillsAsync(scope, cancellationToken)
            : new SetupStepResult(SetupStep.Skills, SetupOutcome.Skipped, whyNoSync));

        interaction.StepStarted(SetupStep.Agents);
        Finish(whyNoSync == SetupSkip.None
            ? await _sync.AgentsAsync(scope, cancellationToken)
            : new SetupStepResult(SetupStep.Agents, SetupOutcome.Skipped, whyNoSync));

        interaction.StepStarted(SetupStep.Memory);
        Finish(whyNoSync == SetupSkip.None
            ? await _sync.MemoryAsync(scope, cancellationToken)
            : new SetupStepResult(SetupStep.Memory, SetupOutcome.Skipped, whyNoSync));

        if (_clusters.Finish(cluster, steps) is { } report)
            Finish(new SetupStepResult(SetupStep.Cluster, SetupOutcome.AlreadyDone) { Cluster = report });

        Finish(new SetupStepResult(SetupStep.Configuration, SetupOutcome.Skipped, SetupSkip.NotAvailableYet));

        interaction.StepStarted(SetupStep.Mcp);
        Finish(RegisterMcp(request.HarnessHome));

        interaction.StepStarted(SetupStep.Sessions);
        Finish(await BackUpSessionsAsync(request, pullOnly ? SetupSkip.ReadOnlyToken : whyNotSignedIn, interaction, cancellationToken) with
        {
            NoHooks = hooks.Outcome is SetupOutcome.Skipped or SetupOutcome.Failed,
        });

        return new SetupResult(registry, null, steps);
    }

    private async Task<SetupStepResult> SignInAsync(Uri registry, SignInOptions options, CancellationToken cancellationToken)
    {
        var check = await _signIn.CheckAsync(registry, cancellationToken);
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

        var sync = new SessionSyncRequest(request.Registry, null, request.HarnessHome, null, null, null);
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
