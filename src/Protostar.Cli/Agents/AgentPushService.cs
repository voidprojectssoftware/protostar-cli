using System.Security.Cryptography;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Sync;

namespace Protostar.Cli.Agents;

/// <summary>Production <see cref="IAgentPushService"/>.</summary>
/// <remarks>
/// <para>
/// Copied from <see cref="Skills.SkillPushService"/> and cut down to what agents have in 7.1 (ADR 0003: copy the
/// versioning rules, do not share them; a fix to one copy must be checked against the other). Everything that can stop
/// the run (bad URL, unknown agent, no session, an unreachable registry or one without agents) is checked before the
/// first upload.
/// </para>
/// <para>
/// The base each push names is the version the ledger says this copy last synced, or 0 for a copy the ledger has no
/// record of (it can create an agent but never overwrite one it has not seen). An unchanged copy costs the hook nothing;
/// the command confirms it with one list request per run.
/// </para>
/// <para>
/// A recorded base is a version of the project the record names, so a project agent is sent with it only when its folder is
/// still in that project (#138, as <see cref="Skills.SkillPushService"/>): the command and the hook ask once per folder, and
/// only for a copy about to be uploaded. A copy recorded under another project is sent with base 0, and one whose folder's
/// project cannot be told is not sent.
/// </para>
/// <para>
/// The command also settles an unedited copy recorded under another project by <see cref="LinkedAgentCopy"/>: still that
/// project's agent, so reported unchanged, or this folder's project's, so sent with base 0 like an edited one. The hook
/// lists nothing, so it only ever sends edited copies, and names the project they went to from the push's answer.
/// </para>
/// <para>
/// A record of a project agent that a link on another machine moved is followed through
/// <see cref="MovedAgentLedger.FollowAsync"/>: an agent of that name in another project, none left in the recorded
/// project, and the recorded version's content (from the list, or one download when the agent moved on since) the same.
/// </para>
/// </remarks>
internal sealed class AgentPushService : IAgentPushService
{
    private readonly IHarnessCatalog _catalog;
    private readonly IAccessTokenProvider _tokens;
    private readonly IAgentApi _api;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IAgentLedger _ledger;
    private readonly IProjectFactsResolver _facts;
    private readonly IMachineIdentity _machine;
    private readonly IMachineRegistration _registration;
    private readonly IProjectApi _projects;
    private readonly ICheckoutBranches _branches;
    private readonly ISyncStateAnswers _answers;

    public AgentPushService(
        IHarnessCatalog catalog, IAccessTokenProvider tokens, IAgentApi api, IRegistryCapabilities capabilities, IAgentLedger ledger,
        IProjectFactsResolver facts, IMachineIdentity machine, IProjectApi projects, ICheckoutBranches branches, IMachineRegistration registration, ISyncStateAnswers answers)
    {
        _registration = registration;
        _answers = answers;
        _branches = branches;
        _catalog = catalog;
        _tokens = tokens;
        _api = api;
        _capabilities = capabilities;
        _ledger = ledger;
        _facts = facts;
        _machine = machine;
        _projects = projects;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SyncStateQuestion>> SyncStateQuestionsAsync(AgentPushRequest request, string accessToken, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException)
        {
            return [];
        }

        var discovered = Discover(request.HarnessId, request.HarnessHome, request.ProjectStart, out var failure);
        if (failure != AgentPushRunFailure.None)
            return [];

        var heres = new Dictionary<string, Guid?>(StringComparer.Ordinal);
        var questions = new List<SyncStateQuestion>();
        foreach (var agent in discovered)
        {
            if (agent.Name is null || Hash(agent) is not { } hash)
                continue;

            var inProject = agent.Scope == AgentScope.Project;
            Guid? folder = null;
            if (inProject)
            {
                if (!heres.TryGetValue(agent.ProjectRoot!, out folder))
                {
                    var here = await _projects.ResolveProjectAsync(registry, accessToken, _machine.Get().Id, _facts.Resolve(agent.ProjectRoot!), cancellationToken);
                    if (!here.Ok)
                        continue;
                    heres[agent.ProjectRoot!] = folder = here.Value!.ProjectId;
                }
            }

            questions.AddRange(AgentSyncQuestions.AllFor(_ledger.Get(registry, agent.Path), agent.Name, hash, inProject, folder));
        }

        return questions;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, LocalBackup> Backups(IReadOnlyList<DiscoveredAgent> agents, string? registry)
    {
        var backups = new Dictionary<string, LocalBackup>(StringComparer.Ordinal);
        Uri uri;
        try
        {
            uri = RegistryEndpoint.Resolve(registry);
        }
        catch (FormatException)
        {
            return backups;
        }

        foreach (var agent in agents)
        {
            if (agent.Name is null || Hash(agent) is not { } hash)
                continue;
            var recorded = _ledger.Get(uri, agent.Path);
            backups[agent.Path] = LocalBackup.Of(hash, recorded?.ContentHash, recorded?.Version, recorded is not null && Vouches(recorded, agent));
        }

        return backups;
    }

    /// <inheritdoc />
    public IReadOnlyList<DiscoveredAgent> Changed(string? harnessHome, string? projectStart, string? registry)
    {
        Uri uri;
        try
        {
            uri = RegistryEndpoint.Resolve(registry);
        }
        catch (FormatException)
        {
            return [];
        }

        var changed = new List<DiscoveredAgent>();
        var names = new HashSet<(AgentScope, string?, string)>();
        foreach (var agent in Discover(null, harnessHome, projectStart, out _))
        {
            if (agent.Name is null || agent.Description is null || Hash(agent) is not { } hash)
                continue;
            var duplicate = !names.Add(Key(agent));
            var recorded = _ledger.Get(uri, agent.Path);
            if (recorded is not null && (Vouches(recorded, agent) && recorded.ContentHash == hash || Remembers(recorded, hash, duplicate) || recorded.DismissedHash == hash))
                continue;
            changed.Add(agent);
        }

        return changed;
    }

    // Takes every pending project agent whose checkout is off its default branch out of the uploads, as a row that says why
    // (cli#78). Returns the note a run gives once when a pending project agent's checkout has no default branch to tell,
    // which is then pushed as before; null when there is none.
    private string? HoldOffBranch(IReadOnlyList<DiscoveredAgent> selected, List<(int Index, byte[] Content, string Hash)> pending, AgentPushEntry?[] entries)
    {
        string? unknown = null;
        foreach (var (index, _, _) in pending.ToList())
        {
            var agent = selected[index];
            if (agent.Scope != AgentScope.Project)
                continue;
            var branch = _branches.Of(agent.ProjectRoot ?? agent.Path);
            if (branch.Holds("project agents") is { } held)
            {
                pending.RemoveAll(p => p.Index == index);
                entries[index] = new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.OffDefaultBranch, null, held));
            }
            else
            {
                unknown ??= branch.Unknown("project agents");
            }
        }

