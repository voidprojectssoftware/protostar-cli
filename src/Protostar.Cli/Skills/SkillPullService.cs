using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Skills;

/// <summary>
/// Production <see cref="ISkillPullService"/>: harnesses from <see cref="IHarnessCatalog"/>, the session
/// from <see cref="IAccessTokenProvider"/>, the registry through <see cref="IRegistryApi"/>, and sync
/// history from <see cref="ISkillLedger"/>.
/// </summary>
/// <remarks>
/// <para>
/// A local skill matches a registry skill by exact name first, then ignoring case. How the copy stands against it is the
/// registry's answer (registry ADR 0007): asked once per run, for every copy here, with what this machine knows of each (the
/// version its ledger says it last synced, and its content hash). Up to date, an update available (unedited since an earlier
/// version), edited here (protected), or changed on both sides (<see cref="SkillSyncState.ChangedBoth"/>: protected the same
/// way, and shown so the user can choose which to keep). A failed request stops the run before anything is written; a copy
/// the registry gave no answer for, even when asked again, is <see cref="SkillSyncState.Unknown"/> and left as it is.
/// </para>
/// <para>
/// <c>--version N</c> compares with, and pulls, version N of one named skill instead of its current version, so
/// work lost to an overwrite can be recovered. Every rule above still holds: only a copy that is unedited since
/// it last synced (or already equals version N) is replaced without <c>--force</c>.
/// </para>
/// <para>
/// Two cases are conflicts that are never written, even with <c>--force</c>. A registry skill with no local
/// match whose folder name is already taken (by a skill with another name, a folder with no SKILL.md, or
/// the same name in another case) would overwrite something that is not this skill. Two registry skills
/// whose names differ only by case would share one folder, so neither is pulled rather than guessing.
/// </para>
/// <para>
/// Each registry skill is matched only within its own scope. Global skills pair with each harness's global
/// skills. Project skills pair with the project skills of the folder the command runs in, and only when the
/// registry resolves that folder (through <see cref="IProjectFactsResolver"/>, the resolver session backups
/// use, and <c>POST /v1/projects/resolve</c>, which changes nothing) to the skill's project. The folder's
/// project skills live under the repo top level of this checkout, not its main worktree, so a worktree pulls
/// into itself. Every other project's skill is reported as <see cref="SkillSyncState.OtherProject"/> and
/// never written, so a pull only ever writes into the repo the current folder is in.
/// </para>
/// <para>
/// A local copy no registry skill claims, whose ledger record says it synced as a skill the registry has since deleted
/// or renamed (the list's removed names, registry#58), is <see cref="SkillSyncState.RemovedInRegistry"/>. A full pull
/// renames an unedited copy of a renamed skill to follow it (<see cref="SkillPullStatus.FollowedRename"/>) and keeps
/// every other such copy; it never deletes local files.
/// </para>
/// <para>
/// Everything that can stop the run (bad URL, unknown harness, no session, unreachable or incompatible
/// registry, unknown skill name) is checked before anything is written.
/// </para>
/// </remarks>
internal sealed class SkillPullService : ISkillPullService
{
    private readonly IHarnessCatalog _catalog;
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryApi _registry;
    private readonly IRegistryCapabilities _capabilities;
    private readonly ISkillLedger _ledger;
    private readonly IProjectFactsResolver _facts;
    private readonly IProjectApi _projects;
    private readonly IMachineIdentity _machine;
    private readonly ICheckoutBranches _branches;
    private readonly ISyncStateAnswers _answers;

    public SkillPullService(
        IHarnessCatalog catalog,
        IAccessTokenProvider tokens,
        IRegistryApi registry,
        IRegistryCapabilities capabilities,
        ISkillLedger ledger,
        IProjectFactsResolver facts,
        IProjectApi projects,
        IMachineIdentity machine,
        ICheckoutBranches branches,
        ISyncStateAnswers answers)
    {
        _catalog = catalog;
        _tokens = tokens;
        _registry = registry;
        _capabilities = capabilities;
        _ledger = ledger;
        _facts = facts;
        _projects = projects;
        _machine = machine;
        _branches = branches;
        _answers = answers;
    }

    /// <inheritdoc />
    public async Task<SkillRemoteResult> CompareAsync(SkillRemoteRequest request, CancellationToken cancellationToken)
    {
        var names = request.Names ?? [];
        if (VersionProblem(names, request.Version) is { } versionProblem)
            return SkillRemoteResult.Fail(SkillPullRunFailure.InvalidVersion, versionProblem);

        var context = await OpenAsync(request.HarnessId, request.HarnessHome, request.Registry, request.ProjectStart, cancellationToken);
        if (context.Failure != SkillPullRunFailure.None)
            return SkillRemoteResult.Fail(context.Failure, context.Detail, context.Registry);

        var selected = Select(context.Skills, names, out var missing);
        if (missing is not null)
            return SkillRemoteResult.Fail(SkillPullRunFailure.SkillNotFound, missing, context.Registry);

        var pinned = await PinAsync(context, selected, request.Version, cancellationToken);
        if (pinned.Error is { } pinError)
            return SkillRemoteResult.Fail(SkillPullRunFailure.VersionNotFound, pinError, context.Registry);

        var comparisons = new List<SkillComparison>();
        foreach (var target in context.Targets)
        {
            var inScope = InScope(target, context.Skills);
            var matches = MatchAll(target, InScope(target, selected), inScope, out var leftovers);
            foreach (var match in matches)
                comparisons.Add(await CompareAsync(target, match, context, pinned.Of(match.Remote), cancellationToken));

            // Local skills no registry skill claims are only listed when every skill is. A copy of a skill the registry
            // deleted or renamed since it synced says so, rather than looking like a skill that was never backed up.
            if (names.Count == 0)
            {
                foreach (var leftover in leftovers)
                {
                    comparisons.Add(RemovedCopyOf(context, target, leftover) is { } removed
                        ? new SkillComparison(target.Harness, leftover.Name, SkillSyncState.RemovedInRegistry, null, leftover.Path, removed.Recorded.Version,
                            RemovalNote(removed, pulling: false), target.ProjectName)
                        : new SkillComparison(target.Harness, leftover.Name, SkillSyncState.LocalOnly, null, leftover.Path, null,
                            NoLongerLinkedNote(context, target, leftover), target.ProjectName));
                }
            }

            if (target.Scope == SkillScope.Global)
            {
                foreach (var remote in Elsewhere(context, selected))
                    comparisons.Add(new SkillComparison(target.Harness, remote.Name, SkillSyncState.OtherProject, remote, null, null, ElsewhereNote(target, context.Here, remote), remote.ProjectName));
            }
        }

        var ordered = comparisons
            .OrderBy(c => c.Harness.Id, StringComparer.Ordinal)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Project is not null)
            .ThenBy(c => c.Project, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new SkillRemoteResult(SkillPullRunFailure.None, null, context.Registry, ordered, request.Version);
    }

