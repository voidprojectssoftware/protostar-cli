using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Agents;

/// <summary>Production <see cref="IAgentPullService"/>.</summary>
/// <remarks>
/// <para>
/// Copied from <see cref="Skills.SkillPullService"/> and cut to what a one-file agent needs. A local agent matches a registry agent of its
/// scope by exact <c>name</c>, Claude Code's identity for an agent, so there is no folder-name or letter-case collision to
/// guard against: two agents whose names differ only by case are two agents, in two files.
/// </para>
/// <para>
/// How a copy stands is the registry's answer (registry ADR 0007), asked once per run for every copy here with what this
/// machine knows of it: the version its ledger says it last synced, and the SHA-256 of its file. Unedited and older is
/// updated, anything that may be local work is kept. A failed request stops the run before anything is written; a copy the
/// registry gave no answer for, even when asked again, is <see cref="AgentSyncState.Unknown"/> and left as it is.
/// </para>
/// <para>
/// A registry agent not on this machine is installed at the path it was pushed from, relative to the agents folder; when
/// a file is already there it is not this agent (no local agent has its name), so that is a conflict, never written.
/// </para>
/// <para>
/// A project copy pulled while its folder was linked to another project, and left alone since, still compares with and
/// updates from that project's agent, as the registry says (<c>Target.Held</c>); an edited one is only here.
/// </para>
/// <para>
/// A local copy whose ledger record names an agent the registry has deleted or renamed since is
/// <see cref="AgentSyncState.RemovedInRegistry"/>. A pull renames an unedited copy of a renamed agent to follow it (its
/// <c>name</c> line only; the file stays where it is, which is where a fresh pull of the agent puts it too) and keeps every
/// other such copy. A full pull settles every removed copy; a pull of named agents follows only renames into those names.
/// </para>
/// <para>Everything that can stop the run is checked before anything is written.</para>
/// </remarks>
internal sealed class AgentPullService : IAgentPullService
{
    private readonly IHarnessCatalog _catalog;
    private readonly IAccessTokenProvider _tokens;
    private readonly IAgentApi _api;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IAgentLedger _ledger;
    private readonly IProjectFactsResolver _facts;
    private readonly IProjectApi _projects;
    private readonly IMachineIdentity _machine;
    private readonly ICheckoutBranches _branches;
    private readonly ISyncStateAnswers _answers;

    public AgentPullService(
        IHarnessCatalog catalog, IAccessTokenProvider tokens, IAgentApi api, IRegistryCapabilities capabilities, IAgentLedger ledger,
        IProjectFactsResolver facts, IProjectApi projects, IMachineIdentity machine, ICheckoutBranches branches, ISyncStateAnswers answers)
    {
        _answers = answers;
        _catalog = catalog;
        _tokens = tokens;
        _api = api;
        _capabilities = capabilities;
        _ledger = ledger;
        _facts = facts;
        _projects = projects;
        _machine = machine;
        _branches = branches;
    }

