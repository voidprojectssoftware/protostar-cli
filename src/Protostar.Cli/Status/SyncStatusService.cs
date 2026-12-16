using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Protostar.Cli.Telemetry;

namespace Protostar.Cli.Status;

/// <summary>Answers "is this machine syncing?" for <c>protostar status</c>.</summary>
/// <remarks>
/// Offline first: everything comes from this machine (the credential store, the harness settings, the capture records,
/// the session ledger and its failure marks). The registry is asked only whether the stored sign-in is still good and,
/// on a machine that keeps to a cluster, whether that still exists, each bounded by <see cref="SyncStatusService.ProbeTimeout"/>, and not at all with
/// <see cref="SyncStatusRequest.Offline"/>. A sign-in probe that gets no answer is asked once more, for
/// <see cref="SyncStatusService.WakeTimeout"/>, since a registry whose database paused is slow to answer its first request.
/// </remarks>
internal interface ISyncStatusService
{
    /// <summary>Gathers the status for the registry <paramref name="request"/> resolves to.</summary>
    Task<SyncStatus> CheckAsync(SyncStatusRequest request, CancellationToken cancellationToken);
}

/// <summary>What to check.</summary>
/// <param name="Registry">The <c>--registry</c> option; <c>null</c> resolves it as every command does.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="Offline">Do not ask the registry anything: whether the sign-in is still good, or how this machine compares with it.</param>
/// <param name="Start">The folder status runs in, whose project's skills, agents and memory are compared too; <c>null</c> compares nothing.</param>
internal sealed record SyncStatusRequest(string? Registry, string? HarnessHome, bool Offline, string? Start = null);

/// <summary>Whether this machine is signed in to the registry.</summary>
internal enum SignInState
{
    /// <summary>No stored sign-in.</summary>
    SignedOut,

    /// <summary>Signed in, and the registry accepted it just now.</summary>
    SignedIn,

    /// <summary>A sign-in is stored; the registry was not asked (<c>--offline</c>).</summary>
    NotChecked,

    /// <summary>A sign-in is stored but the registry refused it (expired or revoked).</summary>
    Rejected,

    /// <summary>A sign-in is stored but the registry did not answer within the probe timeout.</summary>
    Unreachable,

    /// <summary>The credential store could not be read, so whether a sign-in is stored is not known.</summary>
    Unreadable,
}

/// <summary>Whether one harness has protostar's capture hooks.</summary>
/// <param name="Harness">The harness id.</param>
/// <param name="SettingsPath">The settings file the hooks live in.</param>
/// <param name="Installed">Whether protostar's hooks are in it.</param>
/// <param name="Error">Why the settings could not be read; <c>null</c> when they could.</param>
internal sealed record HookStatus(string Harness, string SettingsPath, bool Installed, string? Error);

/// <summary>How backups of one kind have gone, from the capture records: the hooks' and those of commands the user ran.</summary>
/// <param name="Kind">What is backed up.</param>
/// <param name="LastSuccessAt">The last backup, by a hook or a command, that left nothing failed; <c>null</c> for never (in the records kept).</param>
/// <param name="LastFailureAt">The last one that failed; <c>null</c> for none.</param>
/// <param name="FailuresSinceSuccess">Failures after <paramref name="LastSuccessAt"/>, or in all the records kept when there was none.</param>
/// <param name="LastReason">Why the last failure happened.</param>
/// <param name="LastError">The last failure's message.</param>
/// <param name="LastNoteAt">When the newest backup with a <see cref="CaptureRecord.Note"/> finished; <c>null</c> for none.</param>
/// <param name="LastNote">That note.</param>
/// <remarks>
/// Backups say what went up from here; <see cref="Here"/> says what came down (cli#326). Right after a setup that pulled
/// everything, a status that told only of backups said "no backup recorded yet", which three testers read as nothing synced.
/// </remarks>
internal sealed record BackupStatus(
    CaptureKind Kind, DateTimeOffset? LastSuccessAt, DateTimeOffset? LastFailureAt, int FailuresSinceSuccess,
    CaptureFailure? LastReason, string? LastError, DateTimeOffset? LastNoteAt = null, string? LastNote = null)
{
    /// <summary>What this machine holds in step with the registry, from the sync ledgers; <c>null</c> for sessions and setup, which only go up.</summary>
    public SyncedHere? Here { get; init; }

    /// <summary>For setup only: the newest apply here of another machine's settings or a named configuration, from the config ledger; <c>null</c> when there was none.</summary>
    /// <remarks>Setup's backups say only what went up from here, so a <c>configs pull</c> (or setup's offer) read as nothing having come down (cli#329).</remarks>
    public ConfigApplied? Applied { get; init; }

    /// <summary>Whether the newest backup of this kind failed, so the latest work is not in the registry.</summary>
    public bool Failing => FailuresSinceSuccess > 0;
}