    /// <inheritdoc />
    public async Task<SkillPullRunResult> PullAsync(SkillPullRequest request, CancellationToken cancellationToken)
    {
        if (VersionProblem(request.Names, request.Version) is { } versionProblem)
            return SkillPullRunResult.Fail(SkillPullRunFailure.InvalidVersion, versionProblem);

        var context = await OpenAsync(request.HarnessId, request.HarnessHome, request.Registry, request.ProjectStart, cancellationToken);
        if (context.Failure != SkillPullRunFailure.None)
            return SkillPullRunResult.Fail(context.Failure, context.Detail, context.Registry);

        var registry = context.Registry!;
        var selected = Select(context.Skills, request.Names, out var missing);
        if (missing is not null)
            return SkillPullRunResult.Fail(SkillPullRunFailure.SkillNotFound, missing, registry);
        if (request.Cluster is { } cluster)
            selected = [.. selected.Where(s => cluster.Brings(ClusterItemKind.Skill, s.Name, s.ProjectId, s.Id))];
        if (request.Held.Count > 0)
            selected = [.. selected.Where(s => !request.Held.Contains((s.Name, s.ProjectId)))];

        var pinned = await PinAsync(context, selected, request.Version, cancellationToken);
        if (pinned.Error is { } pinError)
            return SkillPullRunResult.Fail(SkillPullRunFailure.VersionNotFound, pinError, registry);

        var entries = new List<SkillPullEntry>();
        var settled = new List<(Target Target, List<Match> Matches, bool Renamed)>();
        foreach (var each in context.Targets)
        {
            var target = each;
            var matches = MatchAll(target, InScope(target, selected), InScope(target, context.Skills), out var leftovers);

            // A full pull also settles copies of skills removed from the registry: an unedited copy of a renamed skill
            // follows the rename, so the registry's skill then matches it under its new name; anything else is kept and
            // reported. Local files are never deleted.
            if (request.Names.Count == 0)
            {
                var local = target.Local.ToList();
                foreach (var leftover in leftovers)
                {
                    if (request.Cluster?.PassesOver(LocalItem.Of(leftover), target.ProjectId) == true || RemovedCopyOf(context, target, leftover) is not { } removed)
                        continue;
                    var (entry, renamed) = SettleRemoved(target, removed, registry);
                    entries.Add(entry);
                    if (renamed is not null)
                        local[local.IndexOf(leftover)] = renamed;
                }

                if (!local.SequenceEqual(target.Local))
                {
                    target = target with { Local = local };
                    matches = MatchAll(target, InScope(target, selected), InScope(target, context.Skills), out _);
                    settled.Add((target, matches, true));
                    continue;
                }
            }

            settled.Add((target, matches, false));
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

            if (target.Scope == SkillScope.Global)
            {
                foreach (var remote in Elsewhere(context, selected))
                {
                    entries.Add(new SkillPullEntry(target.Harness, remote.Name, SkillPullStatus.OtherProject, remote.Version,
                        WouldGo(target, remote), ElsewhereNote(target, context.Here, remote), remote.ProjectName, InACheckout: InACheckout(registry, remote)));
                }
            }
        }

        entries = entries
            .OrderBy(e => e.Harness.Id, StringComparer.Ordinal)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Project is not null)
            .ThenBy(e => e.Project, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Said once, and only when the pull wrote into a checkout whose default branch could not be told.
        var unknown = context.Targets.Where(t => entries.Any(e => e.Path.StartsWith(t.SkillsDirectory, StringComparison.Ordinal) && e.Status is SkillPullStatus.Installed or SkillPullStatus.Updated or SkillPullStatus.FollowedRename))
            .Select(t => t.Branch?.Unknown("project skills")).OfType<string>().FirstOrDefault();
        return new SkillPullRunResult(SkillPullRunFailure.None, null, registry, entries, request.Version) { Warning = unknown };
    }