    /// <inheritdoc />
    public async Task<AgentRemoteResult> CompareAsync(AgentRemoteRequest request, CancellationToken cancellationToken)
    {
        var names = request.Names ?? [];
        if (VersionProblem(names, request.Version) is { } versionProblem)
            return AgentRemoteResult.Fail(AgentPullRunFailure.InvalidVersion, versionProblem);

        var context = await OpenAsync(request.HarnessId, request.HarnessHome, request.Registry, request.ProjectStart, cancellationToken);
        if (context.Failure != AgentPullRunFailure.None)
            return AgentRemoteResult.Fail(context.Failure, context.Detail, context.Registry);

        var selected = Select(context.Agents, names, out var missing);
        if (missing is not null)
            return AgentRemoteResult.Fail(AgentPullRunFailure.AgentNotFound, missing, context.Registry);

        var pinned = await PinAsync(context, selected, request.Version, cancellationToken);
        if (pinned.Error is { } pinError)
            return AgentRemoteResult.Fail(AgentPullRunFailure.VersionNotFound, pinError, context.Registry);

        var comparisons = new List<AgentComparison>();
        foreach (var target in context.Targets)
        {
            var matches = MatchAll(target, InScope(target, selected), out var leftovers);
            foreach (var match in matches)
                comparisons.Add(await CompareAsync(target, match, context, pinned.Of(match.Remote), cancellationToken));

            // Local agents no registry agent claims are listed only when every agent is. A copy of an agent deleted or renamed
            // since it synced says so, rather than looking like an agent that was never backed up.
            if (names.Count == 0)
            {
                foreach (var leftover in leftovers.Where(l => !ListedUnderRegistryName(context, target, matches, l)))
                {
                    comparisons.Add(RemovedCopyOf(context, target, leftover) is { } removed
                        ? new AgentComparison(target.Harness, leftover.Name!, AgentSyncState.RemovedInRegistry, null, leftover.Path, removed.Recorded.Version,
                            RemovalNote(removed, pulling: false), target.ProjectName)
                        : new AgentComparison(target.Harness, leftover.Name!, AgentSyncState.LocalOnly, null, leftover.Path, null,
                            NoLongerLinkedNote(context, target, leftover), target.ProjectName));
                }
            }

            if (target.Scope == AgentScope.Personal)
            {
                foreach (var remote in Elsewhere(context, selected))
                    comparisons.Add(new AgentComparison(target.Harness, remote.Name, AgentSyncState.OtherProject, remote, null, null, ElsewhereNote(target, context.Here, remote), remote.ProjectName));
            }
        }

        var ordered = comparisons
            .OrderBy(c => c.Harness.Id, StringComparer.Ordinal)
            .ThenBy(c => c.Project is not null)
            .ThenBy(c => c.Project, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new AgentRemoteResult(AgentPullRunFailure.None, null, context.Registry, ordered, request.Version);
    }

    /// <inheritdoc />
    public async Task<AgentPullRunResult> PullAsync(AgentPullRequest request, CancellationToken cancellationToken)
    {
        if (VersionProblem(request.Names, request.Version) is { } versionProblem)
            return AgentPullRunResult.Fail(AgentPullRunFailure.InvalidVersion, versionProblem);

        var context = await OpenAsync(request.HarnessId, request.HarnessHome, request.Registry, request.ProjectStart, cancellationToken);
        if (context.Failure != AgentPullRunFailure.None)
            return AgentPullRunResult.Fail(context.Failure, context.Detail, context.Registry);

        var registry = context.Registry!;
        var selected = Select(context.Agents, request.Names, out var missing);
        if (missing is not null)
            return AgentPullRunResult.Fail(AgentPullRunFailure.AgentNotFound, missing, registry);
        if (request.Cluster is { } cluster)
            selected = [.. selected.Where(a => cluster.Brings(ClusterItemKind.Agent, a.Name, a.ProjectId, a.Id))];
        if (request.Held.Count > 0)
            selected = [.. selected.Where(a => !request.Held.Contains((a.Name, a.ProjectId)))];

        var pinned = await PinAsync(context, selected, request.Version, cancellationToken);
        if (pinned.Error is { } pinError)
            return AgentPullRunResult.Fail(AgentPullRunFailure.VersionNotFound, pinError, registry);

        var entries = new List<AgentPullEntry>();
        var settled = new List<(Target Target, List<Match> Matches, bool Renamed)>();
        foreach (var each in context.Targets)
        {
            var target = each;
            var inScope = InScope(target, selected);
            var matches = MatchAll(target, inScope, out var leftovers);

            // Settle copies of agents removed from the registry: an unedited copy of a renamed agent follows the rename, so
            // the registry's agent then matches it under its new name; on a full pull anything else is kept and reported.
            var local = target.Local.ToList();
            foreach (var leftover in leftovers)
            {
                if (request.Cluster?.PassesOver(LocalItem.Of(leftover), target.ProjectId) == true || RemovedCopyOf(context, target, leftover) is not { } removed)
                    continue;
                var follows = removed.Removal.RenamedTo is { } newName && inScope.Any(r => string.Equals(r.Name, newName, StringComparison.Ordinal));
                if (request.Names.Count > 0 && !follows)
                    continue;
                var (entry, renamed) = SettleRemoved(target, removed, registry);
                entries.Add(entry);
                if (renamed is not null)
                    local[local.IndexOf(leftover)] = renamed;
            }

            var renamedAny = !local.SequenceEqual(target.Local);
            if (renamedAny)
            {
                target = target with { Local = local };
                matches = MatchAll(target, inScope, out _);
            }

            settled.Add((target, matches, renamedAny));
        }

        // A copy renamed above to follow a rename is not the copy the registry was asked about at the start: one follow-up
        // request, for every target at once, asks about it as it is now. A copy still unanswered after it is left as it is.
        context = await FollowUpAsync(context, [.. settled.Where(t => t.Renamed).Select(t => t.Target)], cancellationToken);

        foreach (var (target, matches, _) in settled)
        {
            foreach (var match in matches)
            {
                var version = pinned.Of(match.Remote);
                var comparison = await CompareAsync(target, match, context, version, cancellationToken);
                entries.Add(await PullOneAsync(target, comparison, registry, context.AccessToken!, request.Force, version?.Content, match.Remote.Version, cancellationToken));
            }

            if (target.Scope == AgentScope.Personal)
            {
                foreach (var remote in Elsewhere(context, selected))
                {
                    entries.Add(new AgentPullEntry(target.Harness, remote.Name, AgentPullStatus.OtherProject, remote.Version,
                        WouldGo(target, remote), ElsewhereNote(target, context.Here, remote), remote.ProjectName, InACheckout: InACheckout(registry, remote)));
                }
            }
        }

        entries = entries
            .OrderBy(e => e.Harness.Id, StringComparer.Ordinal)
            .ThenBy(e => e.Project is not null)
            .ThenBy(e => e.Project, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Said once, and only when the pull wrote into a checkout whose default branch could not be told.
        var unknown = context.Targets.Where(t => entries.Any(e => e.Path.StartsWith(t.AgentsDirectory, StringComparison.Ordinal) && e.Status is AgentPullStatus.Installed or AgentPullStatus.Updated or AgentPullStatus.FollowedRename))
            .Select(t => t.Branch?.Unknown("project agents")).OfType<string>().FirstOrDefault();
        return new AgentPullRunResult(AgentPullRunFailure.None, null, registry, entries, request.Version) { Warning = unknown };
    }

    /// <inheritdoc />
    public async Task<AgentPullRunResult> DismissAsync(AgentPullRequest request, CancellationToken cancellationToken)
    {
        var context = await OpenAsync(request.HarnessId, request.HarnessHome, request.Registry, request.ProjectStart, cancellationToken);
        if (context.Failure != AgentPullRunFailure.None)
            return AgentPullRunResult.Fail(context.Failure, context.Detail, context.Registry);

        var registry = context.Registry!;
        var entries = new List<AgentPullEntry>();
        foreach (var name in request.Names)
        {
            var found = false;
            foreach (var target in context.Targets)
            {
                MatchAll(target, InScope(target, context.Agents), out var leftovers);
                foreach (var leftover in leftovers.Where(l => string.Equals(l.Name, name, StringComparison.Ordinal)))
                {
                    if (RemovedCopyOf(context, target, leftover) is not { Hash: { } hash } removed)
                        continue;
                    found = true;
                    var dismissed = removed with { Recorded = removed.Recorded with { DismissedHash = hash } };
                    _ledger.Record(registry, leftover.Path, dismissed.Recorded);
                    entries.Add(new AgentPullEntry(target.Harness, leftover.Name!, AgentPullStatus.RemovedInRegistry, dismissed.Recorded.Version,
                        leftover.Path, RemovalNote(dismissed, pulling: true), target.ProjectName, Dismissed: true));
                }
            }

            if (!found)
                return AgentPullRunResult.Fail(AgentPullRunFailure.NothingToDismiss, name, registry);
        }

        return new AgentPullRunResult(AgentPullRunFailure.None, null, registry, entries);
    }

    // The record of a copy the registry says a link moved, pointed at the project it moved to and saved, when that is the
    // registry agent the copy matched here; otherwise the record unchanged. Only the registry decides that a link moved it.
    private AgentLedgerEntry FollowMove(Uri registry, string path, AgentLedgerEntry recorded, SyncStateAnswer answer, RegistryAgent remote)
    {
        if (answer is not { State: RegistrySyncState.MovedToProject, Current: { } moved } || moved.ProjectId != remote.ProjectId ||
            !string.Equals(moved.Name, remote.Name, StringComparison.Ordinal))
        {
            return recorded;
        }

        var followed = recorded with { ProjectId = moved.ProjectId };
        _ledger.Record(registry, path, followed);
        return followed;
    }

    private static string? VersionProblem(IReadOnlyList<string> names, int? version) => version switch
    {
        null => null,
        < 1 => $"--version takes a version number (1 or more), not {version}.",
        _ when names.Count != 1 => "--version picks a version of one agent: name exactly one agent.",
        _ => null,
    };

    // With --version, fetches that version of each selected agent this folder can pull, to compare and install in place of
    // the current one. Other projects' agents are only listed, so they are not fetched.
    private async Task<Pinned> PinAsync(Context context, IReadOnlyList<RegistryAgent> selected, int? version, CancellationToken cancellationToken)
    {
        var pinned = new Dictionary<RegistryAgent, PinnedVersion>();
        if (version is not { } wanted)
            return new Pinned(pinned, null);

        foreach (var remote in selected.Where(a => context.Targets.Any(t => Covers(t, a))))
        {
            var download = await _api.GetAgentContentAsync(context.Registry!, context.AccessToken!, remote.Name, remote.ProjectId, wanted, cancellationToken);
            if (download.Value is not { } content || content.Version != wanted)
                return new Pinned(pinned, download.Error ?? $"The registry did not send version {wanted} of '{remote.Name}'.");
            pinned[remote] = new PinnedVersion(remote with { Version = wanted, ContentHash = content.ContentHash, Path = content.Path }, content);
        }

        return new Pinned(pinned, null);
    }

    private async Task<AgentPullEntry> PullOneAsync(
        Target target, AgentComparison comparison, Uri registry, string accessToken, bool force, RemoteAgentContent? pinned, int currentVersion,
        CancellationToken cancellationToken)
    {
        var remote = comparison.Remote!;
        var harness = target.Harness;
        var project = comparison.Project;
        AgentPullEntry Entry(AgentPullStatus status, string path, string? message = null, int? version = null) =>
            new(harness, remote.Name, status, version ?? remote.Version, path, message, project);

        // A checkout off its default branch gets nothing written for its project agents, and has nothing to decide about them
        // either: what pull would write, or keep as a decision, waits for the default branch (cli#78).
        if (comparison.State != AgentSyncState.UpToDate && target.Branch?.Holds("project agents") is { } held)
            return Entry(AgentPullStatus.OffDefaultBranch, comparison.LocalPath ?? target.AgentsDirectory, held);

        switch (comparison.State)
        {
            case AgentSyncState.Unknown:
                return Entry(AgentPullStatus.Unknown, comparison.LocalPath!, comparison.Note);
            case AgentSyncState.Conflict:
                return Entry(AgentPullStatus.Conflict, comparison.LocalPath ?? target.AgentsDirectory, comparison.Note);
            case AgentSyncState.UpToDate:
                // Make sure the ledger knows, so the capture hook treats this copy as already backed up.
                RecordInstalled(registry, comparison.LocalPath!, remote);
                return Entry(AgentPullStatus.UpToDate, comparison.LocalPath!);
            case AgentSyncState.LocalChanges when !force:
                return Entry(AgentPullStatus.LocalChanges, comparison.LocalPath!);
            case AgentSyncState.ChangedBoth when !force:
                return Entry(AgentPullStatus.ChangedBoth, comparison.LocalPath!);
            case AgentSyncState.RemovedInRegistry when !force:
                return Entry(AgentPullStatus.RemovedInRegistry, comparison.LocalPath!, comparison.Note);
        }

        var content = pinned;
        if (content is null)
        {
            var download = await _api.GetAgentContentAsync(registry, accessToken, remote.Name, remote.ProjectId, null, cancellationToken);
            if (download.Value is not { } fetched)
                return Entry(AgentPullStatus.Failed, comparison.LocalPath ?? target.AgentsDirectory, download.Error);
            content = fetched;
        }

        var path = comparison.LocalPath ?? AgentInstaller.PathFor(target.AgentsDirectory, content.Path);
        if (path is null)
            return Entry(AgentPullStatus.Failed, target.AgentsDirectory, $"The registry's path for '{remote.Name}', '{content.Path}', cannot be written here.", content.Version);
        if (comparison.LocalPath is null && Occupied(path))
            return Entry(AgentPullStatus.Conflict, path, OccupiedNote(path), content.Version);

        byte[] written;
        try
        {
            written = AgentInstaller.Install(target.AgentsDirectory, path, content, remote.Name);
        }
        catch (Exception ex) when (ex is AgentInstallException or IOException or UnauthorizedAccessException)
        {
            return Entry(AgentPullStatus.Failed, path, ex.Message, content.Version);
        }

        _ledger.Record(registry, path, new AgentLedgerEntry(AgentPushService.Hash(written), content.Version, remote.Name, remote.ProjectId, PulledAt: DateTimeOffset.UtcNow));

        var note = comparison.State switch
        {
            AgentSyncState.LocalChanges or AgentSyncState.ChangedBoth => "Local changes were overwritten (--force).",
            AgentSyncState.RemovedInRegistry => "The copy of the earlier, deleted agent of this name was overwritten (--force).",
            _ => null,
        };
        if (content.Version < currentVersion)
        {
            note = (note is null ? "" : note + " ") +
                $"A plain `protostar agents pull` would replace it with the current version; {ShellWord.Inline($"protostar agents push {remote.Name} --force")} makes it current.";
        }

        return Entry(comparison.LocalPath is null ? AgentPullStatus.Installed : AgentPullStatus.Updated, path, note, content.Version);
    }

    private async Task<AgentComparison> CompareAsync(Target target, Match match, Context context, PinnedVersion? pinned, CancellationToken cancellationToken)
    {
        var registry = context.Registry!;
        var (current, installed) = match;
        var remote = pinned?.Agent ?? current;
        var harness = target.Harness;
        var held = target.Held.Contains(current);
        var project = held ? current.ProjectName : target.ProjectName;

        if (installed is null)
        {
            if (remote.Path is not { } relative)
                return new AgentComparison(harness, remote.Name, AgentSyncState.NotInstalled, remote, null, null, Project: project);
            if (AgentInstaller.PathFor(target.AgentsDirectory, relative) is not { } path)
                return new AgentComparison(harness, remote.Name, AgentSyncState.Conflict, remote, null, null, $"The registry's path '{relative}' cannot be written here.", project);
            if (!Occupied(path))
                return new AgentComparison(harness, remote.Name, AgentSyncState.NotInstalled, remote, null, null, Project: project);

            // The file there may be this agent under another name: an unedited copy from before a rename, which a pull renames
            // to follow before it compares, or a copy renamed here by editing its name line, which only `agents rename` settles.
            return OtherwiseNamed(context, target, path, current) switch
            {
                { Removed: { } renamed } => new AgentComparison(harness, remote.Name, AgentSyncState.UpdateAvailable, remote, path, renamed.Recorded.Version,
                    $"The copy here is named '{renamed.Local.Name}'; `protostar agents pull` renames it to match.", project),
                { Local: var here } => new AgentComparison(harness, remote.Name, AgentSyncState.Conflict, remote, path, null,
                    $"The copy here was renamed to '{here.Name}' by editing its `name:` line. Run {ShellWord.Inline($"protostar agents rename {current.Name} {here.Name!}")} " +
                    "to rename the agent in the registry to match, keeping its history.", project),
                null => new AgentComparison(harness, remote.Name, AgentSyncState.Conflict, remote, path, null, OccupiedNote(path), project),
            };
        }

        // A record only speaks for the registry agent it was synced as: the same name and the same project. A record of the
        // same agent under the project a link moved it out of follows it first.
        var inProject = target.Scope == AgentScope.Project;
        var copyHash = HashOrNull(installed.Path);
        var recorded = _ledger.Get(registry, installed.Path);
        var asked = context.Book is { } book && copyHash is not null && recorded is { ContentHash.Length: > 0 }
            ? book.Of(AgentSyncQuestions.Recorded(recorded, copyHash, inProject, target.ProjectId))
            : null;
        if (asked is not null)
            recorded = FollowMove(registry, installed.Path, recorded!, asked, current);
        if (recorded is not null && (!string.Equals(recorded.Name, current.Name, StringComparison.Ordinal) || recorded.ProjectId != current.ProjectId))
            recorded = null;

        // Unreadable means it cannot be shown to be safe to overwrite.
        if (copyHash is not { } hash)
            return new AgentComparison(harness, installed.Name!, AgentSyncState.LocalChanges, remote, installed.Path, recorded?.Version, Project: project);

        // The registry's answer about this copy against this agent: as the version its record names, or as never synced. A copy
        // a pull renamed to follow a rename in this run was asked about in the follow-up round; one the registry still gave no
        // answer for is left as it is, never guessed.
        var answer = context.Book?.Of(AgentSyncQuestions.For(current.Name, current.ProjectId, recorded?.Version ?? 0, hash, inProject, target.ProjectId));
        if (answer is null)
            return new AgentComparison(harness, installed.Name!, AgentSyncState.Unknown, remote, installed.Path, recorded?.Version, UnknownNote(context), project);
        var state = AgentSyncQuestions.State(answer);
        if (pinned is not null)
        {
            // Against an earlier version: already there, or safe to replace only when nothing here is unsaved work.
            var matchesPinned = string.Equals(hash, pinned.Agent.ContentHash, StringComparison.OrdinalIgnoreCase) ||
                recorded is not null && recorded.ContentHash == hash && recorded.Version == pinned.Agent.Version;
            state = matchesPinned ? AgentSyncState.UpToDate
                : state is AgentSyncState.UpToDate or AgentSyncState.UpdateAvailable ? AgentSyncState.UpdateAvailable
                : state;
        }

        var note = state == AgentSyncState.RemovedInRegistry
            ? $"This copy is of an earlier agent named '{current.Name}' (synced at v{recorded!.Version}), deleted from the registry since; the registry's " +
              $"'{current.Name}' is a new agent that took the name. Run {ShellWord.Inline($"protostar agents pull {current.Name} --force")} to replace this copy with it, or " +
              $"{ShellWord.Inline($"protostar agents push {current.Name} --as NEW-NAME")} to keep this copy as a separate agent."
            : held ? AgentLeftBehindNotes.StillNote(current.ProjectName)
            : null;
        return new AgentComparison(harness, installed.Name!, state, remote, installed.Path, recorded?.Version, note, project);
    }

    // The removal behind a local copy no registry agent claims: the ledger says it synced as a registry agent of this
    // target's scope, and the registry says that agent was deleted or renamed after the version the copy synced.
    // A copy the ledger has no record of is matched by content instead (UnsyncedAgentCopy).
    private RemovedCopy? RemovedCopyOf(Context context, Target target, DiscoveredAgent local)
    {
        if (context.Book is not { } book)
            return null;
        if (_ledger.Get(context.Registry!, local.Path) is not { } recorded)
            return UnsyncedCopyOf(book, target, local);
        if (recorded.ProjectId is null != (target.Scope == AgentScope.Personal))
            return null;

        // The registry says whether the copy is of a removed agent; a copy it gave no answer for (unreadable, or a record that
        // only remembers a refusal) is not shown to be.
        var hash = HashOrNull(local.Path);
        if (hash is null || recorded.ContentHash.Length == 0 ||
            book.Of(AgentSyncQuestions.Recorded(recorded, hash, target.Scope == AgentScope.Project, target.ProjectId)) is not { } answer ||
            AgentSyncQuestions.Removal(answer, recorded.Name, recorded.ProjectId) is not { } removal)
        {
            return null;
        }

        // The registry says whether the copy differs from the version it synced; it cannot for a tombstone from before it kept
        // version hashes, and then this machine's record of what it synced (ledger bookkeeping, not a rule) does.
        return new RemovedCopy(local, recorded, removal, answer.Edited ?? hash != recorded.ContentHash) { Hash = hash };
    }

    // The local file at `current`'s registry path when it is `current` under another name: an unedited copy from before a
    // rename in the registry (Removed set), or a copy whose record names `current` but whose name line was edited here (cli#143).
    // Null when the file there is something else.
    private (DiscoveredAgent Local, RemovedCopy? Removed)? OtherwiseNamed(Context context, Target target, string path, RegistryAgent current)
    {
        if (target.Local.FirstOrDefault(l => SamePath(l.Path, path)) is not { } local)
            return null;
        if (RemovedCopyOf(context, target, local) is { Edited: false, Dismissed: false } removed && removed.Removal.RenamedTo == current.Name)
            return (local, removed);
        if (_ledger.Get(context.Registry!, local.Path) is { ContentHash.Length: > 0 } recorded && recorded.ProjectId == current.ProjectId &&
            string.Equals(recorded.Name, current.Name, StringComparison.Ordinal) && !string.Equals(local.Name, current.Name, StringComparison.Ordinal))
            return (local, null);
        return null;
    }

    // Whether a local agent no registry agent claimed by name is already listed under a registry agent it is, by OtherwiseNamed,
    // so `agents list` shows the file once.
    private bool ListedUnderRegistryName(Context context, Target target, IReadOnlyList<Match> matches, DiscoveredAgent leftover) =>
        matches.Any(m => m.Installed is null && m.Remote.Path is { } relative && AgentInstaller.PathFor(target.AgentsDirectory, relative) is { } path &&
                         SamePath(path, leftover.Path) && OtherwiseNamed(context, target, path, m.Remote) is not null);

    // A copy the ledger has no record of (a restored backup, dotfiles, a lost sync history) whose content is a version of an
    // agent deleted or renamed in this target's scope: a copy of that agent, unedited since that version (cli#141). The
    // record it would have had is returned, not written; following a rename, or a dismiss, records it.
    private static RemovedCopy? UnsyncedCopyOf(SyncStateBook book, Target target, DiscoveredAgent local)
    {
        var inProject = target.Scope == AgentScope.Project;
        if (inProject && target.ProjectId is null || HashOrNull(local.Path) is not { } hash)
            return null;

        // The registry recognised the copy by its content, or did not.
        if (book.Of(AgentSyncQuestions.Unsynced(local.Name!, hash, inProject, target.ProjectId)) is not
            { State: RegistrySyncState.CopyOfRemoved, CopyOfVersion: { } of } answer)
        {
            return null;
        }

        var removal = new RegistryRemovedAgent(local.Name!, inProject ? target.ProjectId : null, answer.LastVersion ?? of, answer.RenamedTo);
        var recorded = new AgentLedgerEntry(hash, of, removal.Name, removal.ProjectId);
        return new RemovedCopy(local, recorded, removal, Edited: false, Unsynced: true) { Hash = hash };
    }

    // Follows a rename for an unedited copy by setting its name line, and returns the copy under its new name; reports anything
    // else as kept. The file is not moved: the registry keeps the path it was pushed from, so this machine and a fresh pull
    // elsewhere agree on where the agent lives. Never deletes a local file.
    private (AgentPullEntry Entry, DiscoveredAgent? Renamed) SettleRemoved(Target target, RemovedCopy removed, Uri registry)
    {
        var (local, recorded, removal, edited, _) = removed;
        AgentPullEntry Kept(string note) =>
            new(target.Harness, local.Name!, AgentPullStatus.RemovedInRegistry, recorded.Version, local.Path, note, target.ProjectName, removed.Dismissed);

        // A copy in a checkout off its default branch is neither renamed nor a decision until the default branch (cli#78).
        if (!removed.Dismissed && target.Branch?.Holds("project agents") is { } held)
            return (new AgentPullEntry(target.Harness, local.Name!, AgentPullStatus.OffDefaultBranch, recorded.Version, local.Path, held, target.ProjectName), null);

        if (removal.RenamedTo is not { } newName || edited || removed.Dismissed)
            return (Kept(RemovalNote(removed, pulling: true)), null);

        if (target.Local.Any(l => string.Equals(l.Name, newName, StringComparison.Ordinal)))
        {
            return (Kept($"Renamed to '{newName}' in the registry (at v{removal.LastVersion}), but an agent named '{newName}' is already here, so this copy was left as it is. " +
                "It has no changes of its own since it last synced: remove it if you no longer need it."), null);
        }

        byte[] renamed;
        try
        {
            renamed = AgentInstaller.Named(File.ReadAllBytes(local.Path), newName);
            AgentInstaller.Write(local.Path, renamed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (Kept($"Renamed to '{newName}' in the registry (at v{removal.LastVersion}), but this copy could not be renamed to match: {ex.Message}"), null);
        }

        // Still the version it last synced, now under the new name, so the registry's agent of that name matches it as an
        // unedited copy: up to date, or an update available.
        _ledger.Record(registry, local.Path, recorded with { Name = newName, ContentHash = AgentPushService.Hash(renamed) });
        return (new AgentPullEntry(target.Harness, local.Name!, AgentPullStatus.FollowedRename, recorded.Version, local.Path,
                $"Renamed here to '{newName}' (its name line; the file stays where it is), following the rename in the registry.", target.ProjectName),
            local with { Name = newName });
    }

    /// <summary>What happened to a removed agent this copy came from, and the ways out, as remote and pull say it.</summary>
    private static string RemovalNote(RemovedCopy removed, bool pulling)
    {
        var (local, recorded, removal, edited, unsynced) = removed;
        var how = removal.RenamedTo is { } renamed ? $"renamed to '{renamed}'" : "deleted";
        if (removed.Dismissed)
        {
            return $"{char.ToUpperInvariant(how[0])}{how[1..]} in the registry (at v{removal.LastVersion}). Dismissed: kept here as it is, unsynced, " +
                $"and never uploaded{(removal.RenamedTo is null ? "" : " or renamed")}. Delete the file when you no longer want it, or run " +
                $"{ShellWord.Inline($"protostar agents push {local.Name!} --force")} to back it up as a separate agent named '{local.Name}'.";
        }

        var since = unsynced ? $". This copy has no sync record here, but it is identical to v{recorded.Version}" : " after this copy last synced";
        var dismiss = $"{ShellWord.Inline($"protostar agents dismiss {local.Name!}")} keeps it here unsynced and stops asking";
        if (removal.RenamedTo is not { } newName)
        {
            var why = edited ? "This copy has changes made here and is kept" : "This copy is kept";
            return $"Deleted from the registry (at v{removal.LastVersion}){since}. {why}: remove it if you no longer want it, " +
                $"run {ShellWord.Inline($"protostar agents push {local.Name!} --force")} to restore it, or {dismiss}.";
        }

        if (!edited)
        {
            return $"Renamed to '{newName}' in the registry (at v{removal.LastVersion}){(unsynced ? since : "")}. " +
                "`protostar agents pull` renames this copy to match.";
        }

        return $"Renamed to '{newName}' in the registry (at v{removal.LastVersion}), but this copy has changes made here, so it " +
            (pulling ? "was not renamed" : "will not be renamed") +
            $". Move them into '{newName}', run {ShellWord.Inline($"protostar agents push {local.Name!} --force")} to keep this as a separate agent named '{local.Name}', or {dismiss}.";
    }

    private static string? HashOrNull(string path)
    {
        try
        {
            return AgentPushService.Hash(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool Occupied(string path) => File.Exists(path) || Directory.Exists(path);

    private static string OccupiedNote(string path) =>
        $"'{path}' already exists and is not this agent (no agent here has its name), so it was left alone. Move or rename it, then pull again.";

    // Why a local copy no registry agent here claims, recorded under another project, is this folder's project's now, as the
    // registry's answer about it says (its left-behind fate); null for any other copy that is only here.
    private string? NoLongerLinkedNote(Context context, Target target, DiscoveredAgent local)
    {
        if (target.Scope != AgentScope.Project || _ledger.Get(context.Registry!, local.Path) is not { } recorded ||
            !AgentLeftBehindNotes.NamesOtherProject(recorded, target.ProjectId))
        {
            return null;
        }

        var fate = HashOrNull(local.Path) is { } hash
            ? context.Book?.Of(AgentSyncQuestions.Recorded(recorded, hash, inProject: true, target.ProjectId))?.LeftBehind
            : null;
        var from = context.Agents.FirstOrDefault(a => a.ProjectId == recorded.ProjectId && string.Equals(a.Name, recorded.Name, StringComparison.Ordinal))?.ProjectName;
        return AgentLeftBehindNotes.WhyNotStill(recorded, from, fate) + ". `protostar agents push` backs it up there.";
    }

    // What a comparison the registry gave no answer for says: it was asked, and asked again, and is left as it is.
    private static string UnknownNote(Context context) =>
        "The registry gave no answer about how this copy stands" + (context.FollowUpError is { } error ? $" (asking again failed: {error.TrimEnd('.')})" : "") +
        ", so it was left as it is. Run the command again to ask again.";

    // The registry agents a target compares with: personal agents for a personal target; for a project target, this folder's
    // project's agents and the other projects' agents its copies still belong to (Target.Held).
    private static List<RegistryAgent> InScope(Target target, IReadOnlyList<RegistryAgent> agents) => agents.Where(a => Covers(target, a)).ToList();

    private static bool Covers(Target target, RegistryAgent agent) =>
        target.Scope == AgentScope.Personal
            ? agent.ProjectId is null
            : (target.ProjectId is { } id && agent.ProjectId == id) || target.Held.Contains(agent);

    // Project agents no project target here covers (another project's, as a rule): listed, never written. A run for personal
    // agents only (no project folder, as setup and --personal-only) leaves project agents out altogether.
    private static IEnumerable<RegistryAgent> Elsewhere(Context context, IReadOnlyList<RegistryAgent> agents) =>
        context.Here is null ? [] : agents.Where(a => a.ProjectId is not null && !context.Targets.Any(t => t.Scope == AgentScope.Project && Covers(t, a)));

    // Whether a checkout on this machine holds this version of another project's agent, unedited, as for skills
    // (SkillPullService.InACheckout): then a sync run elsewhere left nothing of it out.
    private bool InACheckout(Uri registry, RegistryAgent remote) =>
        _ledger.Entries(registry).Any(e =>
            e.Value.ProjectId == remote.ProjectId && e.Value.Version == remote.Version &&
            string.Equals(e.Value.Name, remote.Name, StringComparison.OrdinalIgnoreCase) && Unedited(e.Key, e.Value.ContentHash));

    private static bool Unedited(string file, string recorded)
    {
        try
        {
            return File.Exists(file) && AgentPushService.Hash(File.ReadAllBytes(file)) == recorded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string WouldGo(Target target, RegistryAgent remote) =>
        Path.Combine(target.Capability.ProjectAgentsDirectory($"<checkout of {remote.ProjectName}>"), remote.Path ?? $"{remote.Name}.md");

    private static string ElsewhereNote(Target target, Here? here, RegistryAgent remote)
    {
        var whose = $"Belongs to project {remote.ProjectName}";
        var go = $"pull it from a checkout of that project, which installs it into {WouldGo(target, remote)}";
        if (here?.Problem is { } problem)
            return $"{whose}; could not tell which project this folder is in ({problem}), so {go}.";
        if (here?.ProjectId is { } id && id == remote.ProjectId)
            return $"{whose}, this folder's, but this folder's project agents folder is the personal agents folder, so it is not pulled here; {go}.";
        return $"{whose}, not this folder's; {go}.";
    }

    private void RecordInstalled(Uri registry, string path, RegistryAgent remote)
    {
        if (HashOrNull(path) is not { } hash)
            return;
        // Already the registry's copy, so nothing came down now; when it came down earlier, that stays recorded.
        var recorded = _ledger.Get(registry, path);
        var entry = new AgentLedgerEntry(hash, remote.Version, remote.Name, remote.ProjectId, PulledAt: recorded?.ContentHash == hash ? recorded.PulledAt : null);
        if (recorded != entry)
            _ledger.Record(registry, path, entry);
    }

    // The registry agents the request names: each name matches exactly when it can, otherwise ignoring case.
    private static IReadOnlyList<RegistryAgent> Select(IReadOnlyList<RegistryAgent> agents, IReadOnlyList<string> names, out string? missing)
    {
        missing = null;
        if (names.Count == 0)
            return agents;

        var selected = new List<RegistryAgent>();
        foreach (var name in names)
        {
            var found = agents.Where(a => string.Equals(a.Name, name, StringComparison.Ordinal)).ToList();
            if (found.Count == 0)
                found = agents.Where(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 0)
            {
                missing = name;
                return [];
            }

            selected.AddRange(found.Where(f => !selected.Contains(f)));
        }

        return selected;
    }

    // Pairs each of `remotes` with the local agent of the target's scope that has its exact name, if any. When two local
    // files share a name the first (path order) is the agent, as for push. `leftovers` are local agents no remote claimed.
    private static List<Match> MatchAll(Target target, IReadOnlyList<RegistryAgent> remotes, out List<DiscoveredAgent> leftovers)
    {
        var local = new List<DiscoveredAgent>();
        foreach (var agent in target.Local)
        {
            if (!local.Any(l => string.Equals(l.Name, agent.Name, StringComparison.Ordinal)))
                local.Add(agent);
        }

        var matches = remotes.Select(r => new Match(r, local.FirstOrDefault(l => string.Equals(l.Name, r.Name, StringComparison.Ordinal)))).ToList();
        leftovers = local.Where(l => !matches.Any(m => m.Installed == l)).ToList();
        return matches;
    }

    // Resolves the registry, the harnesses, the session, the registry's agent list, and which project the folder is in:
    // every check that can stop a run before it touches anything.
    private async Task<Context> OpenAsync(string? harnessId, string? harnessHome, string? registryOption, string? projectStart, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException ex)
        {
            return Context.Fail(AgentPullRunFailure.InvalidRegistry, ex.Message, null);
        }

        var targets = new List<Target>();
        if (harnessId is not null)
        {
            var harness = _catalog.ById(harnessId);
            if (harness is null)
                return Context.Fail(AgentPullRunFailure.UnknownHarness, harnessId, registry);
            if (harness is not IAgentCapability)
                return Context.Fail(AgentPullRunFailure.Unsupported, harnessId, registry);
            AddPersonalTarget(harness, harnessHome, targets);
        }
        else
        {
            foreach (var harness in _catalog.All.Where(h => h is IAgentCapability))
                AddPersonalTarget(harness, harnessHome, targets);
        }

        if (targets.Count == 0)
            return Context.Fail(AgentPullRunFailure.NoHarness, harnessId, registry);

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
        {
            var failure = lookup.State switch
            {
                SessionState.None => AgentPullRunFailure.NotLoggedIn,
                SessionState.RegistryUnreachable => AgentPullRunFailure.RegistryUnreachable,
                _ => AgentPullRunFailure.SessionExpired,
            };
            return Context.Fail(failure, lookup.Problem, registry);
        }

        var check = projectStart is null
            ? await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Agents, RegistryCapability.AgentContent)
            : await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Agents, RegistryCapability.AgentContent, RegistryCapability.Projects);
        if (!check.Ok)
        {
            var failure = check.Failure == RegistryCheckFailure.Unreachable ? AgentPullRunFailure.RegistryUnreachable
                : check.Missing is not null ? AgentPullRunFailure.RegistryTooOld
                : AgentPullRunFailure.Incompatible;
            return Context.Fail(failure, check.Detail, registry);
        }

        var list = await _api.ListAgentsAsync(registry, session.AccessToken, cancellationToken);
        if (list.Agents is not { } agents)
            return Context.Fail(AgentPullRunFailure.ListFailed, list.Error, registry);

        Here? here = null;
        if (projectStart is not null)
        {
            here = await ResolveHereAsync(registry, session.AccessToken, projectStart, cancellationToken);
            if (here.Root is { } root)
            {
                var branch = _branches.Of(root);
                foreach (var personal in targets.ToList())
                    AddProjectTarget(personal, here, root, targets, branch);
            }
        }

        // One request for every copy here: the registry alone decides how each stands (ADR 0007). Without its answers nothing
        // can be decided, so the run stops here, before anything is written.
        var asked = await _answers.AskAsync(registry, session.AccessToken, targets.SelectMany(t => Questions(registry, t)), cancellationToken);
        if (asked.Book is not { } book)
            return Context.Fail(AgentPullRunFailure.SyncStateFailed, asked.Error, registry);
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i].Scope == AgentScope.Project)
                targets[i] = targets[i] with { Held = Held(targets[i].Local, here!.ProjectId, registry, agents, book) };
        }

        return new Context(AgentPullRunFailure.None, null, registry, targets, agents, session.AccessToken, here) { Book = book };
    }

    // The one follow-up round: asks about the copies in `renamed` as they are now (a pull renamed them earlier in this run, so
    // the first request described them as they were). Every target's copies go in one request, and it is never repeated. When
    // it fails, the copies it asked about stay unanswered, and are reported as unknown and left as they are.
    private async Task<Context> FollowUpAsync(Context context, IReadOnlyList<Target> renamed, CancellationToken cancellationToken)
    {
        if (renamed.Count == 0)
            return context;
        var asked = await _answers.AskAsync(context.Registry!, context.AccessToken!, renamed.SelectMany(t => Questions(context.Registry!, t)), cancellationToken);
        return asked.Book is { } book ? context with { Book = book } : context with { FollowUpError = asked.Error };
    }

    // What the registry is asked about each copy in a target, so every lookup below finds its answer (AgentSyncQuestions).
    private IEnumerable<SyncStateQuestion> Questions(Uri registry, Target target) =>
        target.Local.SelectMany(l => HashOrNull(l.Path) is { } hash
            ? AgentSyncQuestions.AllFor(_ledger.Get(registry, l.Path), l.Name!, hash, target.Scope == AgentScope.Project, target.ProjectId)
            : []);

    // Which project the folder is in, and the checkout root its project agents live under: the repo top level of this
    // checkout (so a worktree is its own root), or the folder itself outside git. The same resolution project skills use.
    private async Task<Here> ResolveHereAsync(Uri registry, string accessToken, string projectStart, CancellationToken cancellationToken)
    {
        var facts = _facts.Resolve(Path.GetFullPath(projectStart));
        var root = facts.IsGit ? facts.TopLevel ?? facts.Directory : facts.Directory;
        var resolved = await _projects.ResolveProjectAsync(registry, accessToken, _machine.Get().Id, facts, cancellationToken);
        return resolved.Ok
            ? new Here(resolved.Value!.ProjectId, resolved.Value.Name, root, null)
            : new Here(null, null, null, resolved.Error);
    }

    private static void AddPersonalTarget(IHarness harness, string? harnessHome, List<Target> targets)
    {
        if (harness is IAgentCapability capability && harness.TryLocate(harnessHome, out var location))
        {
            var local = capability.DiscoverAgents(location, projectStart: null).Where(a => a.Name is not null).ToList();
            targets.Add(new Target(harness, capability, location, capability.GlobalAgentsDirectory(location), AgentScope.Personal, null, null, local));
        }
    }

    // The folder's project agents in one harness. Discovery walks up to the nearest project config, which may be above the
    // checkout (a fresh clone has none of its own yet), so only agents found under this root count. A root whose project
    // agents folder is the personal one (the home folder) is not a project.
    private static void AddProjectTarget(Target personal, Here here, string root, List<Target> targets, CheckoutBranch branch)
    {
        var directory = personal.Capability.ProjectAgentsDirectory(root);
        if (SamePath(directory, personal.AgentsDirectory))
            return;

        var local = personal.Capability.DiscoverAgents(personal.Location, root)
            .Where(a => a.Scope == AgentScope.Project && a.Name is not null && a.ProjectRoot is { } r && SamePath(r, root))
            .ToList();
        targets.Add(personal with
        {
            AgentsDirectory = directory, Scope = AgentScope.Project, ProjectId = here.ProjectId, ProjectName = here.Name, Local = local, Branch = branch,
        });
    }

    // The other projects' agents that copies among `local`, in a folder of project `folderProject`, still belong to: those
    // pulled while the folder was linked elsewhere and left alone since. Reads only copies whose record names another
    // project; the registry says which (its answer's left-behind fate).
    private List<RegistryAgent> Held(IReadOnlyList<DiscoveredAgent> local, Guid? folderProject, Uri registry, IReadOnlyList<RegistryAgent> agents, SyncStateBook book) =>
        local
            .Select(l => (Copy: l, Recorded: _ledger.Get(registry, l.Path)))
            .Where(c => AgentLeftBehindNotes.NamesOtherProject(c.Recorded, folderProject))
            .Select(c => HashOrNull(c.Copy.Path) is { } hash &&
                         book.Of(AgentSyncQuestions.Recorded(c.Recorded!, hash, inProject: true, folderProject)) is { LeftBehind: LeftBehindFate.StillLinked, Current: { } owner }
                ? agents.FirstOrDefault(a => a.ProjectId == owner.ProjectId && string.Equals(a.Name, owner.Name, StringComparison.Ordinal))
                : null)
            .OfType<RegistryAgent>()
            .Distinct()
            .ToList();

    private static bool SamePath(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // The versions fetched for --version, by the registry agent (current version) they stand in for, or why one could not be.
    private sealed record Pinned(IReadOnlyDictionary<RegistryAgent, PinnedVersion> Versions, string? Error)
    {
        public PinnedVersion? Of(RegistryAgent remote) => Versions.GetValueOrDefault(remote);
    }

    // One fetched version: the registry agent as it was at that version, and its file.
    private sealed record PinnedVersion(RegistryAgent Agent, RemoteAgentContent Content);

    // A registry agent and the local copy of its name in the target's scope, if any.
    private sealed record Match(RegistryAgent Remote, DiscoveredAgent? Installed);

    // Where agents of one scope are compared and installed in one harness. A project target's ProjectId is null when the
    // folder has no project in the registry yet.
    private sealed record Target(
        IHarness Harness, IAgentCapability Capability, HarnessLocation Location, string AgentsDirectory, AgentScope Scope, Guid? ProjectId, string? ProjectName,
        IReadOnlyList<DiscoveredAgent> Local)
    {
        /// <summary>For a project target, the other projects' agents its copies still belong to, as the registry says.</summary>
        public IReadOnlyList<RegistryAgent> Held { get; init; } = [];

        /// <summary>For a project target, where its checkout stands against the default branch; <c>null</c> for a personal target.</summary>
        public CheckoutBranch? Branch { get; init; }
    }

    // The project the command's folder is in. Root is null when the registry could not say; Problem says why.
    private sealed record Here(Guid? ProjectId, string? Name, string? Root, string? Problem);

    private sealed record Context(
        AgentPullRunFailure Failure, string? Detail, Uri? Registry, IReadOnlyList<Target> Targets, IReadOnlyList<RegistryAgent> Agents, string? AccessToken,
        Here? Here = null)
    {
        /// <summary>The registry's answers about this machine's copies; <c>null</c> only on a failed context.</summary>
        public SyncStateBook? Book { get; init; }

        /// <summary>Why the follow-up round (<see cref="FollowUpAsync"/>) got no answers; <c>null</c> when it was not needed or answered.</summary>
        public string? FollowUpError { get; init; }

        public static Context Fail(AgentPullRunFailure failure, string? detail, Uri? registry) => new(failure, detail, registry, [], [], null);
    }

    // A local copy of an agent the registry deleted or renamed since the copy synced, and whether it was edited here since.
    // Unsynced: the ledger had no record of the copy; it was recognised by content as Recorded's version. Hash: the copy's
    // content now, null when unreadable.
    private sealed record RemovedCopy(DiscoveredAgent Local, AgentLedgerEntry Recorded, RegistryRemovedAgent Removal, bool Edited, bool Unsynced = false)
    {
        public string? Hash { get; init; }

        /// <summary>The user chose to keep this copy, as it is now, here unsynced (<c>protostar agents dismiss</c>).</summary>
        public bool Dismissed => Hash is not null && Recorded.DismissedHash == Hash;
    }
}