/// <summary>The items of one kind this machine's sync ledger records for a registry: what is here as the registry has it.</summary>
/// <param name="Items">Skills, agents or memory files the ledger records as synced here, by a push or a pull.</param>
/// <param name="CameDown">Of those, the ones a pull wrote here and that have not changed since.</param>
/// <param name="LastPulledAt">When the newest of <paramref name="CameDown"/> came down; <c>null</c> when none did.</param>
internal sealed record SyncedHere(int Items, int CameDown, DateTimeOffset? LastPulledAt)
{
    /// <summary>Counts <paramref name="pulledAt"/>, one per item synced here, each with its pull time or <c>null</c>.</summary>
    public static SyncedHere Of(IEnumerable<DateTimeOffset?> pulledAt)
    {
        var all = pulledAt.ToList();
        var pulled = all.OfType<DateTimeOffset>().ToList();
        return new SyncedHere(all.Count, pulled.Count, pulled.Count == 0 ? null : pulled.Max());
    }
}

/// <summary>A reason <c>protostar status</c> exits non-zero; the values are stable, as <c>--json</c> prints them.</summary>
internal enum SyncProblem
{
    /// <summary>No stored sign-in.</summary>
    NotSignedIn,

    /// <summary>The registry refused the stored sign-in.</summary>
    SessionRejected,

    /// <summary>The registry did not answer the probe.</summary>
    RegistryUnreachable,

    /// <summary>No harness that takes capture hooks was found.</summary>
    NoHarness,

    /// <summary>A harness is missing protostar's hooks, or its settings could not be read.</summary>
    HooksMissing,

    /// <summary>The newest skill backup failed.</summary>
    SkillsFailing,

    /// <summary>The newest session backup failed.</summary>
    SessionsFailing,

    /// <summary>The newest memory backup failed.</summary>
    MemoryFailing,

    /// <summary>Sessions are marked failed and wait for a hook to retry them.</summary>
    SessionsAwaitingRetry,

    /// <summary>The newest agent backup failed.</summary>
    AgentsFailing,

    /// <summary>The newest backup of this machine's setup failed.</summary>
    ConfigurationFailing,

    /// <summary>The cluster this machine keeps to was deleted, or the record of it cannot be read, so skills, agents and memory do not sync.</summary>
    ClusterUnusable,

    /// <summary>The credential store could not be read, so this machine may be signed in but nothing can use the sign-in.</summary>
    SignInUnreadable,
}