    /// <inheritdoc />
    public async Task<SkillPullRunResult> DismissAsync(SkillPullRequest request, CancellationToken cancellationToken)
    {
        var context = await OpenAsync(request.HarnessId, request.HarnessHome, request.Registry, request.ProjectStart, cancellationToken);
        if (context.Failure != SkillPullRunFailure.None)
            return SkillPullRunResult.Fail(context.Failure, context.Detail, context.Registry);

        var registry = context.Registry!;
        var entries = new List<SkillPullEntry>();
        foreach (var name in request.Names)
        {
            var found = false;
            foreach (var target in context.Targets)
            {
                var all = InScope(target, context.Skills);
                MatchAll(target, all, all, out var leftovers);
                foreach (var leftover in leftovers.Where(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    if (RemovedCopyOf(context, target, leftover) is not { Hash: { } hash } removed)
                        continue;
                    found = true;
                    var dismissed = removed with { Recorded = removed.Recorded with { DismissedHash = hash } };
                    _ledger.Record(registry, leftover.Path, dismissed.Recorded);
                    entries.Add(new SkillPullEntry(target.Harness, leftover.Name, SkillPullStatus.RemovedInRegistry, dismissed.Recorded.Version ?? 0,
                        leftover.Path, RemovalNote(dismissed, pulling: true), target.ProjectName, Dismissed: true));
                }
            }

            if (!found)
                return SkillPullRunResult.Fail(SkillPullRunFailure.NothingToDismiss, name, registry);
        }

        return new SkillPullRunResult(SkillPullRunFailure.None, null, registry, entries);
    }

    // Why --version cannot be used as asked: it picks one version of one skill.
    private static string? VersionProblem(IReadOnlyList<string> names, int? version) => version switch
    {
        null => null,
        < 1 => $"--version takes a version number (1 or more), not {version}.",
        _ when names.Count != 1 => "--version picks a version of one skill: name exactly one skill.",
        _ => null,
    };

    // With --version, fetches that version of each selected skill this folder can pull (global skills, and this
    // folder's project's), so it can be compared and installed in place of the current version. Other projects'
    // skills are only listed, so they are not fetched.
    private async Task<Pinned> PinAsync(Context context, IReadOnlyList<RegistrySkill> selected, int? version, CancellationToken cancellationToken)
    {
        var pinned = new Dictionary<RegistrySkill, PinnedVersion>();
        if (version is not { } wanted)
            return new Pinned(pinned, null);

        foreach (var remote in selected.Where(s => s.ProjectId is null || context.Targets.Any(t => t.Scope == SkillScope.Project && Covers(t, s))))
        {
            var download = await _registry.GetSkillFilesAsync(context.Registry!, context.AccessToken!, remote.Name, remote.ProjectId, wanted, cancellationToken);
            if (download.Content is not { } content || content.Version != wanted)
                return new Pinned(pinned, download.Error ?? $"The registry did not send version {wanted} of '{remote.Name}'.");
            pinned[remote] = new PinnedVersion(remote with { Version = wanted, ContentHash = content.ContentHash }, content);
        }

        return new Pinned(pinned, null);
    }

    private async Task<SkillPullEntry> PullOneAsync(
        Target target,
        SkillComparison comparison,
        Uri registry,
        string accessToken,
        bool force,
        RegistrySkillContent? pinned,
        int currentVersion,
        CancellationToken cancellationToken)
    {
        var remote = comparison.Remote!;
        var harness = target.Harness;
        var project = comparison.Project;

        // A checkout off its default branch gets nothing written for its project skills, and has nothing to decide about them
        // either: what pull would write, or keep as a decision, waits for the default branch (cli#78).
        if (comparison.State != SkillSyncState.UpToDate && target.Branch?.Holds("project skills") is { } held)
            return new SkillPullEntry(harness, remote.Name, SkillPullStatus.OffDefaultBranch, remote.Version, comparison.LocalPath ?? Path.Combine(target.SkillsDirectory, remote.Name), held, project);

        if (comparison.State == SkillSyncState.Unknown)
            return new SkillPullEntry(harness, remote.Name, SkillPullStatus.Unknown, remote.Version, comparison.LocalPath!, comparison.Note, project);

        if (comparison.State == SkillSyncState.Conflict)
        {
            return new SkillPullEntry(harness, remote.Name, SkillPullStatus.Conflict, remote.Version,
                comparison.LocalPath ?? target.SkillsDirectory, comparison.Note, project);
        }

        if (comparison.State == SkillSyncState.UpToDate)
        {
            // Make sure the ledger knows, so the capture hook treats this copy as already backed up.
            RecordInstalled(registry, comparison.LocalPath!, remote);
            return new SkillPullEntry(harness, remote.Name, SkillPullStatus.UpToDate, remote.Version, comparison.LocalPath!, null, project);
        }

        if (comparison.State == SkillSyncState.LocalChanges && !force)
            return new SkillPullEntry(harness, remote.Name, SkillPullStatus.LocalChanges, remote.Version, comparison.LocalPath!, null, project);

        if (comparison.State == SkillSyncState.ChangedBoth && !force)
            return new SkillPullEntry(harness, remote.Name, SkillPullStatus.ChangedBoth, remote.Version, comparison.LocalPath!, null, project);

        if (comparison.State == SkillSyncState.RemovedInRegistry && !force)
            return new SkillPullEntry(harness, remote.Name, SkillPullStatus.RemovedInRegistry, remote.Version, comparison.LocalPath!, comparison.Note, project);

        string path;
        if (comparison.LocalPath is { } existing)
        {
            path = existing;
        }
        else if (SkillInstaller.IsSafeDirectoryName(remote.Name))
        {
            path = Path.Combine(target.SkillsDirectory, remote.Name);
        }
        else
        {
            return new SkillPullEntry(harness, remote.Name, SkillPullStatus.Failed, remote.Version, target.SkillsDirectory,
                $"'{remote.Name}' cannot be used as a folder name on this machine.", project);
        }

        var download = pinned is null
            ? await _registry.GetSkillFilesAsync(registry, accessToken, remote.Name, remote.ProjectId, null, cancellationToken)
            : new RegistrySkillDownload(pinned, null);
        if (download.Content is not { } content)
            return new SkillPullEntry(harness, remote.Name, SkillPullStatus.Failed, remote.Version, path, download.Error, project);

        IReadOnlyList<SkillUploadFile> written;
        try
        {
            written = SkillInstaller.Install(path, content);
        }
        catch (Exception ex) when (ex is SkillInstallException or IOException or UnauthorizedAccessException)
        {
            return new SkillPullEntry(harness, remote.Name, SkillPullStatus.Failed, content.Version, path, ex.Message, project);
        }

        _ledger.Record(registry, path, new SkillLedgerEntry(SkillFileReader.Hash(written), content.Version, remote.Name, remote.ProjectId, PulledAt: DateTimeOffset.UtcNow));

        var status = comparison.LocalPath is null ? SkillPullStatus.Installed : SkillPullStatus.Updated;
        var note = comparison.State switch
        {
            SkillSyncState.LocalChanges or SkillSyncState.ChangedBoth => "Local changes were overwritten (--force).",
            SkillSyncState.RemovedInRegistry => "The copy of the earlier, deleted skill of this name was overwritten (--force).",
            _ => null,
        };
        if (content.Version < currentVersion)
        {
            // Recorded as synced at the pinned version: honest, and it makes a later `push --force` a deliberate replace.
            note = (note is null ? "" : note + " ") +
                $"A plain `protostar skills pull` would replace it with the current version; {ShellWord.Inline($"protostar skills push {remote.Name} --force")} makes it current.";
        }
        return new SkillPullEntry(harness, remote.Name, status, content.Version, path, note, project);
    }

    // The removal behind a local copy no registry skill claims: the ledger says it synced as a registry skill of this
    // target's scope, and the registry says that skill was deleted or renamed after the version the copy synced. A copy
    // the ledger has no record of is matched by content instead (UnsyncedCopyOf).
    private RemovedCopy? RemovedCopyOf(Context context, Target target, DiscoveredSkill local)
    {
        if (context.Book is not { } book)
            return null;
        if (_ledger.Get(context.Registry!, local.Path) is not { } recorded)
            return UnsyncedCopyOf(book, target, local);
        if (recorded.ProjectId is null != (target.Scope == SkillScope.Global))
            return null;

        // The registry says whether the copy is of a removed skill; a copy it gave no answer for (unreadable) is not shown to be.
        if (RegistryHashOrNull(local.Path) is not { } registryHash ||
            book.Of(SkillSyncQuestions.Recorded(recorded, local.Name, registryHash, target.Scope == SkillScope.Project, target.ProjectId)) is not { } answer ||
            SkillSyncQuestions.Removal(answer, recorded.Name ?? local.Name, recorded.ProjectId) is not { } removal)
        {
            return null;
        }

        string? hash;
        try
        {
            hash = SkillFileReader.Hash(SkillFileReader.Read(local.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            hash = null;
        }

        // The registry says whether the copy differs from the version it synced; it cannot for a tombstone from before it kept
        // version hashes, and then this machine's record of what it synced (ledger bookkeeping, not a rule) does.
        return new RemovedCopy(local, recorded, removal, answer.Edited ?? hash != recorded.ContentHash) { Hash = hash };
    }

    // A copy the ledger has no record of (a restored backup, dotfiles, a lost sync history) whose content is a version of a
    // skill deleted or renamed in this target's scope: a copy of that skill, unedited since that version (cli#128). The
    // record it would have had is returned, not written; following a rename records it under the new name.
    private static RemovedCopy? UnsyncedCopyOf(SyncStateBook book, Target target, DiscoveredSkill local)
    {
        IReadOnlyList<SkillUploadFile> files;
        try
        {
            files = SkillFileReader.Read(local.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var scope = target.Scope == SkillScope.Global ? null : target.ProjectId;
        if (target.Scope == SkillScope.Project && scope is null)
            return null;
        var registryHash = SkillFileReader.RegistryHash(files);
        if (book.Of(SkillSyncQuestions.Unsynced(local.Name, registryHash, target.Scope == SkillScope.Project, target.ProjectId)) is not
            { State: RegistrySyncState.CopyOfRemoved, CopyOfVersion: { } version } answer)
        {
            return null;
        }

        var removal = new RegistryRemovedSkill(local.Name, scope, answer.LastVersion ?? version, answer.RenamedTo);
        var recorded = new SkillLedgerEntry(SkillFileReader.Hash(files), version, removal.Name, removal.ProjectId);
        return new RemovedCopy(local, recorded, removal, Edited: false, Unsynced: true) { Hash = recorded.ContentHash };
    }

    // Follows a rename for an unedited copy (its SKILL.md name and its folder, as `skills rename` does on the machine that
    // ran it) and returns the copy under its new name; reports anything else as kept. Never deletes a local file.
    private (SkillPullEntry Entry, DiscoveredSkill? Renamed) SettleRemoved(Target target, RemovedCopy removed, Uri registry)
    {
        var (local, recorded, removal, edited, _) = removed;
        var version = recorded.Version ?? 0;
        SkillPullEntry Kept(string note) =>
            new(target.Harness, local.Name, SkillPullStatus.RemovedInRegistry, version, local.Path, note, target.ProjectName, removed.Dismissed);

        // A copy in a checkout off its default branch is neither renamed nor a decision until the default branch (cli#78).
        if (!removed.Dismissed && target.Branch?.Holds("project skills") is { } held)
            return (new SkillPullEntry(target.Harness, local.Name, SkillPullStatus.OffDefaultBranch, version, local.Path, held, target.ProjectName), null);

        if (removal.RenamedTo is not { } newName || edited || removed.Dismissed)
            return (Kept(RemovalNote(removed, pulling: true)), null);

        if (target.Local.Any(l => string.Equals(l.Name, newName, StringComparison.OrdinalIgnoreCase)) || OccupiedFolder(target.SkillsDirectory, newName) is not null)
        {
            return (Kept($"Renamed to '{newName}' in the registry (at v{removal.LastVersion}), but '{newName}' is already here, so this copy was left as it is. " +
                "It has no changes of its own since it last synced: remove it if you no longer need it."), null);
        }

        var (path, _, note) = SkillChangeService.RenameCopy(local.Path, removal.Name, newName);
        if (path != local.Path)
            _ledger.Forget(registry, local.Path);
        string hash;
        try
        {
            hash = SkillFileReader.Hash(SkillFileReader.Read(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            hash = recorded.ContentHash;
        }

        // Still the version it last synced, now under the new name, so the registry's skill of that name matches it as
        // an unedited copy: up to date, or an update available.
        _ledger.Record(registry, path, recorded with { Name = newName, ContentHash = hash });
        var message = $"Renamed here to '{newName}' at {path}, following the rename in the registry.";
        return (new SkillPullEntry(target.Harness, local.Name, SkillPullStatus.FollowedRename, version, path,
                note is null ? message : $"{message} Note: {note}.", target.ProjectName),
            local with { Name = newName, Path = path });
    }

    /// <summary>What happened to a removed skill this copy came from, and the ways out, as remote and pull say it.</summary>
    private static string RemovalNote(RemovedCopy removed, bool pulling)
    {
        var (local, recorded, removal, edited, unsynced) = removed;
        var how = removal.RenamedTo is { } renamed ? $"renamed to '{renamed}'" : "deleted";
        if (removed.Dismissed)
        {
            return $"{char.ToUpperInvariant(how[0])}{how[1..]} in the registry (at v{removal.LastVersion}). Dismissed: kept here as it is, unsynced, " +
                $"and never uploaded{(removal.RenamedTo is null ? "" : " or renamed")}. Delete the folder when you no longer want it, or run " +
                $"{ShellWord.Inline($"protostar skills push {local.Name} --force")} to back it up as a separate skill named '{local.Name}'.";
        }

        var since = unsynced ? $". This copy has no sync record here, but it is identical to v{recorded.Version}" : " after this copy last synced";
        var dismiss = $"{ShellWord.Inline($"protostar skills dismiss {local.Name}")} keeps it here unsynced and stops asking";
        if (removal.RenamedTo is not { } newName)
        {
            var why = edited ? "This copy has changes made here and is kept" : "This copy is kept";
            return $"Deleted from the registry (at v{removal.LastVersion}){since}. {why}: remove it if you no longer want it, " +
                $"run {ShellWord.Inline($"protostar skills push {local.Name} --force")} to restore it, or {dismiss}.";
        }

        if (!edited)
        {
            return $"Renamed to '{newName}' in the registry (at v{removal.LastVersion}){(unsynced ? since : "")}. " +
                "`protostar skills pull` renames this copy to match.";
        }
        // The exact steps, since no command can merge two edited copies: the new name's folder sits beside this one.
        var newPath = Path.Combine(Path.GetDirectoryName(local.Path) ?? "", newName);
        return $"Renamed to '{newName}' in the registry (at v{removal.LastVersion}), but this copy has changes made here, so it " +
            (pulling ? "was not renamed" : "will not be renamed") +
            $". To move your changes into '{newName}': {ShellWord.Inline($"protostar skills pull {newName}")} installs it beside this copy, " +
            $"{ShellWord.Inline($"diff -r {local.Path} {newPath}")} shows your changes (the `name:` line differs on purpose), " +
            $"copy them across, run {ShellWord.Inline($"protostar skills push {newName}")}, then delete {local.Path}. " +
            $"Or run {ShellWord.Inline($"protostar skills push {local.Name} --force")} to keep this as a separate skill named '{local.Name}', or {dismiss}.";
    }

    // Why a local copy no registry skill here claims, recorded under another project, is this folder's project's now, as the
    // registry's answer about it says (its left-behind fate); null for any other copy that is only here.
    private string? NoLongerLinkedNote(Context context, Target target, DiscoveredSkill local)
    {
        if (target.Scope != SkillScope.Project || _ledger.Get(context.Registry!, local.Path) is not { } recorded ||
            !SkillLeftBehindNotes.NamesOtherProject(recorded, target.ProjectId))
        {
            return null;
        }

        var fate = Answer(context.Book, recorded, local, target.ProjectId)?.LeftBehind;
        var from = context.Skills.FirstOrDefault(s => s.ProjectId == recorded.ProjectId && string.Equals(s.Name, recorded.Name, StringComparison.Ordinal))?.ProjectName;
        return SkillLeftBehindNotes.WhyNotStill(recorded, from, fate) + ". `protostar skills push` backs it up there.";
    }

    private static string? RegistryHashOrNull(string path)
    {
        try
        {
            return SkillFileReader.RegistryHash(SkillFileReader.Read(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The registry skills a target compares with: global skills for a global target; for a project target, this folder's
    // project's skills and the other projects' skills its copies still belong to (Target.Held).
    private static List<RegistrySkill> InScope(Target target, IReadOnlyList<RegistrySkill> skills) =>
        skills.Where(s => Covers(target, s)).ToList();

    private static bool Covers(Target target, RegistrySkill skill) =>
        target.Scope == SkillScope.Global
            ? skill.ProjectId is null
            : (target.ProjectId is { } id && skill.ProjectId == id) || target.Held.Contains(skill);

    // Project skills no project target here covers (another project's, as a rule): listed, never written.
    private static IEnumerable<RegistrySkill> Elsewhere(Context context, IReadOnlyList<RegistrySkill> skills) =>
        skills.Where(s => s.ProjectId is not null && !context.Targets.Any(t => t.Scope == SkillScope.Project && Covers(t, s)));

    // Whether a checkout on this machine holds this version of another project's skill, unedited: the ledger records a
    // copy synced as it, at this version, and the folder still has that content. Such a skill is not left out of a sync run
    // elsewhere (council wave 4: setup had installed it, and every later sync from outside the checkout still warned).
    private bool InACheckout(Uri registry, RegistrySkill remote) =>
        _ledger.Entries(registry).Any(e =>
            e.Value.ProjectId == remote.ProjectId && e.Value.Version == remote.Version &&
            string.Equals(e.Value.Name, remote.Name, StringComparison.Ordinal) && Unedited(e.Key, e.Value.ContentHash));

    private static bool Unedited(string directory, string recorded)
    {
        try
        {
            return Directory.Exists(directory) && SkillFileReader.Hash(SkillFileReader.Read(directory)) == recorded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Where a project skill of another project would be installed: its own checkout's project skills folder.
    private static string WouldGo(Target target, RegistrySkill remote) =>
        Path.Combine(target.Capability.ProjectSkillsDirectory($"<checkout of {remote.ProjectName}>"), remote.Name);

    private static string ElsewhereNote(Target target, Here? here, RegistrySkill remote)
    {
        var whose = $"Belongs to project {remote.ProjectName}";
        var go = $"pull it from a checkout of that project, which installs it into {WouldGo(target, remote)}";
        if (here?.Problem is { } problem)
            return $"{whose}; could not tell which project this folder is in ({problem}), so {go}.";
        if (here?.ProjectId is { } id && id == remote.ProjectId)
            return $"{whose}, this folder's, but this folder's project skills folder is the personal skills folder, so it is not pulled here; {go}.";
        return $"{whose}, not this folder's; {go}.";
    }

    private async Task<SkillComparison> CompareAsync(Target target, Match match, Context context, PinnedVersion? pinned, CancellationToken cancellationToken)
    {
        var registry = context.Registry!;
        var (current, installed, conflict, conflictPath) = match;
        var remote = pinned?.Skill ?? current;
        var harness = target.Harness;
        var held = target.Held.Contains(current);
        var project = held ? current.ProjectName : target.ProjectName;
        if (conflict is not null)
            return new SkillComparison(harness, remote.Name, SkillSyncState.Conflict, remote, conflictPath, null, conflict, project);

        if (installed is null)
            return new SkillComparison(harness, remote.Name, SkillSyncState.NotInstalled, remote, null, null, Project: project);

        // A record only speaks for the registry skill it was synced as: the same name and the same project. A
        // record from before names were kept is trusted only when the local skill's name is exactly the
        // registry's; one from before projects were kept was synced as a global skill. A record of the same skill
        // under the project it was in before a link moved it follows it first.
        var inProject = target.Scope == SkillScope.Project;
        var registryHash = RegistryHashOrNull(installed.Path);
        var recorded = _ledger.Get(registry, installed.Path);
        var asked = context.Book is { } book && registryHash is not null && recorded is not null
            ? book.Of(SkillSyncQuestions.Recorded(recorded, installed.Name, registryHash, inProject, target.ProjectId))
            : null;
        if (asked is not null)
            recorded = FollowMove(registry, installed.Path, recorded!, asked, current);
        if (recorded is not null &&
            (!string.Equals(recorded.Name ?? installed.Name, remote.Name, StringComparison.Ordinal) || recorded.ProjectId != remote.ProjectId))
        {
            recorded = null;
        }

        IReadOnlyList<SkillUploadFile> files;
        try
        {
            files = SkillFileReader.Read(installed.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable means it cannot be shown to be safe to overwrite.
            return new SkillComparison(harness, installed.Name, SkillSyncState.LocalChanges, remote, installed.Path, recorded?.Version, Project: project);
        }

        // The registry's answer about this copy against this skill: as the version its record names, or as never synced. A copy
        // a pull renamed to follow a rename in this run was asked about in the follow-up round; one the registry still gave no
        // answer for is left as it is, never guessed.
        var answer = context.Book?.Of(SkillSyncQuestions.For(
            current.Name, current.ProjectId, recorded?.Version, SkillFileReader.RegistryHash(files), inProject, target.ProjectId));
        if (answer is null)
            return new SkillComparison(harness, installed.Name, SkillSyncState.Unknown, remote, installed.Path, recorded?.Version, UnknownNote(context), project);
        var state = SkillSyncQuestions.State(answer);
        if (pinned is not null)
        {
            // Against an earlier version: already there, or safe to replace only when nothing here is unsaved work.
            state = string.Equals(SkillFileReader.RegistryHash(files), pinned.Skill.ContentHash, StringComparison.OrdinalIgnoreCase) ? SkillSyncState.UpToDate
                : state is SkillSyncState.UpToDate or SkillSyncState.UpdateAvailable ? SkillSyncState.UpdateAvailable
                : state;
        }

        var note = state == SkillSyncState.RemovedInRegistry
            ? $"This copy is of an earlier skill named '{remote.Name}' (synced at v{recorded!.Version}), deleted from the registry since; the registry's " +
              $"'{remote.Name}' is a new skill that took the name. Run {ShellWord.Inline($"protostar skills pull {remote.Name} --force")} to replace this copy with it, or " +
              $"{ShellWord.Inline($"protostar skills push {remote.Name} --as NEW-NAME")} to keep this copy as a separate skill."
            : held ? SkillLeftBehindNotes.StillNote(current.ProjectName)
            : null;
        return new SkillComparison(harness, installed.Name, state, remote, installed.Path, recorded?.Version, note, project);
    }

    // The record of a copy the registry says a link moved, pointed at the project it moved to and saved, when that is the
    // registry skill the copy matched here; otherwise the record unchanged. Only the registry decides that a link moved it.
    private SkillLedgerEntry FollowMove(Uri registry, string path, SkillLedgerEntry recorded, SyncStateAnswer answer, RegistrySkill remote)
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

    // What a comparison the registry gave no answer for says: it was asked, and asked again, and is left as it is.
    private static string UnknownNote(Context context) =>
        "The registry gave no answer about how this copy stands" + (context.FollowUpError is { } error ? $" (asking again failed: {error.TrimEnd('.')})" : "") +
        ", so it was left as it is. Run the command again to ask again.";

    private void RecordInstalled(Uri registry, string path, RegistrySkill remote)
    {
        try
        {
            var hash = SkillFileReader.Hash(SkillFileReader.Read(path));
            // Already the registry's copy, so nothing came down now; when it came down earlier, that stays recorded.
            var recorded = _ledger.Get(registry, path);
            var entry = new SkillLedgerEntry(hash, remote.Version, remote.Name, remote.ProjectId, PulledAt: recorded?.ContentHash == hash ? recorded.PulledAt : null);
            if (recorded != entry)
                _ledger.Record(registry, path, entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only costs a redundant upload later.
        }
    }

    // The registry skills the request names: each name matches exactly when it can, otherwise ignoring case
    // (which can select two skills that differ only by case; they then come back as conflicts).
    private static IReadOnlyList<RegistrySkill> Select(IReadOnlyList<RegistrySkill> skills, IReadOnlyList<string> names, out string? missing)
    {
        missing = null;
        if (names.Count == 0)
            return skills;

        var selected = new List<RegistrySkill>();
        foreach (var name in names)
        {
            var found = skills.Where(s => string.Equals(s.Name, name, StringComparison.Ordinal)).ToList();
            if (found.Count == 0)
                found = skills.Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 0)
            {
                missing = name;
                return [];
            }

            selected.AddRange(found.Where(f => !selected.Contains(f)));
        }

        return selected;
    }

    // Pairs each of `remotes` with the local skill of the target's scope it updates, or with the reason it cannot
    // be pulled. `all` is the registry's full list in that scope, so a name collision is seen even when only one
    // side was asked for. `leftovers` are the local skills no registry skill claimed.
    private static List<Match> MatchAll(Target target, IReadOnlyList<RegistrySkill> remotes, IReadOnlyList<RegistrySkill> all, out List<DiscoveredSkill> leftovers)
    {
        // When two local skills share an exact name the first (directory order) wins, matching the push side.
        var local = new List<DiscoveredSkill>();
        foreach (var skill in target.Local)
        {
            if (!local.Any(l => string.Equals(l.Name, skill.Name, StringComparison.Ordinal)))
                local.Add(skill);
        }

        var claimed = new HashSet<DiscoveredSkill>();
        var matches = new List<Match>();
        foreach (var remote in remotes)
        {
            var exact = local.FirstOrDefault(l => string.Equals(l.Name, remote.Name, StringComparison.Ordinal));
            var twins = all.Where(s => string.Equals(s.Name, remote.Name, StringComparison.OrdinalIgnoreCase)).Select(s => s.Name).ToList();
            if (twins.Count > 1)
            {
                foreach (var l in local.Where(l => string.Equals(l.Name, remote.Name, StringComparison.OrdinalIgnoreCase)))
                    claimed.Add(l);
                var list = string.Join(", ", twins.Order(StringComparer.Ordinal).Select(n => $"'{n}'"));
                matches.Add(new Match(remote, null,
                    $"The registry has skills named {list}, which differ only by case and would share one folder here. Rename one of them, then pull again.",
                    exact?.Path));
                continue;
            }

            var installed = exact ?? local.FirstOrDefault(l => !claimed.Contains(l) && string.Equals(l.Name, remote.Name, StringComparison.OrdinalIgnoreCase));
            if (installed is not null)
            {
                claimed.Add(installed);
                matches.Add(new Match(remote, installed, null, null));
                continue;
            }

            if (OccupiedFolder(target.SkillsDirectory, remote.Name) is { } occupied)
            {
                matches.Add(new Match(remote, null,
                    $"A folder named '{Path.GetFileName(occupied)}' already exists here and is not this skill, so it was left alone. Move or rename it, then pull again.",
                    occupied));
                continue;
            }

            matches.Add(new Match(remote, null, null, null));
        }

        leftovers = local.Where(l => !claimed.Contains(l)).ToList();
        return matches;
    }

    // An existing entry in the skills folder whose name equals `name` ignoring case, so `FOO` is caught on a
    // case-sensitive file system as well; null when the name is free.
    private static string? OccupiedFolder(string skillsDirectory, string name)
    {
        try
        {
            if (!Directory.Exists(skillsDirectory))
                return null;
            return new DirectoryInfo(skillsDirectory).EnumerateFileSystemInfos()
                .FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cannot prove the name is free, so treat the folder as taken.
            return Path.Combine(skillsDirectory, name);
        }
    }

    // Resolves the registry, the harnesses, the session, the registry's skill list, and which project the folder
    // is in: every check that can stop a run before it touches anything.
    private async Task<Context> OpenAsync(
        string? harnessId, string? harnessHome, string? registryOption, string? projectStart, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException ex)
        {
            return Context.Fail(SkillPullRunFailure.InvalidRegistry, ex.Message, null);
        }

        var targets = new List<Target>();
        if (harnessId is not null)
        {
            var harness = _catalog.ById(harnessId);
            if (harness is null)
                return Context.Fail(SkillPullRunFailure.UnknownHarness, harnessId, registry);
            if (harness is not ISkillCapability)
                return Context.Fail(SkillPullRunFailure.Unsupported, harnessId, registry);
            AddGlobalTarget(harness, harnessHome, targets);
        }
        else
        {
            foreach (var harness in _catalog.All.Where(h => h is ISkillCapability))
                AddGlobalTarget(harness, harnessHome, targets);
        }

        if (targets.Count == 0)
            return Context.Fail(SkillPullRunFailure.NoHarness, harnessId, registry);

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return Context.Fail(SkillPullService.Failure(lookup.State), lookup.Problem, registry);

        // Project skills are only looked for from a folder; without one a registry without them is fine.
        var check = projectStart is null
            ? await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Skills)
            : await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Skills, RegistryCapability.ProjectSkills, RegistryCapability.Projects);
        if (!check.Ok)
            return Context.Fail(Failure(check), check.Detail, registry);

        var list = await _registry.ListSkillsAsync(registry, session.AccessToken, cancellationToken);
        if (list.Skills is not { } skills)
            return Context.Fail(SkillPullRunFailure.ListFailed, list.Error, registry);

        Here? here = null;
        if (projectStart is not null)
        {
            here = await ResolveHereAsync(registry, session.AccessToken, projectStart, cancellationToken);
            if (here.Root is { } root)
            {
                var branch = _branches.Of(root);
                foreach (var global in targets.ToList())
                    AddProjectTarget(global, here, root, targets, branch);
            }
        }

        // One request for every copy here: the registry alone decides how each stands (ADR 0007). Without its answers nothing
        // can be decided, so the run stops here, before anything is written.
        var asked = await _answers.AskAsync(registry, session.AccessToken, targets.SelectMany(t => Questions(registry, t, skills)), cancellationToken);
        if (asked.Book is not { } book)
            return Context.Fail(SkillPullRunFailure.SyncStateFailed, asked.Error, registry);
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i].Scope == SkillScope.Project)
                targets[i] = targets[i] with { Held = Held(targets[i].Local, here!.ProjectId, registry, skills, book) };
        }

        return new Context(SkillPullRunFailure.None, null, registry, targets, skills, session.AccessToken, here) { Book = book };
    }

    // The one follow-up round: asks about the copies in `renamed` as they are now (a pull renamed them earlier in this run, so
    // the first request described them as they were). Every target's copies go in one request, and it is never repeated. When
    // it fails, the copies it asked about stay unanswered, and are reported as unknown and left as they are.
    private async Task<Context> FollowUpAsync(Context context, IReadOnlyList<Target> renamed, CancellationToken cancellationToken)
    {
        if (renamed.Count == 0)
            return context;
        var asked = await _answers.AskAsync(context.Registry!, context.AccessToken!, renamed.SelectMany(t => Questions(context.Registry!, t, context.Skills!)), cancellationToken);
        return asked.Book is { } book ? context with { Book = book } : context with { FollowUpError = asked.Error };
    }

    // What the registry is asked about each copy in a target, so every lookup below finds its answer (SkillSyncQuestions): also
    // as the registry skill of its scope whose name it matches only ignoring case, which the comparison asks about as never
    // synced unless its record names that skill exactly.
    private IEnumerable<SyncStateQuestion> Questions(Uri registry, Target target, IReadOnlyList<RegistrySkill> skills)
    {
        var inProject = target.Scope == SkillScope.Project;
        Guid? scope = inProject ? target.ProjectId : null;
        foreach (var local in target.Local)
        {
            if (RegistryHashOrNull(local.Path) is not { } hash)
                continue;
            var recorded = _ledger.Get(registry, local.Path);
            foreach (var question in SkillSyncQuestions.AllFor(recorded, local.Name, hash, inProject, target.ProjectId))
                yield return question;
            foreach (var remote in skills.Where(r => r.ProjectId == scope && string.Equals(r.Name, local.Name, StringComparison.OrdinalIgnoreCase)))
            {
                var vouches = recorded is not null && string.Equals(recorded.Name ?? local.Name, remote.Name, StringComparison.Ordinal) && recorded.ProjectId == remote.ProjectId;
                yield return SkillSyncQuestions.For(remote.Name, remote.ProjectId, vouches ? recorded!.Version : null, hash, inProject, target.ProjectId);
            }
        }
    }

    // Which project the folder is in, and the checkout root its project skills live under: the repo top level
    // of this checkout (so a worktree is its own root), or the folder itself outside git.
    private async Task<Here> ResolveHereAsync(Uri registry, string accessToken, string projectStart, CancellationToken cancellationToken)
    {
        var facts = _facts.Resolve(Path.GetFullPath(projectStart));
        var root = facts.IsGit ? facts.TopLevel ?? facts.Directory : facts.Directory;
        var resolved = await _projects.ResolveProjectAsync(registry, accessToken, _machine.Get().Id, facts, cancellationToken);
        return resolved.Ok
            ? new Here(resolved.Value!.ProjectId, resolved.Value.Name, root, null)
            : new Here(null, null, null, resolved.Error);
    }

    // Why a command that lists the registry's skills stops when the registry check fails; shared with SkillChangeService.
    internal static SkillPullRunFailure Failure(RegistryCheck check) =>
        check.Failure == RegistryCheckFailure.Unreachable ? SkillPullRunFailure.RegistryUnreachable : SkillPullRunFailure.Incompatible;

    // Why a command that lists the registry's skills stops when there is no current session; shared with SkillChangeService.
    internal static SkillPullRunFailure Failure(SessionState session) => session switch
    {
        SessionState.None => SkillPullRunFailure.NotLoggedIn,
        SessionState.RegistryUnreachable => SkillPullRunFailure.RegistryUnreachable,
        _ => SkillPullRunFailure.SessionExpired,
    };

    private static void AddGlobalTarget(IHarness harness, string? harnessHome, List<Target> targets)
    {
        if (harness is ISkillCapability capability && harness.TryLocate(harnessHome, out var location))
        {
            var local = capability.DiscoverSkills(location, projectStart: null);
            targets.Add(new Target(harness, capability, location, capability.GlobalSkillsDirectory(location), SkillScope.Global, null, null, local));
        }
    }

    // The folder's project skills in one harness. Discovery walks up to the nearest project config, which may be
    // above the checkout (a fresh clone has none of its own yet), so only skills found under this root count.
    // A root whose project skills folder is the harness's global one (the home folder) is not a project.
    private static void AddProjectTarget(Target global, Here here, string root, List<Target> targets, CheckoutBranch branch)
    {
        var directory = global.Capability.ProjectSkillsDirectory(root);
        if (SamePath(directory, global.SkillsDirectory))
            return;

        var local = global.Capability.DiscoverSkills(global.Location, root)
            .Where(s => s.Scope == SkillScope.Project && s.ProjectRoot is { } r && SamePath(r, root))
            .ToList();
        targets.Add(global with
        {
            SkillsDirectory = directory, Scope = SkillScope.Project, ProjectId = here.ProjectId, ProjectName = here.Name, Local = local, Branch = branch,
        });
    }

    // The other projects' skills that copies among `local`, in a folder of project `folderProject`, still belong to: those
    // pulled while the folder was linked elsewhere and left alone since. Reads only copies whose record names another
    // project; the registry says which (its answer's left-behind fate).
    private List<RegistrySkill> Held(IReadOnlyList<DiscoveredSkill> local, Guid? folderProject, Uri registry, IReadOnlyList<RegistrySkill> skills, SyncStateBook book) =>
        local
            .Select(l => (Copy: l, Recorded: _ledger.Get(registry, l.Path)))
            .Where(c => SkillLeftBehindNotes.NamesOtherProject(c.Recorded, folderProject))
            .Select(c => Answer(book, c.Recorded!, c.Copy, folderProject) is { LeftBehind: LeftBehindFate.StillLinked, Current: { } owner }
                ? skills.FirstOrDefault(s => s.ProjectId == owner.ProjectId && string.Equals(s.Name, owner.Name, StringComparison.Ordinal))
                : null)
            .OfType<RegistrySkill>()
            .Distinct()
            .ToList();

    // The registry's answer about a project skill copy as its record says it synced; null for a copy it was not asked about
    // (unreadable, say).
    private static SyncStateAnswer? Answer(SyncStateBook? book, SkillLedgerEntry recorded, DiscoveredSkill copy, Guid? folderProject) =>
        book is not null && RegistryHashOrNull(copy.Path) is { } hash
            ? book.Of(SkillSyncQuestions.Recorded(recorded, copy.Name, hash, inProject: true, folderProject))
            : null;

    private static bool SamePath(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // The versions fetched for --version, by the registry skill (current version) they stand in for, or why one could not be.
    private sealed record Pinned(IReadOnlyDictionary<RegistrySkill, PinnedVersion> Versions, string? Error)
    {
        public PinnedVersion? Of(RegistrySkill remote) => Versions.GetValueOrDefault(remote);
    }

    // One fetched version: the registry skill as it was at that version, and its files.
    private sealed record PinnedVersion(RegistrySkill Skill, RegistrySkillContent Content);

    // A registry skill and what it lines up with here: the installed copy, or why it is a conflict and where.
    private sealed record Match(RegistrySkill Remote, DiscoveredSkill? Installed, string? Conflict, string? ConflictPath);

    // Where skills of one scope are compared and installed in one harness. A project target's ProjectId is null
    // when the folder has no project in the registry yet: its local skills are then only here.
    private sealed record Target(
        IHarness Harness,
        ISkillCapability Capability,
        HarnessLocation Location,
        string SkillsDirectory,
        SkillScope Scope,
        Guid? ProjectId,
        string? ProjectName,
        IReadOnlyList<DiscoveredSkill> Local)
    {
        /// <summary>For a project target, the other projects' skills its copies still belong to, as the registry says.</summary>
        public IReadOnlyList<RegistrySkill> Held { get; init; } = [];

        /// <summary>For a project target, where its checkout stands against the default branch; <c>null</c> for a global target.</summary>
        public CheckoutBranch? Branch { get; init; }
    }

    // The project the command's folder is in. Root is null when the registry could not say; Problem says why.
    private sealed record Here(Guid? ProjectId, string? Name, string? Root, string? Problem);

    private sealed record Context(
        SkillPullRunFailure Failure,
        string? Detail,
        Uri? Registry,
        IReadOnlyList<Target> Targets,
        IReadOnlyList<RegistrySkill> Skills,
        string? AccessToken,
        Here? Here = null)
    {
        /// <summary>The registry's answers about this machine's copies; <c>null</c> only on a failed context.</summary>
        public SyncStateBook? Book { get; init; }

        /// <summary>Why the follow-up round (<see cref="FollowUpAsync"/>) got no answers; <c>null</c> when it was not needed or answered.</summary>
        public string? FollowUpError { get; init; }

        public static Context Fail(SkillPullRunFailure failure, string? detail, Uri? registry) =>
            new(failure, detail, registry, [], [], null);
    }

    // A local copy of a skill the registry deleted or renamed since the copy synced, and whether it was edited here since.
    // Unsynced: the ledger had no record of the copy; it was recognised by content as Recorded's version. Hash: the copy's
    // content now, null when unreadable.
    private sealed record RemovedCopy(DiscoveredSkill Local, SkillLedgerEntry Recorded, RegistryRemovedSkill Removal, bool Edited, bool Unsynced = false)
    {
        public string? Hash { get; init; }

        /// <summary>The user chose to keep this copy, as it is now, here unsynced (<c>protostar skills dismiss</c>).</summary>
        public bool Dismissed => Hash is not null && Recorded.DismissedHash == Hash;
    }
}