        return unknown;
    }

    private static AgentPushRunFailure Failure(SessionSyncFailure failure) => failure switch
    {
        SessionSyncFailure.NotLoggedIn => AgentPushRunFailure.NotLoggedIn,
        SessionSyncFailure.SessionExpired => AgentPushRunFailure.SessionExpired,
        SessionSyncFailure.RegistryUnreachable => AgentPushRunFailure.RegistryUnreachable,
        SessionSyncFailure.Incompatible => AgentPushRunFailure.Incompatible,
        _ => AgentPushRunFailure.NoCluster,
    };

    // Whether a refusal of these exact bytes still stands: a duplicate's only while another file still holds its name, so the
    // copy left once the other goes is backed up by the next SessionEnd.
    private static bool Remembers(AgentLedgerEntry recorded, string hash, bool duplicate) =>
        recorded.RefusedHash == hash && (recorded.RefusedDuplicateOf is null || duplicate);

    // An agent's identity in its scope: two files with one key are the same agent to the registry.
    private static (AgentScope, string?, string) Key(DiscoveredAgent agent) => (agent.Scope, Root(agent), agent.Name!.ToLowerInvariant());

    /// <inheritdoc />
    public async Task<AgentPushRunResult> PushAsync(AgentPushRequest request, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException ex)
        {
            return AgentPushRunResult.Fail(AgentPushRunFailure.InvalidRegistry, ex.Message);
        }

        var discovered = Discover(request.HarnessId, request.HarnessHome, request.ProjectStart, out var failure);
        if (failure != AgentPushRunFailure.None)
            return AgentPushRunResult.Fail(failure, request.HarnessId, registry);

        var selected = discovered;
        if (request.Names.Count > 0)
        {
            if (request.Names.FirstOrDefault(n => !discovered.Any(a => string.Equals(a.Name, n, StringComparison.OrdinalIgnoreCase))) is { } missing)
                return AgentPushRunResult.Fail(AgentPushRunFailure.AgentNotFound, missing, registry);
            var wanted = new HashSet<string>(request.Names, StringComparer.OrdinalIgnoreCase);
            selected = discovered.Where(a => a.Name is not null && wanted.Contains(a.Name)).ToList();
        }

        if (request.Cluster is { } keepsTo)
            selected = selected.Where(a => !keepsTo.LeavesAlone(LocalItem.Of(a))).ToList();

        // A file without a name or description is the user's to fix, and `agents push` says so. The hook leaves it out, so
        // it is not reported as a failed backup at the end of every session.
        if (request.FromHook)
            selected = selected.Where(a => a.Name is not null && a.Description is not null).ToList();

        // --as moves the file to <NEW>.md once the registry has the new agent, so a name or a file another agent of the scope
        // already uses here would leave two agents answering to it. Every harness's agents count, as they share the registry.
        var local = request.HarnessId is null ? discovered : Discover(null, request.HarnessHome, request.ProjectStart, out _);
        if (request.As is { } asName)
        {
            if (AsProblem(request.Names, selected, asName) is { } asProblem)
                return AgentPushRunResult.Fail(AgentPushRunFailure.InvalidAs, asProblem, registry);
            if (LocalHolder(selected[0], asName, local) is { } localHolder)
                return AgentPushRunResult.Fail(AgentPushRunFailure.InvalidAs, Taken(asName, localHolder, selected[0], local, null), registry);
        }

        var entries = new AgentPushEntry?[selected.Count];
        var pending = new List<(int Index, byte[] Content, string Hash)>();
        var unconfirmed = new List<(int Index, byte[] Content, string Hash)>();
        var renamedHere = new List<(int Index, byte[] Content, string Hash)>();
        // --as pushes under a new name, so there is no record of it to confirm: it always uploads.
        var verify = !request.FromHook && request.As is null;
        var seen = new Dictionary<(AgentScope, string?, string), (DiscoveredAgent Agent, string? Hash)>();
        for (var i = 0; i < selected.Count; i++)
        {
            var agent = selected[i];
            if (agent.Name is null || agent.Description is null)
            {
                entries[i] = new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Refused, null, NoManifestMessage(agent)));
                continue;
            }

            byte[] content;
            try
            {
                content = File.ReadAllBytes(agent.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                entries[i] = new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Failed, null, $"Could not read the agent file: {ex.Message}"));
                continue;
            }

            var hash = Hash(content);
            var key = Key(agent);
            var recorded = _ledger.Get(registry, agent.Path);
            if (seen.TryGetValue(key, out var first))
            {
                entries[i] = new AgentPushEntry(agent, Duplicate(registry, agent, recorded, first.Agent, first.Hash, hash));
                continue;
            }
            seen[key] = (agent, hash);

            // The user chose to keep this copy of a removed agent here unsynced (`agents dismiss`): nothing to send or ask.
            if (!request.Force && request.As is null && recorded?.DismissedHash is { } dismissed && dismissed == hash)
            {
                entries[i] = new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Skipped, recorded.Version,
                    $"Dismissed: '{recorded.Name}' was deleted or renamed in the registry, and this copy is kept here unsynced. " +
                    $"{ShellWord.Inline($"protostar agents push {agent.Name!} --force")} backs it up as a separate agent.", recorded.ProjectId));
                continue;
            }

            // Its name line says another name than the agent this file synced as: renamed by editing the file, Claude Code's own
            // way. Uploading it would fork the agent into two registry agents at one path, which no machine can hold both of, so
            // it is refused with the command that renames the agent (cli#143). The command first lists, to see whether the old
            // agent is still there to rename; the hook refuses from the ledger alone.
            if (request.As is null && recorded is not null && RenamedHere(recorded, agent))
            {
                if (verify)
                    renamedHere.Add((i, content, hash));
                else
                    entries[i] = new AgentPushEntry(agent, request.FromHook && recorded.RefusedAsRename && recorded.RefusedHash == hash
                        ? new AgentPushOutcome(AgentPushStatus.Refused, recorded.Version, RenamedHereMessage(recorded.Name, agent.Name) + Remembered, recorded.ProjectId, Remembered: true)
                        : RefuseRenamedHere(registry, agent, recorded, hash, RenamedHereMessage(recorded.Name, agent.Name)));
                continue;
            }

            if (!request.Force && request.As is null && recorded is not null && Vouches(recorded, agent) && recorded.ContentHash == hash)
            {
                if (verify)
                    unconfirmed.Add((i, content, hash));
                else
                    entries[i] = new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Unchanged, recorded.Version, null, recorded.ProjectId));
                continue;
            }

            // The registry already refused exactly these bytes. The hook answers from the ledger until the file changes.
            if (request.FromHook && recorded is not null && recorded.RefusedHash == hash && recorded.RefusedDuplicateOf is null)
            {
                entries[i] = new AgentPushEntry(agent, recorded.RefusedAsRemoved
                    ? new AgentPushOutcome(AgentPushStatus.Removed, recorded.RefusedVersion,
                        RemovedMessage(agent.Name, new RegistryRemovedAgent(agent.Name, recorded.ProjectId, recorded.RefusedVersion ?? 0, recorded.RefusedRenamedTo), edited: true) + Remembered,
                        recorded.ProjectId, Remembered: true, RenamedTo: recorded.RefusedRenamedTo)
                    : new AgentPushOutcome(AgentPushStatus.Stale, recorded.RefusedVersion,
                        StaleMessage(Vouches(recorded, agent) ? recorded.Version : 0, recorded.RefusedVersion) + Remembered, recorded.ProjectId, Remembered: true));
                continue;
            }

            pending.Add((i, content, hash));
        }

        if (request.Cluster is { } cluster)
        {
            // What the ledger settled needs no request, so a hook whose agents did not change still makes none.
            var open = Enumerable.Range(0, selected.Count)
                .Where(i => entries[i]?.Outcome is not ({ Status: AgentPushStatus.Unchanged } or { Remembered: true })).ToList();
            var (outside, problem) = await cluster.OutsideAsync([.. open.Select(i => LocalItem.Of(selected[i]))], cancellationToken);
            if (problem is not null)
                return AgentPushRunResult.Fail(Failure(problem.Failure), problem.InOneLine, registry);
            foreach (var i in open.Where(i => outside.Contains(LocalItem.Of(selected[i]))))
            {
                entries[i] = null;
                pending.RemoveAll(p => p.Index == i);
                unconfirmed.RemoveAll(p => p.Index == i);
                renamedHere.RemoveAll(p => p.Index == i);
            }
        }

        // Project agents sync only from a checkout on the default branch (cli#78). Settled here, before any request, so a
        // feature-branch edit costs nothing. Unchanged copies still go on to be confirmed: that only reads.
        var unknownBranch = HoldOffBranch(selected, pending, entries);

        var mustList = verify && (unconfirmed.Count > 0 || renamedHere.Count > 0 || pending.Any(p => Synced(registry, selected[p.Index]) is not null));

        // A copy no sync record vouches for may still be a byte-identical copy of an agent since deleted or renamed
        // (cli#141). The command and the hook both check, but only for such a copy, which was about to be uploaded anyway,
        // and only from a registry that sends the hashes: an unchanged or ledgered agent still costs the hook nothing, and an
        // older registry is pushed to exactly as before.
        var unsynced = request.As is null && pending.Any(p => Synced(registry, selected[p.Index]) is null);
        AgentPushRunResult Done() => new(AgentPushRunFailure.None, null, registry, entries.OfType<AgentPushEntry>().ToList())
        {
            StillRefused = request.Names.Count == 0 ? [] : StillRefused(registry, discovered.Except(selected)),
            Warning = unknownBranch,
        };

        if (pending.Count == 0 && !mustList)
            return Done();

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
        {
            var noSession = lookup.State switch
            {
                SessionState.None => AgentPushRunFailure.NotLoggedIn,
                SessionState.RegistryUnreachable => AgentPushRunFailure.RegistryUnreachable,
                _ => AgentPushRunFailure.SessionExpired,
            };
            return AgentPushRunResult.Fail(noSession, lookup.Problem, registry);
        }
        if (lookup.ReadOnly)
            return AgentPushRunResult.Fail(AgentPushRunFailure.ReadOnlyToken, AccessTokenPresenter.ReadOnlyRefused, registry);

        // An older registry has no /v1/agents: say so before anything is sent, rather than failing on a 404.
        var projectAgents = pending.Concat(unconfirmed).Concat(renamedHere).Any(p => selected[p.Index].Scope == AgentScope.Project);
        var check = projectAgents
            ? await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Agents, RegistryCapability.Projects)
            : await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Agents);
        if (!check.Ok)
        {
            return AgentPushRunResult.Fail(
                check.Failure == RegistryCheckFailure.Unreachable ? AgentPushRunFailure.RegistryUnreachable : AgentPushRunFailure.Incompatible, check.Detail, registry);
        }
        await _registration.EnsureAsync(registry, session.AccessToken, cancellationToken);

        if (request.As is { } asNew)
        {
            // Nothing pending means the one agent was refused locally (no name or description, unreadable): that is the answer.
            if (pending.FirstOrDefault() is not { Content: { } asContent } asOne)
                return Done();
            var taken = await RegistryNamesAsync(registry, session.AccessToken, selected[0], cancellationToken);
            if (taken.Failure is { } takenFailure)
                return takenFailure;
            if (RegistryHolder(asNew, taken) is { } registryHolder)
                return AgentPushRunResult.Fail(AgentPushRunFailure.InvalidAs, Taken(asNew, registryHolder, selected[0], local, taken), registry);
            entries[asOne.Index] = new AgentPushEntry(selected[asOne.Index], await PushAsAsync(registry, session.AccessToken, selected[asOne.Index], asContent, asNew, cancellationToken));
            return Done();
        }

        var gone = new HashSet<int>();

        // Which project each project agent's folder is in now, asked at most once per folder.
        var heres = new Dictionary<string, ApiResult<RemoteProject>>(StringComparer.Ordinal);
        async Task<ApiResult<RemoteProject>> HereAsync(DiscoveredAgent agent)
        {
            if (!heres.TryGetValue(agent.ProjectRoot!, out var here))
                heres[agent.ProjectRoot!] = here = await _projects.ResolveProjectAsync(registry, session.AccessToken, _machine.Get().Id, _facts.Resolve(agent.ProjectRoot!), cancellationToken);
            return here;
        }

        var match = unsynced && check.Supports(RegistryCapability.AgentTombstoneHashes) == CapabilitySupport.Listed;
        RegistryAgentList? listed = null;
        if (mustList || match)
        {
            listed = await _api.ListAgentsAsync(registry, session.AccessToken, cancellationToken);
            if (listed.Agents is null)
                return AgentPushRunResult.Fail(AgentPushRunFailure.ListFailed, listed.Error, registry);
        }

        // From a registry that decides sync state (ADR 0007), one request answers for every copy left to settle; the rules
        // below then read its answers. From an older registry, none, and the CLI's own copy of the rules decides as before.
        var answers = listed is null
            ? new Dictionary<int, SyncStateAnswer>()
            : await AskAsync(registry, session.AccessToken, selected, pending.Concat(unconfirmed).Concat(renamedHere), HereAsync, cancellationToken);

        if (match)
            await MatchUnsyncedAsync(registry, selected, pending, entries, gone, listed!, HereAsync, request.Force, answers, cancellationToken);

        if (mustList)
        {
            var list = listed!;
            var agents = list.Agents!;

            foreach (var (index, content, hash) in renamedHere)
            {
                if (SettleRenamedHere(registry, selected[index], content, hash, list, request.Force, answers.GetValueOrDefault(index)) is { } settled)
                    entries[index] = new AgentPushEntry(selected[index], settled);
                else
                    pending.Add((index, content, hash));
            }

            // An unedited project agent copy recorded under a project other than its folder's (pulled while the folder was
            // linked elsewhere) is still that project's agent, or this folder's project's and never synced there
            // (LinkedAgentCopy). An edited one is never still that project's: the folder check below sends it with no base.
            // A copy of an agent removed from the registry is reported as such below, like any other.
            foreach (var (index, content, hash) in unconfirmed.ToList())
            {
                var agent = selected[index];
                if (agent.Scope != AgentScope.Project || Synced(registry, agent) is not { ProjectId: not null })
                    continue;

                // A record of an agent a link moved follows it first, so a move is never mistaken for a copy an unlink left.
                var answer = answers.GetValueOrDefault(index);
                await StillInRegistryAsync(registry, session.AccessToken, agent, agents, answer, cancellationToken);
                if (Synced(registry, agent) is not { ProjectId: { } syncedIn } recorded)
                    continue;
                if (answer is null ? list.RemovalOf(recorded.Name, syncedIn, recorded.Version) is not null : answer.LeftBehind == LeftBehindFate.Removed)
                    continue;
                var here = await HereAsync(agent);
                if (!here.Ok || !LinkedAgentCopy.NamesOtherProject(recorded, here.Value!.ProjectId))
                    continue;

                // The registry says whose the copy is now, when it was asked; otherwise the CLI's own rule does.
                var still = answer?.LeftBehind is not null
                    ? answer is { LeftBehind: LeftBehindFate.StillLinked, Current: { } linked }
                        ? agents.FirstOrDefault(a => a.ProjectId == linked.ProjectId && string.Equals(a.Name, linked.Name, StringComparison.Ordinal))
                        : null
                    : LinkedAgentCopy.StillOf(recorded, hash, here.Value.ProjectId, agents);
                unconfirmed.RemoveAll(u => u.Index == index);
                if (still is { } owner)
                    entries[index] = new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Unchanged, recorded.Version, LinkedAgentCopy.StillNote(owner), owner.ProjectId, owner.ProjectName));
                else
                    pending.Add((index, content, hash));
            }

            // A copy whose registry agent is gone: of an agent deleted or renamed since it synced, reported and not uploaded
            // (that would undo the delete or rename) unless forced; or of one the registry has no memory of, backed up again.
            foreach (var (index, _, hash) in pending.ToList())
            {
                var agent = selected[index];
                var answer = answers.GetValueOrDefault(index);
                if (await StillInRegistryAsync(registry, session.AccessToken, agent, agents, answer, cancellationToken))
                    continue;
                gone.Add(index);
                if (Removal(registry, agent, list, answer) is { } removal && !request.Force)
                {
                    pending.RemoveAll(p => p.Index == index);
                    entries[index] = new AgentPushEntry(agent, RefuseRemoved(registry, agent, hash, removal));
                }
            }

            foreach (var (index, content, hash) in unconfirmed)
            {
                var agent = selected[index];
                if (await StillInRegistryAsync(registry, session.AccessToken, agent, agents, answers.GetValueOrDefault(index), cancellationToken))
                {
                    var recorded = _ledger.Get(registry, agent.Path)!;
                    entries[index] = new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Unchanged, recorded.Version, null, recorded.ProjectId));
                }
                else if (Removal(registry, agent, list, answers.GetValueOrDefault(index)) is { } removal)
                {
                    // Unedited since it synced, so nothing of this machine's is at risk: only report it.
                    entries[index] = new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Removed, removal.LastVersion,
                        RemovedMessage(agent.Name!, removal, edited: false), _ledger.Get(registry, agent.Path)?.ProjectId, RenamedTo: removal.RenamedTo));
                }
                else
                {
                    gone.Add(index);
                    pending.Add((index, content, hash));
                }
            }
        }

        // A recorded base is a version of the project the record names, so it is sent only to that project (#138). For each
        // project agent about to be sent with one, ask once per folder which project the folder is in now: a copy recorded under
        // another project goes with no base, and one whose folder's project cannot be told is not sent. The hook asks too, but
        // only for an edited copy it was about to upload anyway, so an unchanged agent still costs it nothing.
        var elsewhere = new HashSet<int>();
        foreach (var (index, _, _) in pending.ToList())
        {
            var agent = selected[index];
            if (agent.Scope != AgentScope.Project || gone.Contains(index) || Synced(registry, agent) is not { ProjectId: { } syncedIn } recorded)
                continue;
            var here = await HereAsync(agent);
            if (!here.Ok)
            {
                pending.RemoveAll(p => p.Index == index);
                entries[index] = new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Failed, null,
                    $"Could not tell which project this folder is in now, so this copy's base (v{recorded.Version}, recorded against the project it last synced in) " +
                    "could not be checked against it. Nothing was sent; the next push tries again."));
            }
            else if (here.Value!.ProjectId != syncedIn)
            {
                elsewhere.Add(index);
            }
        }

        // A copy the list settled as this folder's project's joined the uploads after the first check.
        unknownBranch ??= HoldOffBranch(selected, pending, entries);
        foreach (var (index, content, hash) in pending.OrderBy(p => p.Index))
            entries[index] = new AgentPushEntry(selected[index], await PushOneAsync(
                registry, session.AccessToken, selected[index], content, hash, request.Force, gone.Contains(index), elsewhere.Contains(index), cancellationToken));

        return Done();
    }

    // Pushes one agent on the base its copy last synced, and records the result. With force a stale refusal is answered by
    // pushing on the version the registry just named (keep mine), and a removed one by pushing as new (base 0). A copy last
    // synced in a project its folder has since left (elsewhere) has no base in the folder's project, so it pushes base 0.
    private async Task<AgentPushOutcome> PushOneAsync(
        Uri registry, string accessToken, DiscoveredAgent agent, byte[] content, string hash, bool force, bool gone, bool elsewhere, CancellationToken cancellationToken)
    {
        var name = agent.Name!;
        var syncedIn = elsewhere ? Synced(registry, agent)?.ProjectId : null;
        var basis = gone || elsewhere ? null : Synced(registry, agent);
        var based = basis?.Version ?? 0;
        var project = ProjectOf(agent);
        using var source = PushSource.Begin(agent.Path);

        var outcome = await _api.PushAgentAsync(registry, accessToken, agent.RelativePath, content, project, based, _machine.Get().Id, cancellationToken);
        var replaced = false;
        if (outcome.Status == AgentPushStatus.Removed && force)
        {
            gone = true;
            outcome = await _api.PushAgentAsync(registry, accessToken, agent.RelativePath, content, project, 0, _machine.Get().Id, cancellationToken);
        }
        else if (outcome is { Status: AgentPushStatus.Stale, Version: { } current } && force)
        {
            outcome = await _api.PushAgentAsync(registry, accessToken, agent.RelativePath, content, project, current, _machine.Get().Id, cancellationToken);
            replaced = outcome.Status == AgentPushStatus.Created;
            if (replaced)
                outcome = outcome with { Message = $"Replaced v{current}, which reached the registry after this copy's {Basis(based)}. v{current} stays in its history." };
        }

        if (elsewhere && outcome.Succeeded && !replaced)
        {
            // LeftProject lets the hook's line, which nobody watches, name where the copy went.
            outcome = outcome with
            {
                Message = $"Last synced as another project's agent, which this folder is no longer in, so it now belongs to this folder's project: backed it up there as a new agent.",
                LeftProject = syncedIn,
            };
        }
        else if (gone && outcome.Succeeded && !replaced)
        {
            outcome = outcome with
            {
                Message = force
                    ? $"Restored: '{name}' had been deleted or renamed in the registry; pushed this copy as a new agent named '{name}'."
                    : $"'{name}' was renamed or deleted in the registry; backed it up again as '{name}'.",
            };
        }

        if (outcome.Succeeded)
        {
            _ledger.Record(registry, agent.Path, new AgentLedgerEntry(hash, outcome.Version ?? 0, name, outcome.ProjectId));
            if (outcome.Version is { } pushed)
                _answers.Learned(registry, AgentSyncQuestions.For(name, outcome.ProjectId, pushed, hash, inProject: false, null),
                    new SyncStateAnswer(RegistrySyncState.UpToDate, Edited: false));
        }
        else if (outcome.Status == AgentPushStatus.Stale)
        {
            var entry = basis ?? new AgentLedgerEntry(string.Empty, 0, name, outcome.ProjectId);
            _ledger.Record(registry, agent.Path, entry.Refusing(hash, outcome.Version));
            outcome = outcome with { Message = StaleMessage(based, outcome.Version, syncedElsewhere: elsewhere) };
        }
        else if (outcome.Status == AgentPushStatus.Removed && basis is not null)
        {
            _ledger.Record(registry, agent.Path, basis.Refusing(hash, outcome.Version, asRemoved: true, renamedTo: outcome.RenamedTo));
            outcome = outcome with { Message = RemovedMessage(name, new RegistryRemovedAgent(name, outcome.ProjectId, outcome.Version ?? 0, outcome.RenamedTo), edited: true) };
        }

        return outcome;
    }

    // Keep both: pushes the copy as a new registry agent named newName (its name line rewritten to match) at the path
    // <newName>.md beside the file, then moves the file there the same way. Base 0: newName must be a new agent, so an
    // existing agent of that name is refused, never overwritten.
    //
    // A new file, not the same one renamed in place as `agents rename` does: a rename replaces the agent, so its path stays
    // its own, but here both agents live on. Two registry agents stored at one path could never both be installed on a
    // machine, since a pull will not write over a file holding another agent, so the original's path is left free for it.
    private async Task<AgentPushOutcome> PushAsAsync(
        Uri registry, string accessToken, DiscoveredAgent agent, byte[] content, string newName, CancellationToken cancellationToken)
    {
        var renamed = AgentInstaller.Named(content, newName);
        if (renamed.AsSpan().SequenceEqual(content))
        {
            return new AgentPushOutcome(AgentPushStatus.Refused, null,
                "Its front matter has no `name:` line protostar can rewrite, so nothing was pushed. Set the name in the file by hand, then push it.");
        }

        var path = NewPath(agent, newName);
        var directory = Path.GetDirectoryName(agent.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var relative = (string.IsNullOrEmpty(directory) ? "" : directory.Replace(Path.DirectorySeparatorChar, '/') + "/") + newName + ".md";
        var outcome = await _api.PushAgentAsync(registry, accessToken, relative, renamed, ProjectOf(agent), 0, _machine.Get().Id, cancellationToken);
        if (outcome.Status == AgentPushStatus.Stale)
            return new AgentPushOutcome(AgentPushStatus.Refused, null, $"The registry already has an agent named '{newName}' with other content, so nothing was pushed. Choose another name.");
        if (!outcome.Succeeded)
            return outcome;

        var pushed = $"Pushed as '{newName}' (v{outcome.Version})";
        try
        {
            AgentInstaller.Write(path, renamed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return outcome with
            {
                Message = $"{pushed}, but {path} could not be written ({ex.Message}), so this file still holds '{agent.Name}' as it was. " +
                    $"{ShellWord.Inline($"protostar agents pull {newName}")} installs the new agent there.",
            };
        }

        _ledger.Record(registry, path, new AgentLedgerEntry(Hash(renamed), outcome.Version ?? 0, newName, outcome.ProjectId));
        try
        {
            File.Delete(agent.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return outcome with
            {
                Message = $"{pushed} and written to {path}, but {agent.Path} could not be removed ({ex.Message}). Remove it by hand, then " +
                    $"{ShellWord.Inline($"protostar agents pull {agent.Name!}")} installs the registry's '{agent.Name}' there.",
            };
        }

        _ledger.Forget(registry, agent.Path);
        return outcome with
        {
            Message = $"{pushed} and moved here to {path}. {ShellWord.Inline($"protostar agents pull {agent.Name!}")} installs the registry's '{agent.Name}' back at {agent.Path}.",
        };
    }

    // Where --as moves the file: <newName>.md in the same folder.
    private static string NewPath(DiscoveredAgent agent, string newName) => Path.Combine(Path.GetDirectoryName(agent.Path)!, newName + ".md");

    // Why --as cannot go ahead: it pushes exactly one local agent under a name that can also be a file name.
    private static string? AsProblem(IReadOnlyList<string> names, IReadOnlyList<DiscoveredAgent> selected, string newName)
    {
        if (names.Count != 1)
            return "--as pushes one agent under a new name: name exactly one agent.";
        if (selected.Count != 1)
            return $"'{names[0]}' matches {selected.Count} local agents (a personal and a project agent, or several harnesses). Narrow it with --personal-only, --harness or --project.";
        if (string.IsNullOrWhiteSpace(newName) || newName != newName.Trim() || newName.EndsWith('.') ||
            newName.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 || newName.Any(char.IsControl))
        {
            return $"'{newName}' cannot name an agent: it becomes the file name too, so it must not be blank, start or end with a space, end with '.', " +
                "or contain / \\ : * ? \" < > | or control characters.";
        }

        if (string.Equals(newName, selected[0].Name, StringComparison.Ordinal))
            return $"'{newName}' is already this agent's name. --as takes a different one.";
        return null;
    }

    // What already answers to newName in the scope of the agent being pushed, on this machine: another agent of that name,
    // or the file it would move to. Null when free.
    private static string? LocalHolder(DiscoveredAgent agent, string newName, IReadOnlyList<DiscoveredAgent> local)
    {
        if (local.FirstOrDefault(a => a.Path != agent.Path && a.Scope == agent.Scope && Root(a) == Root(agent) && string.Equals(a.Name, newName, StringComparison.Ordinal)) is { } other)
            return $"the {Describe(other.Scope)} agent at {other.Path} is called '{other.Name}'";
        var path = NewPath(agent, newName);
        return File.Exists(path) || Directory.Exists(path) ? $"{path} already exists" : null;
    }

    // The registry's agent names, live and removed, in the scope of the agent being pushed: its folder's project's (or none
    // when the folder has no project yet), or the personal ones.
    private async Task<RegistryNames> RegistryNamesAsync(Uri registry, string accessToken, DiscoveredAgent agent, CancellationToken cancellationToken)
    {
        Guid? projectId = null;
        if (ProjectOf(agent) is { } project)
        {
            var resolved = await _projects.ResolveProjectAsync(registry, accessToken, project.MachineId, project.Facts, cancellationToken);
            if (!resolved.Ok)
                return new RegistryNames(null, [], [], AgentPushRunResult.Fail(AgentPushRunFailure.ListFailed, resolved.Error, registry));
            if (resolved.Value!.ProjectId is not { } id)
                return new RegistryNames(null, [], [], null);
            projectId = id;
        }

        var list = await _api.ListAgentsAsync(registry, accessToken, cancellationToken);
        if (list.Agents is not { } agents)
            return new RegistryNames(projectId, [], [], AgentPushRunResult.Fail(AgentPushRunFailure.ListFailed, list.Error, registry));
        return new RegistryNames(projectId, agents.Where(a => a.ProjectId == projectId).ToList(), list.Removed.Where(r => r.ProjectId == projectId).ToList(), null);
    }

    // What answers to newName in the registry's scope: an agent, or a removed one whose copies may still be about. Null when free.
    private static string? RegistryHolder(string newName, RegistryNames names)
    {
        var where = names.ProjectId is null ? "personal agent" : "agent in this project";
        if (names.Agents.Any(a => string.Equals(a.Name, newName, StringComparison.Ordinal)))
            return $"the registry already has a {where} named '{newName}'";
        if (names.Removed.FirstOrDefault(r => string.Equals(r.Name, newName, StringComparison.Ordinal)) is { } removed)
        {
            var how = removed.RenamedTo is { } renamedTo ? $"renamed to '{renamedTo}'" : "deleted";
            return $"the registry had a {where} named '{newName}' ({how} at v{removed.LastVersion}), and copies of it may still be synced under that name";
        }

        return null;
    }

    // Why --as cannot use newName, with a free name to try instead: the first of newName-2, newName-3, ... that nothing here,
    // and nothing in the registry when it was asked, answers to.
    private static string Taken(string newName, string holder, DiscoveredAgent agent, IReadOnlyList<DiscoveredAgent> local, RegistryNames? names)
    {
        var suggestion = Enumerable.Range(2, 98).Select(n => $"{newName}-{n}")
            .FirstOrDefault(candidate => LocalHolder(agent, candidate, local) is null && (names is null || RegistryHolder(candidate, names) is null));
        var instead = suggestion is null ? "Choose another name." : $"Choose another name, such as '{suggestion}'.";
        return $"'{newName}' is already taken: {holder}. Nothing was pushed or changed. {instead}";
    }

    // The registry's agent names in one scope (a project, or personal when ProjectId is null), or the failure that stops the run.
    private sealed record RegistryNames(Guid? ProjectId, IReadOnlyList<RegistryAgent> Agents, IReadOnlyList<RegistryRemovedAgent> Removed, AgentPushRunResult? Failure);

    // Whether the registry agent this copy last synced as is still listed. A copy that never synced counts as present.
    // An agent of that name whose versions start after the copy's is a new agent that reused the name, not this one. One
    // a link moved to another project is followed there (MovedAgentLedger.FollowAsync).
    // The registry's answer about the copy, when it was asked, says so instead, and names where a link moved it.
    private async Task<bool> StillInRegistryAsync(
        Uri registry, string accessToken, DiscoveredAgent agent, IReadOnlyList<RegistryAgent> agents, SyncStateAnswer? answer, CancellationToken cancellationToken)
    {
        if (Synced(registry, agent) is not { } recorded)
            return true;

        if (answer is not null)
        {
            if (answer is { State: RegistrySyncState.MovedToProject, Current: { } moved } && recorded.ProjectId != moved.ProjectId)
                _ledger.Record(registry, agent.Path, recorded with { ProjectId = moved.ProjectId });
            return AgentSyncQuestions.StillThere(answer);
        }

        if (agents.Any(a => a.ProjectId == recorded.ProjectId && string.Equals(a.Name, recorded.Name, StringComparison.Ordinal) &&
                            !(recorded.Version >= 1 && recorded.Version < a.FirstVersion)))
            return true;

        foreach (var moved in agents.Where(a => a.ProjectId is not null && a.ProjectId != recorded.ProjectId && string.Equals(a.Name, recorded.Name, StringComparison.Ordinal)))
        {
            var followed = await MovedAgentLedger.FollowAsync(_api, _ledger, registry, accessToken, agent.Path, recorded, moved, agents, cancellationToken);
            if (followed?.ProjectId == moved.ProjectId)
                return true;
        }

        return false;
    }

    // Recognises each pending copy that no sync record vouches for but whose content is a version of an agent deleted or
    // renamed in its scope (UnsyncedAgentCopy). It is recorded as having synced that version, which is what it is, so every
    // later run treats it like any other copy of a removed agent; then it is reported rather than uploaded, or, with
    // --force, restored on purpose as a new agent. A project agent's folder is resolved only when a removed project agent of
    // its name carries hashes, so a never-synced copy of a new agent costs no extra request.
    private async Task MatchUnsyncedAsync(
        Uri registry, IReadOnlyList<DiscoveredAgent> selected, List<(int Index, byte[] Content, string Hash)> pending, AgentPushEntry?[] entries,
        HashSet<int> gone, RegistryAgentList list, Func<DiscoveredAgent, Task<ApiResult<RemoteProject>>> here, bool force,
        IReadOnlyDictionary<int, SyncStateAnswer> answers, CancellationToken cancellationToken)
    {
        foreach (var (index, _, hash) in pending.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var agent = selected[index];
            var inProject = agent.Scope == AgentScope.Project;
            if (Synced(registry, agent) is not null)
                continue;

            RegistryRemovedAgent removal;
            AgentLedgerEntry recorded;
            if (answers.TryGetValue(index, out var answer))
            {
                // The registry recognised the copy (or not); its scope is the folder's project the question named.
                if (answer is not { State: RegistrySyncState.CopyOfRemoved, CopyOfVersion: { } of })
                    continue;
                var scope = inProject ? (await here(agent)).Value?.ProjectId : null;
                removal = new RegistryRemovedAgent(agent.Name!, scope, answer.LastVersion ?? of, answer.RenamedTo);
                recorded = new AgentLedgerEntry(hash, of, removal.Name, removal.ProjectId);
            }
            else
            {
                if (!UnsyncedAgentCopy.Possible(list, agent.Name!, inProject))
                    continue;

                Guid? scope = null;
                if (inProject)
                {
                    var folder = await here(agent);
                    if (!folder.Ok || folder.Value!.ProjectId is not { } id)
                        continue;
                    scope = id;
                }

                if (UnsyncedAgentCopy.Recognise(list, agent.Name!, scope, hash) is not { Removal: var found, Recorded: var synced })
                    continue;
                (removal, recorded) = (found, synced);
            }

            _ledger.Record(registry, agent.Path, recorded);
            // What the registry answers for the copy now that it is recorded at that version: removed, and not edited since.
            _answers.Learned(registry, AgentSyncQuestions.Recorded(recorded, hash, inProject, recorded.ProjectId),
                new SyncStateAnswer(RegistrySyncState.Removed, Edited: false, LastVersion: removal.LastVersion, RenamedTo: removal.RenamedTo));
            if (force)
            {
                gone.Add(index);
                continue;
            }

            pending.RemoveAll(p => p.Index == index);
            entries[index] = new AgentPushEntry(agent, new AgentPushOutcome(AgentPushStatus.Removed, removal.LastVersion,
                UnsyncedAgentCopy.PushMessage(agent.Name!, removal, recorded.Version), removal.ProjectId, RenamedTo: removal.RenamedTo));
        }
    }

    // The registry's answer about the copy says it, when it was asked (AgentSyncQuestions.Removal).
    private RegistryRemovedAgent? Removal(Uri registry, DiscoveredAgent agent, RegistryAgentList list, SyncStateAnswer? answer) =>
        Synced(registry, agent) is not { } recorded ? null
        : answer is not null ? AgentSyncQuestions.Removal(answer, recorded.Name, recorded.ProjectId)
        : list.RemovalOf(recorded.Name, recorded.ProjectId, recorded.Version);

    // Asks the registry, in one request, about every copy in `settling` as AgentSyncQuestions describes it, and returns each
    // copy's answer as its sync record says it synced (a file renamed here: as the agent it synced as), or as never synced when
    // no record vouches for it. A project agent's folder is resolved first (once per folder); a copy whose folder cannot be
    // resolved is not asked about. Empty from a registry without sync-state, which is not asked anything.
    private async Task<IReadOnlyDictionary<int, SyncStateAnswer>> AskAsync(
        Uri registry, string accessToken, IReadOnlyList<DiscoveredAgent> selected, IEnumerable<(int Index, byte[] Content, string Hash)> settling,
        Func<DiscoveredAgent, Task<ApiResult<RemoteProject>>> here, CancellationToken cancellationToken)
    {
        if (!await _answers.DecidesAsync(registry, cancellationToken))
            return new Dictionary<int, SyncStateAnswer>();

        var copies = new List<(int Index, SyncStateQuestion Question)>();
        var questions = new List<SyncStateQuestion>();
        foreach (var (index, _, hash) in settling)
        {
            var agent = selected[index];
            var inProject = agent.Scope == AgentScope.Project;
            Guid? folder = null;
            if (inProject)
            {
                var resolved = await here(agent);
                if (!resolved.Ok)
                    continue;
                folder = resolved.Value!.ProjectId;
            }

            var recorded = _ledger.Get(registry, agent.Path);
            questions.AddRange(AgentSyncQuestions.AllFor(recorded, agent.Name!, hash, inProject, folder));
            var question = Synced(registry, agent) is { } synced ? AgentSyncQuestions.Recorded(synced, hash, inProject, folder)
                : recorded is not null && RenamedHere(recorded, agent) ? AgentSyncQuestions.Recorded(recorded, hash, inProject, folder)
                : AgentSyncQuestions.Unsynced(agent.Name!, hash, inProject, folder);
            if (question is not null)
                copies.Add((index, question));
        }

        var book = await _answers.AskAsync(registry, accessToken, questions, cancellationToken);
        var answers = new Dictionary<int, SyncStateAnswer>();
        foreach (var (index, question) in copies)
        {
            if (book?.Of(question) is { } answer)
                answers[index] = answer;
        }

        return answers;
    }

    // An edited copy of a removed agent: nothing is uploaded, and the refusal is recorded so the hook does not send it again.
    private AgentPushOutcome RefuseRemoved(Uri registry, DiscoveredAgent agent, string hash, RegistryRemovedAgent removal)
    {
        var recorded = Synced(registry, agent)!;
        _ledger.Record(registry, agent.Path, recorded.Refusing(hash, removal.LastVersion, asRemoved: true, renamedTo: removal.RenamedTo));
        return new AgentPushOutcome(AgentPushStatus.Removed, removal.LastVersion, RemovedMessage(agent.Name!, removal, edited: true), recorded.ProjectId, RenamedTo: removal.RenamedTo);
    }

    private const string Remembered = " Refused earlier; not sent again until it changes.";

    // A second file of a name already taken in its scope is never sent. The refusal is recorded like the registry's, so the hook
    // does not start a push for the file at every SessionEnd (cli#143). Once recorded, the outcome is marked remembered, by the
    // command too, since it is decided here without the registry: it is the same stuck copy, not news. The record holds until
    // the file changes or the other file stops holding the name. An identical copy is recorded too, though nothing is lost.
    private AgentPushOutcome Duplicate(
        Uri registry, DiscoveredAgent agent, AgentLedgerEntry? recorded, DiscoveredAgent first, string? firstHash, string hash)
    {
        var outcome = CompareWithFirst(first, firstHash, hash);
        if (recorded is { RefusedDuplicateOf: not null } && recorded.RefusedHash == hash)
            return outcome with { Message = outcome.Status == AgentPushStatus.Conflict ? outcome.Message + Remembered : outcome.Message, Remembered = true };
        _ledger.Record(registry, agent.Path, (recorded ?? new AgentLedgerEntry(string.Empty, 0, agent.Name!, null)).Refusing(hash, duplicateOf: first.Path));
        return outcome;
    }

    // A record of this very file synced as an agent of the same scope under another name: the name line was edited.
    private static bool RenamedHere(AgentLedgerEntry recorded, DiscoveredAgent agent) =>
        recorded.ContentHash.Length > 0 && recorded.ProjectId is not null == (agent.Scope == AgentScope.Project) &&
        !string.Equals(recorded.Name, agent.Name, StringComparison.Ordinal);

    // The command's answer for a file renamed by editing its name line, once it has the registry's list; null to push it. While
    // the agent it synced as is there it is refused, naming `agents rename`. When the registry already made that very rename
    // elsewhere, the copy is recorded under the new name and goes on like any other: unchanged, or pushed on its base when it
    // has other edits. When that agent is gone some other way there is nothing to rename: refused, or with --force backed up as
    // a new agent (its old record dropped, so it is sent with no base).
    private AgentPushOutcome? SettleRenamedHere(
        Uri registry, DiscoveredAgent agent, byte[] content, string hash, RegistryAgentList list, bool force, SyncStateAnswer? answer)
    {
        var recorded = _ledger.Get(registry, agent.Path)!;
        var name = agent.Name!;

        // The registry's answer about the agent the file synced as, when it was asked: removed or replaced, or still there.
        var removal = answer is not null ? AgentSyncQuestions.Removal(answer, recorded.Name, recorded.ProjectId) : list.RemovalOf(recorded.Name, recorded.ProjectId, recorded.Version);
        var stillThere = answer is not null
            ? answer.State is RegistrySyncState.UpToDate or RegistrySyncState.UpdateAvailable or RegistrySyncState.Edited or RegistrySyncState.Stale
            : list.Agents!.Any(a => a.ProjectId == recorded.ProjectId && string.Equals(a.Name, recorded.Name, StringComparison.Ordinal));
        if (removal is null && stillThere)
            return RefuseRenamedHere(registry, agent, recorded, hash, RenamedHereMessage(recorded.Name, name));

        if (removal?.RenamedTo == name)
        {
            var unedited = OnlyNameChanged(content, recorded);
            _ledger.Record(registry, agent.Path, new AgentLedgerEntry(unedited ? hash : recorded.ContentHash, recorded.Version, name, recorded.ProjectId));
            return unedited
                ? new AgentPushOutcome(AgentPushStatus.Unchanged, recorded.Version,
                    $"Already renamed from '{recorded.Name}' in the registry: recorded this copy under its new name.", recorded.ProjectId)
                : null;
        }

        if (force)
        {
            _ledger.Forget(registry, agent.Path);
            return null;
        }

        var how = removal is null ? "is no longer in the registry" : removal.RenamedTo is { } other ? $"was renamed to '{other}' in the registry" : "was deleted from the registry";
        return RefuseRenamedHere(registry, agent, recorded, hash,
            $"Its `name:` line now says '{name}', but it synced as '{recorded.Name}', which {how} since, so there is no agent to rename. Nothing was uploaded. " +
            $"Run {ShellWord.Inline($"protostar agents push {name} --force")} to back it up as a new agent named '{name}'.");
    }

    // Refuses a file renamed by editing its name line, and remembers it so the hook does not offer it again until it changes.
    // The record still names the agent it synced as, which is what `agents rename` looks for.
    private AgentPushOutcome RefuseRenamedHere(Uri registry, DiscoveredAgent agent, AgentLedgerEntry recorded, string hash, string message)
    {
        _ledger.Record(registry, agent.Path, recorded.Refusing(hash, asRename: true));
        return new AgentPushOutcome(AgentPushStatus.Refused, recorded.Version, message, recorded.ProjectId);
    }

    /// <summary>Why a file whose <c>name</c> line was edited from <paramref name="oldName"/> to <paramref name="newName"/> was not uploaded, and the ways on.</summary>
    internal static string RenamedHereMessage(string oldName, string newName) =>
        $"Its `name:` line now says '{newName}', but this file synced as '{oldName}': a rename made by editing the file. It was not uploaded as a new agent, " +
        $"which would leave '{oldName}' and '{newName}' in the registry at one path. Run {ShellWord.Inline($"protostar agents rename {oldName} {newName}")} to rename " +
        $"the agent there and here, keeping its history. To keep both instead, put the name back and run {ShellWord.Inline($"protostar agents push {oldName} --as {newName}")}.";

    /// <summary>True when <paramref name="content"/> is the content <paramref name="recorded"/> synced, apart from its <c>name</c> line.</summary>
    internal static bool OnlyNameChanged(byte[] content, AgentLedgerEntry recorded) =>
        Hash(AgentInstaller.Named(content, recorded.Name)) == recorded.ContentHash;

    // The agents a named run left out whose current content a refusal is still recorded for, so a run that settled the named
    // ones is not taken to mean every agent is backed up.
    private List<DiscoveredAgent> StillRefused(Uri registry, IEnumerable<DiscoveredAgent> others) =>
        others.Where(a => a.Name is not null && Hash(a) is { } hash && _ledger.Get(registry, a.Path) is { } recorded &&
                          recorded.RefusedHash == hash && recorded.DismissedHash != hash).ToList();

    private AgentLedgerEntry? Synced(Uri registry, DiscoveredAgent agent) =>
        _ledger.Get(registry, agent.Path) is { } recorded && Vouches(recorded, agent) ? recorded : null;

    // A record vouches for a copy's base only when it was synced as this agent: the same scope and the same name.
    private static bool Vouches(AgentLedgerEntry recorded, DiscoveredAgent agent) =>
        recorded.ProjectId is not null == (agent.Scope == AgentScope.Project) &&
        string.Equals(recorded.Name, agent.Name, StringComparison.Ordinal) && recorded.ContentHash.Length > 0;

    private SkillProject? ProjectOf(DiscoveredAgent agent) =>
        agent.Scope == AgentScope.Project ? new SkillProject(_machine.Get().Id, _facts.Resolve(agent.ProjectRoot!)) : null;

    private List<DiscoveredAgent> Discover(string? harnessId, string? harnessHome, string? projectStart, out AgentPushRunFailure failure)
    {
        failure = AgentPushRunFailure.None;
        IEnumerable<IHarness> harnesses = _catalog.All;
        if (harnessId is not null)
        {
            var harness = _catalog.ById(harnessId);
            failure = harness is null ? AgentPushRunFailure.UnknownHarness : harness is IAgentCapability ? AgentPushRunFailure.None : AgentPushRunFailure.Unsupported;
            if (failure != AgentPushRunFailure.None)
                return [];
            harnesses = [harness!];
        }

        return harnesses
            .Where(h => h is IAgentCapability)
            .SelectMany(h => h.TryLocate(harnessHome, out var location) ? ((IAgentCapability)h).DiscoverAgents(location, projectStart) : [])
            .OrderBy(a => a.Scope)
            .ThenBy(a => a.Name ?? a.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? Root(DiscoveredAgent agent) =>
        agent.ProjectRoot is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(agent.ProjectRoot));

    private static string? Hash(DiscoveredAgent agent)
    {
        try
        {
            return Hash(File.ReadAllBytes(agent.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The lowercase hex SHA-256 of an agent file: what the ledger keeps, and the registry's content hash ignoring case.</summary>
    internal static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static AgentPushOutcome CompareWithFirst(DiscoveredAgent first, string? firstHash, string hash)
    {
        var where = $"the {Describe(first.Scope)} agent at {first.Path}";
        if (firstHash == hash)
            return new AgentPushOutcome(AgentPushStatus.Skipped, null, $"Identical to {where}.");
        return new AgentPushOutcome(AgentPushStatus.Conflict, null,
            $"Differs from {where}, which has the same name. The registry holds one {Describe(first.Scope)} agent per name, so this copy was not backed up.");
    }

    internal static string Describe(AgentScope scope) => scope.ToString().ToLowerInvariant();

    private static string NoManifestMessage(DiscoveredAgent agent)
    {
        var missing = agent.Name is null ? "name" : "description";
        return $"{agent.RelativePath} has no '{missing}' in its front matter, so Claude Code does not load it and it was not backed up. " +
            $"Add '{missing}: ...' between the '---' lines at the top of the file.";
    }

    private static string Basis(int based) => based == 0 ? "last sync (it never synced a version)" : $"v{based}";

    internal static string StaleMessage(int based, int? current, bool syncedElsewhere = false) =>
        $"Changed here and in the registry: the registry has v{current}, but " + (based != 0
            ? $"this copy is based on v{based}."
            : syncedElsewhere
                ? "this copy last synced as another project's agent, not as this project's, so it is based on none of its versions."
                : "this copy is based on no registry version (it was never pushed from here).") +
        " Nothing was overwritten.";

    // Why a copy of a removed agent was not backed up, and the ways out.
    internal static string RemovedMessage(string name, RegistryRemovedAgent removal, bool edited)
    {
        var changed = edited ? "Changed here, but " : "";
        var kept = edited ? "Nothing was uploaded and your changes are kept here." : "It was not uploaded again.";
        if (removal.Replaced)
        {
            return $"{changed}'{name}' was deleted from the registry (at v{removal.LastVersion}) after this copy last synced, and a new agent named '{name}' " +
                $"has been created since. This copy is of the old one. {kept} Run {ShellWord.Inline($"protostar agents push {name} --force")} to replace the new one with it.";
        }

        var dismiss = $"{ShellWord.Inline($"protostar agents dismiss {name}")} to keep it here unsynced and stop being asked";
        if (removal.RenamedTo is not { } renamedTo)
        {
            return $"{changed}'{name}' was deleted from the registry (at v{removal.LastVersion}) after this copy last synced. {kept} " +
                $"Run {ShellWord.Inline($"protostar agents push {name} --force")} to restore it{(edited ? " with your changes" : "")}, remove this copy, or run {dismiss}.";
        }

        return $"{changed}'{name}' was renamed to '{renamedTo}' in the registry (at v{removal.LastVersion}) after this copy last synced. {kept} " +
            $"Run {ShellWord.Inline($"protostar agents push {name} --force")} to keep it as a separate agent named '{name}', remove this copy, or run {dismiss}.";
    }
}