/// <summary>The answer to "is this machine syncing?".</summary>
/// <param name="Registry">The registry checked.</param>
/// <param name="Source">Where <paramref name="Registry"/> was chosen.</param>
/// <param name="SignIn">Whether this machine is signed in to it.</param>
/// <param name="Login">The signed-in login, when known.</param>
/// <param name="Hooks">One entry per harness found that takes hooks; empty when none was found.</param>
/// <param name="Backups">One entry per <see cref="CaptureKind"/>, in its order.</param>
/// <param name="FailedSessions">Sessions whose background backup failed and that a later hook retries, oldest first.</param>
/// <param name="PendingBytes">Transcript bytes on this machine not in the registry yet.</param>
/// <param name="PendingTranscripts">Transcripts with pending bytes.</param>
internal sealed record SyncStatus(
    Uri Registry, RegistrySource Source, SignInState SignIn, string? Login, IReadOnlyList<HookStatus> Hooks,
    IReadOnlyList<BackupStatus> Backups, IReadOnlyList<FailedBackup> FailedSessions, long PendingBytes, int PendingTranscripts)
{
    /// <summary>Whether the access token in <c>PROTOSTAR_TOKEN</c> is used instead of a stored sign-in.</summary>
    public bool FromEnvironment { get; init; }

    /// <summary>Whether this machine is signed in with an access token, from <c>PROTOSTAR_TOKEN</c> or stored by <c>auth login --token</c>.</summary>
    public bool IsAccessToken { get; init; }

    /// <summary>What the access token is, when the registry was asked and accepted it.</summary>
    public AccessTokenInfo? Token { get; init; }

    /// <summary>Why the access token cannot be used, for people.</summary>
    public string? TokenProblem { get; init; }

    /// <summary>Why the credential store could not be read, for people; set only for <see cref="SignInState.Unreadable"/>.</summary>
    public string? SignInProblem { get; init; }

    /// <summary>The cluster this machine keeps to; <c>null</c> when it syncs everything.</summary>
    public ClusterStanding? Cluster { get; init; }

    /// <summary>How skills, agents, memory and settings here stand against the registry; <c>null</c> when it was not asked.</summary>
    /// <remarks>Asked only once the sign-in is known to work, and never with <c>--offline</c>. Never a problem: being behind is what a sync is for.</remarks>
    public IReadOnlyList<KindStanding>? Standing { get; init; }

    /// <summary>Whether telemetry is on and where it goes; <c>null</c> when not asked (tests that build a status by hand).</summary>
    /// <remarks>Never a problem: telemetry is optional, and nothing about it changes the exit code.</remarks>
    public TelemetryReport? Telemetry { get; init; }

    /// <summary>Whether this machine took capture hooks on: they are in a harness now, or a hook has backed something up here.</summary>
    /// <remarks>
    /// Hooks are a choice (<c>setup</c> or <c>install-hooks</c> makes it), so a machine that never made it, signed in with
    /// <c>auth login</c> alone, is told how to get them but does not need attention for want of them (cli#259). One whose hooks
    /// have run is one that chose them, so their going missing later is a problem. A sessions, memory or setup record not
    /// marked <see cref="CaptureRecord.FromCommand"/> is a hook's; skill and agent records also come from pushes the user ran.
    /// </remarks>
    public bool HooksChosen { get; init; }

    /// <summary>What needs attention; empty when this machine is syncing.</summary>
    /// <remarks>Pending bytes alone are not a problem: a live session always has some until its next push.</remarks>
    public IReadOnlyList<SyncProblem> Problems
    {
        get
        {
            var problems = new List<SyncProblem>();
            if (SignIn switch
                {
                    SignInState.SignedOut => SyncProblem.NotSignedIn,
                    SignInState.Rejected => SyncProblem.SessionRejected,
                    SignInState.Unreachable => SyncProblem.RegistryUnreachable,
                    SignInState.Unreadable => SyncProblem.SignInUnreadable,
                    _ => (SyncProblem?)null,
                } is { } signIn)
                problems.Add(signIn);
            if (Cluster is { Problem: not null })
                problems.Add(SyncProblem.ClusterUnusable);
            // The rest is about backing up, which a machine with a read-only access token is not meant to do.
            if (Token is { ReadOnly: true })
                return problems;
            if (Hooks.Count == 0)
                problems.Add(SyncProblem.NoHarness);
            else if (HooksChosen && Hooks.Any(h => !h.Installed))
                problems.Add(SyncProblem.HooksMissing);
            // Failures for want of the cluster are that one problem, not one for each kind.
            foreach (var backup in Backups.Where(b => b.Failing && !(b.LastReason == CaptureFailure.NoCluster && Cluster is { Problem: not null })))
            {
                problems.Add(backup.Kind switch
                {
                    CaptureKind.Skills => SyncProblem.SkillsFailing,
                    CaptureKind.Sessions => SyncProblem.SessionsFailing,
                    CaptureKind.Agents => SyncProblem.AgentsFailing,
                    CaptureKind.Configuration => SyncProblem.ConfigurationFailing,
                    _ => SyncProblem.MemoryFailing,
                });
            }

            if (FailedSessions.Count > 0)
                problems.Add(SyncProblem.SessionsAwaitingRetry);
            return problems;
        }
    }
}

/// <summary>Production <see cref="ISyncStatusService"/>.</summary>
internal sealed class SyncStatusService : ISyncStatusService
{
    /// <summary>How long the sign-in probe may wait for the registry; past it the registry counts as unreachable.</summary>
    /// <remarks>Long enough for a refresh and a userinfo call to a healthy registry, short enough that status stays quick offline.</remarks>
    internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    /// <summary>How long the sign-in probe waits again for a registry that did not answer within <see cref="ProbeTimeout"/>.</summary>
    /// <remarks>
    /// A registry whose database paused takes 15 s to answer its first request, 30 s or more after a long pause (registry ADR 0015),
    /// so a first probe that gets no answer is taken for one waking up, and asked once more, for <see cref="RegistryWakeUp.Patience"/>.
    /// </remarks>
    internal static readonly TimeSpan WakeTimeout = RegistryWakeUp.Patience;

    /// <summary>How long, all told, status waits for a registry that never answers.</summary>
    internal static TimeSpan GaveUpAfter => ProbeTimeout + WakeTimeout;

    private readonly ITokenStore _tokens;
    private readonly IEnvironmentToken _environment;
    private readonly ISignInService _signIn;
    private readonly IHookInstallService _hooks;
    private readonly ISessionSyncService _sessions;
    private readonly ISessionLedger _ledger;
    private readonly IClusterChoice _clusters;
    private readonly Func<IReadOnlyList<CaptureRecord>> _records;
    private readonly Func<Uri, CaptureKind, SyncedHere?> _here;
    private readonly Func<Uri, string?, ConfigApplied?> _applied;
    private readonly TimeProvider _time;
    private readonly IRegistryStanding? _standing;

    public SyncStatusService(
        ITokenStore tokens, IEnvironmentToken environment, ISignInService signIn, IHookInstallService hooks, ISessionSyncService sessions, ISessionLedger ledger,
        IClusterChoice clusters, ISkillLedger skills, IAgentLedger agents, IMemoryLedger memory, TimeProvider time, IRegistryStanding standing,
        IConfigLedger configs, IHarnessCatalog harnesses)
        : this(tokens, environment, signIn, hooks, sessions, ledger, clusters, () => CaptureRecords.Read(CaptureRecords.DefaultPath()), time,
            (registry, kind) => Here(skills, agents, memory, registry, kind), standing, (registry, harnessHome) => Applied(configs, harnesses, registry, harnessHome))
    {
    }

    /// <summary>For tests: reads the capture records from <paramref name="records"/>, the sync ledgers through <paramref name="here"/>, and the config ledger through <paramref name="applied"/>.</summary>
    internal SyncStatusService(
        ITokenStore tokens, IEnvironmentToken environment, ISignInService signIn, IHookInstallService hooks, ISessionSyncService sessions, ISessionLedger ledger,
        IClusterChoice clusters, Func<IReadOnlyList<CaptureRecord>> records, TimeProvider time, Func<Uri, CaptureKind, SyncedHere?>? here = null,
        IRegistryStanding? standing = null, Func<Uri, string?, ConfigApplied?>? applied = null)
    {
        _standing = standing;
        _here = here ?? ((_, _) => null);
        _applied = applied ?? ((_, _) => null);
        _tokens = tokens;
        _environment = environment;
        _signIn = signIn;
        _hooks = hooks;
        _sessions = sessions;
        _ledger = ledger;
        _clusters = clusters;
        _records = records;
        _time = time;
    }

    /// <inheritdoc />
    /// <exception cref="FormatException">The registry option, environment value, or saved default is not a usable URL.</exception>
    public async Task<SyncStatus> CheckAsync(SyncStatusRequest request, CancellationToken cancellationToken)
    {
        var (registry, source) = RegistryEndpoint.ResolveWithSource(request.Registry);
        StoredToken? stored = null;
        SignInState signIn;
        string? login = null;
        SessionCheck? check = null;
        string? unreadable = null;
        try
        {
            stored = _environment.IsSet ? null : _tokens.Load(registry);
            (signIn, login, check) = await SignInAsync(registry, stored, request.Offline, cancellationToken);
        }
        catch (CredentialsUnreadableException ex)
        {
            (signIn, unreadable) = (SignInState.Unreadable, ex.Message);
        }

        // The check reads the store again, and may be the read that failed.
        if (check is { Verification: SessionVerification.Unreadable })
            (unreadable, check) = (check.Problem, null);

        var hooks = _hooks.Uninstall(new HookInstallOptions { RootOverride = request.HarnessHome, DryRun = true }).Results
            .Select(r => new HookStatus(r.Harness.Id, r.Change?.SettingsPath ?? string.Empty, r.Change?.Change == HookChange.Removed, r.Error))
            .ToList();

        var authority = registry.GetLeftPart(UriPartial.Authority);
        var cluster = await ClusterAsync(registry, ask: signIn == SignInState.SignedIn, cancellationToken);
        var everyRecord = _records();
        var records = everyRecord
            .Where(r => (r.Registry is null || string.Equals(r.Registry, authority, StringComparison.OrdinalIgnoreCase)) && !Settled(r, cluster))
            .ToList();
        var backups = Enum.GetValues<CaptureKind>()
            .Select(kind => Summarize(kind, records.Where(r => r.Kind == kind).ToList()) with
            {
                Here = _here(registry, kind),
                Applied = kind == CaptureKind.Configuration ? _applied(registry, request.HarnessHome) : null,
            })
            .ToList();

        var standing = signIn == SignInState.SignedIn && request.Start is { } start && _standing is not null
            ? await _standing.CompareAsync(request.Registry, request.HarnessHome, start, cancellationToken)
            : null;

        var pending = _sessions.Status(registry.ToString(), null, request.HarnessHome).Transcripts.Where(t => t.BytesPending > 0).ToList();

        return new SyncStatus(
            registry, source, signIn, login, hooks, backups, _ledger.FailedBackups(registry),
            pending.Sum(t => t.BytesPending), pending.Count)
        {
            FromEnvironment = _environment.IsSet,
            IsAccessToken = _environment.IsSet || stored is { IsAccessToken: true },
            Token = check?.Token,
            TokenProblem = check?.Problem,
            SignInProblem = unreadable,
            Cluster = cluster,
            Standing = standing,
            Telemetry = TelemetryReport.Current(),
            HooksChosen = hooks.Any(h => h.Installed) || everyRecord.Any(r => r.FromCommand != true && r.Kind is CaptureKind.Sessions or CaptureKind.Memory or CaptureKind.Configuration),
        };
    }

    // Choosing a cluster, or going back to everything, changes what a backup covers: a failure from before may be of an item
    // that no longer goes, and nothing would ever succeed to clear it. Sessions and this machine's setup go whatever the cluster.
    private static bool Settled(CaptureRecord record, ClusterStanding? cluster) =>
        !record.Ok && record.Kind is not (CaptureKind.Sessions or CaptureKind.Configuration) && (cluster is null ? record.Reason == CaptureFailure.NoCluster : record.At < cluster.Since);

    private async Task<ClusterStanding?> ClusterAsync(Uri registry, bool ask, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(ProbeTimeout, _time);
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await _clusters.StandingAsync(registry, ask, probe.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException && !cancellationToken.IsCancellationRequested)
        {
            return await _clusters.StandingAsync(registry, ask: false, cancellationToken);
        }
    }

    // The credential store answers signed out without the network; only a stored sign-in or an access token is checked, and briefly.
    private async Task<(SignInState, string? Login, SessionCheck?)> SignInAsync(Uri registry, StoredToken? stored, bool offline, CancellationToken cancellationToken)
    {
        if (!_environment.IsSet && stored is null)
            return (SignInState.SignedOut, null, null);
        if (offline)
            return (SignInState.NotChecked, stored?.Login, null);

        // A registry that does not answer the quick probe may be waking up: it is asked once more, with longer to answer.
        var first = await ProbeSignInAsync(registry, stored, ProbeTimeout, cancellationToken);
        return first.State == SignInState.Unreachable
            ? await ProbeSignInAsync(registry, stored, WakeTimeout, cancellationToken)
            : first;
    }

    private async Task<(SignInState State, string? Login, SessionCheck? Check)> ProbeSignInAsync(
        Uri registry, StoredToken? stored, TimeSpan wait, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(wait, _time);
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            var check = await _signIn.CheckAsync(registry, probe.Token);
            return check.Verification switch
            {
                SessionVerification.Verified => (SignInState.SignedIn, check.Login, check),
                SessionVerification.Rejected => (SignInState.Rejected, check.Login, check),
                SessionVerification.NoSession => (SignInState.SignedOut, null, check),
                SessionVerification.Unreadable => (SignInState.Unreadable, null, check),
                _ => (SignInState.Unreachable, check.Login, check),
            };
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException && !cancellationToken.IsCancellationRequested)
        {
            return (SignInState.Unreachable, stored?.Login, null);
        }
    }

    // What the ledgers hold for the registry: a refusal-only record (no content synced) and a deletion are not items here.
    private static SyncedHere? Here(ISkillLedger skills, IAgentLedger agents, IMemoryLedger memory, Uri registry, CaptureKind kind) => kind switch
    {
        CaptureKind.Skills => SyncedHere.Of(skills.Entries(registry).Values.Where(e => e.ContentHash.Length > 0).Select(e => e.PulledAt)),
        CaptureKind.Agents => SyncedHere.Of(agents.Entries(registry).Values.Where(e => e.ContentHash.Length > 0).Select(e => e.PulledAt)),
        CaptureKind.Memory => SyncedHere.Of(memory.All(registry).Where(e => !e.Deleted).Select(e => e.PulledAt)),
        _ => null,
    };

    // The newest apply into Claude Code's folder, the one setup backs up: read from the config ledger alone, no registry asked.
    private static ConfigApplied? Applied(IConfigLedger configs, IHarnessCatalog harnesses, Uri registry, string? harnessHome) =>
        harnesses.ById("claude-code") is { } harness && harness.TryLocate(harnessHome, out var location)
            ? configs.LastApplied(registry, location.ConfigDir)
            : null;

    internal static BackupStatus Summarize(CaptureKind kind, IReadOnlyList<CaptureRecord> records)
    {
        var lastSuccess = records.LastOrDefault(r => r.Ok);
        var lastFailure = records.LastOrDefault(r => !r.Ok);
        var since = records.Count(r => !r.Ok && (lastSuccess is null || r.At > lastSuccess.At));
        var lastNote = records.LastOrDefault(r => r.Note is not null);
        return new BackupStatus(kind, lastSuccess?.At, lastFailure?.At, since, lastFailure?.Reason, lastFailure?.Error, lastNote?.At, lastNote?.Note);
    }
}
