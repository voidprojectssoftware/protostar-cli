using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Sync;

namespace Protostar.Cli.Skills;

/// <summary>
/// Production <see cref="ISkillPushService"/>: discovery through <see cref="ISkillService"/>, the session
/// through <see cref="IAccessTokenProvider"/>, and uploads through <see cref="IRegistryApi"/>.
/// </summary>
/// <remarks>
/// Everything that can stop the whole run (bad URL, unknown skill, no session, unreachable or
/// incompatible registry) is checked before the first upload, so a run either uploads every skill it
/// can or uploads nothing. A project skill is sent with its project folder's facts, from
/// <see cref="IProjectFactsResolver"/>, so the registry files it under that project; a global skill is sent
/// without. When two skills of one scope share a name (two harnesses' global skills, say), only the first is
/// pushed; the other is skipped if its content is identical and reported as a conflict if not. A global and a
/// project skill of the same name are separate registry skills and are both pushed. A skill whose content
/// matches the <see cref="ISkillLedger"/> record for the same scope is unchanged: the capture hook takes the
/// ledger's word for it and makes no network call, while the command confirms it against the registry's skill list,
/// one request per run however many skills there are, so a skill deleted or renamed from another machine is never
/// reported as safe. A copy of a skill the registry remembers removing (the list's removed names) is reported and not
/// uploaded, so a push or setup never undoes a delete or rename; one the registry has no memory of is backed up again.
/// <para>
/// The base version each push names is the version the ledger says this copy last synced (pushed or pulled), not
/// the registry's current one: that is what makes a stale edit detectable. A copy the ledger has no record of, for
/// this skill and scope, names base 0, so it can create a skill but never overwrite one it has not seen. A record
/// from before versions were kept names no base and is accepted as before.
/// </para>
/// <para>
/// A project skill copy recorded under a project other than its folder's (pulled while the folder was linked elsewhere)
/// is settled by <see cref="LinkedSkillCopy"/>, the rule <c>skills list</c> and <c>pull</c> use too: still that project's
/// skill, so unchanged, or this folder's project's, so pushed there as a new skill (base 0). The command asks the registry
/// which project the folder is in to decide. A recorded base is a version of the project the record names, so it is sent
/// only to that project (#138): the hook, which does not list, asks which project the folder is in, once per folder, but
/// only for an edited copy it is about to upload anyway, and sends a copy recorded under another project with no base.
/// When the registry cannot say which project the folder is in, such a copy is not sent at all. The hook still costs
/// nothing for an unchanged skill.
/// </para>
/// </remarks>
internal sealed class SkillPushService : ISkillPushService
{
    private readonly ISkillService _skills;
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryApi _registry;
    private readonly IRegistryCapabilities _capabilities;
    private readonly ISkillLedger _ledger;
    private readonly IProjectFactsResolver _facts;
    private readonly IMachineIdentity _machine;
    private readonly IMachineRegistration _registration;
    private readonly IProjectApi _projects;
    private readonly ICheckoutBranches _branches;
    private readonly ISyncStateAnswers _answers;

    public SkillPushService(
        ISkillService skills, IAccessTokenProvider tokens, IRegistryApi registry, IRegistryCapabilities capabilities, ISkillLedger ledger,
        IProjectFactsResolver facts, IMachineIdentity machine, IProjectApi projects, ICheckoutBranches branches, IMachineRegistration registration, ISyncStateAnswers answers)
    {
        _registration = registration;
        _branches = branches;
        _answers = answers;
        _skills = skills;
        _tokens = tokens;
        _registry = registry;
        _capabilities = capabilities;
        _ledger = ledger;
        _facts = facts;
        _machine = machine;
        _projects = projects;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, LocalBackup> Backups(IReadOnlyList<DiscoveredSkill> skills, string? registry)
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

        foreach (var skill in skills)
        {
            string hash;
            try
            {
                hash = SkillFileReader.Hash(SkillFileReader.Read(skill.Path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            // As a push decides: a record vouches for the scope it was synced in, and for the name, when it kept one.
            var recorded = _ledger.Get(uri, skill.Path);
            var vouches = recorded is not null && recorded.ProjectId is not null == (skill.Scope == SkillScope.Project) &&
                (recorded.Name is null || string.Equals(recorded.Name, skill.Name, StringComparison.Ordinal));
            backups[skill.Path] = LocalBackup.Of(hash, recorded?.ContentHash, recorded?.Version, vouches);
        }

        return backups;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SyncStateQuestion>> SyncStateQuestionsAsync(SkillPushRequest request, string accessToken, CancellationToken cancellationToken)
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

        var discovery = _skills.Discover(request.HarnessId, request.HarnessHome, request.ProjectStart);
        if (discovery.Failure != SkillQueryFailure.None)
            return [];

        var heres = new Dictionary<string, (bool Known, Guid? Id)>(StringComparer.Ordinal);
        var questions = new List<SyncStateQuestion>();
        foreach (var skill in discovery.Skills)
        {
            IReadOnlyList<SkillUploadFile> files;
            try
            {
                files = SkillFileReader.Read(skill.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var inProject = skill.Scope == SkillScope.Project;
            Guid? folder = null;
            if (inProject)
            {
                var here = await FolderProjectAsync(registry, accessToken, skill, heres, cancellationToken);
                if (!here.Known)
                    continue;
                folder = here.Id;
            }

            questions.AddRange(SkillSyncQuestions.AllFor(_ledger.Get(registry, skill.Path), skill.Name, SkillFileReader.RegistryHash(files), inProject, folder));
        }

        return questions;
    }

    /// <inheritdoc />
    public async Task<SkillPushRunResult> PushAsync(SkillPushRequest request, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException ex)
        {
            return SkillPushRunResult.Fail(SkillPushRunFailure.InvalidRegistry, ex.Message);
        }

        var discovery = _skills.Discover(request.HarnessId, request.HarnessHome, request.ProjectStart);
        switch (discovery.Failure)
        {
            case SkillQueryFailure.UnknownHarness:
                return SkillPushRunResult.Fail(SkillPushRunFailure.UnknownHarness, discovery.OffendingHarnessId, registry);
            case SkillQueryFailure.Unsupported:
                return SkillPushRunResult.Fail(SkillPushRunFailure.Unsupported, discovery.OffendingHarnessId, registry);
        }

        var selected = Select(discovery.Skills, request.Names, out var missing);
        if (missing is not null)
            return SkillPushRunResult.Fail(SkillPushRunFailure.SkillNotFound, missing, registry);
        if (request.As is not null && AsProblem(request.Names, selected, request.As) is { } asProblem)
            return SkillPushRunResult.Fail(SkillPushRunFailure.InvalidAs, asProblem, registry);

        if (request.Cluster is { } keepsTo)
            selected = [.. selected.Where(s => !keepsTo.LeavesAlone(LocalItem.Of(s)))];

        // --as renames the copy here once the registry has it, so a name another skill of the scope already uses, here or
        // in the registry, would leave two skills answering to it. Every harness's skills count, as they share the registry.
        var local = request.HarnessId is null ? discovery.Skills : _skills.Discover(null, request.HarnessHome, request.ProjectStart).Skills;
        if (request.As is { } asName && LocalHolder(selected[0], asName, local) is { } localHolder)
            return SkillPushRunResult.Fail(SkillPushRunFailure.InvalidAs, Taken(asName, localHolder, selected[0], local, null), registry);

        // Decide each skill locally first: unreadable skills fail, a second skill with an already-seen name in
        // the same scope is compared by content (identical is skipped, different is a conflict), and skills the
        // ledger says the registry already has are unchanged, once the list below confirms it. Only what is left is uploaded.
        var entries = new SkillPushEntry?[selected.Count];
        var pending = new List<(int Index, IReadOnlyList<SkillUploadFile> Files, string Hash)>();

        // The command checks the ledger against the registry's list (one request), because the ledger cannot know
        // that another machine deleted or renamed a skill since. The hook, which runs on every use of a skill, keeps
        // trusting the ledger, so an unchanged skill still costs it nothing. --as pushes under a new name, so it has
        // nothing to confirm.
        var verify = !request.FromHook && request.As is null;
        var unconfirmed = new List<(int Index, IReadOnlyList<SkillUploadFile> Files, string Hash)>();
        var seen = new Dictionary<(SkillScope, string), (DiscoveredSkill Skill, string? Hash)>(ScopedNameComparer.Instance);
        for (var i = 0; i < selected.Count; i++)
        {
            var skill = selected[i];

            IReadOnlyList<SkillUploadFile>? files = null;
            string? readError = null;
            try
            {
                files = SkillFileReader.Read(skill.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                readError = ex.Message;
            }

            var hash = files is null ? null : SkillFileReader.Hash(files);

            if (seen.TryGetValue((skill.Scope, skill.Name), out var first))
            {
                entries[i] = new SkillPushEntry(skill, CompareWithFirst(first.Skill, first.Hash, hash));
                continue;
            }
            seen[(skill.Scope, skill.Name)] = (skill, hash);

            if (files is null)
            {
                entries[i] = new SkillPushEntry(skill, new SkillPushOutcome(
                    SkillPushStatus.Failed, null, $"Could not read the skill's files: {readError}"));
                continue;
            }

            // The registry refuses a path segment with leading or trailing whitespace rather than trimming
            // it (a trimmed path would not match the file hashed here), so say so before uploading.
            if (files.FirstOrDefault(f => SkillFileReader.HasPaddedSegment(f.RelativePath)) is { } padded)
            {
                entries[i] = new SkillPushEntry(skill, new SkillPushOutcome(SkillPushStatus.Failed, null,
                    $"'{padded.RelativePath}' has a file or folder name that starts or ends with whitespace, which the registry does not accept. Rename it and push again."));
                continue;
            }

            // A record only vouches for the scope it was pushed in. A project skill backed up as global by a CLI
            // from before project skills has a record without a project, and must still go up as the project's.
            var recorded = _ledger.Get(registry, skill.Path);

            // The user chose to keep this copy of a removed skill here unsynced (`skills dismiss`): nothing to send or ask.
            if (!request.Force && request.As is null && recorded?.DismissedHash is { } dismissed && dismissed == hash)
            {
                entries[i] = new SkillPushEntry(skill, new SkillPushOutcome(SkillPushStatus.Skipped, recorded.Version,
                    $"Dismissed: '{recorded.Name ?? skill.Name}' was deleted or renamed in the registry, and this copy is kept here unsynced. " +
                    $"{ShellWord.Inline($"protostar skills push {skill.Name} --force")} backs it up as a separate skill."));
                continue;
            }

            if (!request.Force && request.As is null && recorded is not null && recorded.ContentHash == hash &&
                recorded.ProjectId is not null == (skill.Scope == SkillScope.Project))
            {
                if (verify)
                    unconfirmed.Add((i, files, hash));
                else
                    entries[i] = new SkillPushEntry(skill, new SkillPushOutcome(SkillPushStatus.Unchanged, recorded.Version, null, recorded.ProjectId));
                continue;
            }

            // The registry already refused exactly this content, as stale or as a copy of a removed skill. Asking again
            // would only be refused again, so the hook, which runs on every use of the skill, answers from the ledger until
            // the copy changes.
            if (request.FromHook && recorded is not null && recorded.RefusedHash == hash)
            {
                const string remembered = " Refused earlier; not sent again until it changes.";
                entries[i] = new SkillPushEntry(skill, recorded.RefusedAsRemoved
                    ? new SkillPushOutcome(SkillPushStatus.Removed, recorded.RefusedVersion,
                        RemovedMessage(skill.Name, new RegistryRemovedSkill(skill.Name, recorded.ProjectId, recorded.RefusedVersion ?? 0, recorded.RefusedRenamedTo), edited: true) + remembered,
                        recorded.ProjectId, Remembered: true, RenamedTo: recorded.RefusedRenamedTo)
                    : new SkillPushOutcome(SkillPushStatus.Stale, recorded.RefusedVersion,
                        StaleMessage(recorded.Version ?? 0, recorded.RefusedVersion) + remembered,
                        recorded.ProjectId, Remembered: true));
                continue;
            }

            pending.Add((i, files, hash!));
        }

        if (request.Cluster is { } cluster)
        {
            // What the ledger settled needs no request, so a hook whose skill did not change still makes none.
            var open = Enumerable.Range(0, selected.Count)
                .Where(i => entries[i]?.Outcome is not ({ Status: SkillPushStatus.Unchanged } or { Remembered: true })).ToList();
            var (outside, problem) = await cluster.OutsideAsync([.. open.Select(i => LocalItem.Of(selected[i]))], cancellationToken);
            if (problem is not null)
                return SkillPushRunResult.Fail(Failure(problem.Failure), problem.InOneLine, registry);
            foreach (var i in open.Where(i => outside.Contains(LocalItem.Of(selected[i]))))
            {
                entries[i] = null;
                pending.RemoveAll(p => p.Index == i);
                unconfirmed.RemoveAll(p => p.Index == i);
            }
        }

        // Project skills sync only from a checkout on the default branch (cli#78). Settled here, before any request, so a
        // feature-branch edit costs the hook nothing. Unchanged copies still go on to be confirmed: that only reads.
        var unknownBranch = HoldOffBranch(selected, pending, entries);

        // A copy no sync record vouches for may still be a byte-identical copy of a skill since deleted or renamed (cli#128).
        // Checked, by the command and the hook alike, only for such a copy, which was about to be uploaded anyway, and only
        // when the registry sends the hashes: an unchanged or ledgered skill still costs the hook nothing, and an older
        // registry is pushed to exactly as before.
        var unsynced = request.As is null && pending.Any(p => Synced(registry, selected[p.Index]) is null);
        var match = unsynced && await SendsRemovedHashesAsync(registry, cancellationToken);
        var mustList = verify && (unconfirmed.Count > 0 || pending.Any(p => Synced(registry, selected[p.Index]) is not null)) || match;
        if (pending.Count == 0 && !mustList)
            return new SkillPushRunResult(SkillPushRunFailure.None, null, registry, entries.OfType<SkillPushEntry>().ToList());

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
        {
            var failure = lookup.State switch
            {
                SessionState.None => SkillPushRunFailure.NotLoggedIn,
                SessionState.RegistryUnreachable => SkillPushRunFailure.RegistryUnreachable,
                _ => SkillPushRunFailure.SessionExpired,
            };
            return SkillPushRunResult.Fail(failure, lookup.Problem, registry);
        }
        if (lookup.ReadOnly)
            return SkillPushRunResult.Fail(SkillPushRunFailure.ReadOnlyToken, AccessTokenPresenter.ReadOnlyRefused, registry);

        if (request.As is { } asNew && pending.Count > 0)
        {
            var taken = await RegistryNamesAsync(registry, session.AccessToken, selected[0], cancellationToken);
            if (taken.Failure is { } failure)
                return failure;
            if (RegistryHolder(asNew, taken) is { } registryHolder)
                return SkillPushRunResult.Fail(SkillPushRunFailure.InvalidAs, Taken(asNew, registryHolder, selected[0], local, taken), registry);
        }

        var gone = new HashSet<int>();
        var disowned = new Dictionary<int, string>();

        // Which project each project skill's folder is in, asked at most once per folder.
        var heres = new Dictionary<string, (bool Known, Guid? Id)>(StringComparer.Ordinal);
        if (mustList)
        {
            var list = await _registry.ListSkillsAsync(registry, session.AccessToken, cancellationToken);
            if (list.Skills is not { } skills)
            {
                // Say why when the registry is down or speaks another API; otherwise pass on what the list said.
                if (await CheckRegistryAsync(registry, [], request.Force, cancellationToken) is { } failure)
                    return failure;
                return SkillPushRunResult.Fail(SkillPushRunFailure.ListFailed, list.Error, registry);
            }

            // From a registry that decides sync state (ADR 0007), one request answers for every copy left to settle; the rules
            // below then read its answers. From an older registry, none, and the CLI's own copy of the rules decides as before.
            var answers = await AskAsync(registry, session.AccessToken, selected, pending.Concat(unconfirmed), heres, cancellationToken);

            if (match)
                await MatchUnsyncedAsync(registry, session.AccessToken, selected, pending, entries, gone, list, heres, request.Force, answers, cancellationToken);

            // The hook lists only to recognise unsynced copies above; confirming what the ledger says is the command's job.
            if (verify)
            {
                // A project skill copy recorded under a project other than its folder's (pulled while the folder was linked
                // elsewhere): still that project's skill, or this folder's project's and never synced there (LinkedSkillCopy).
                // A copy of a skill removed from the registry is reported as such below, like any other.
                var held = new Dictionary<int, RegistrySkill>();
                foreach (var (index, _, hash) in pending.Concat(unconfirmed).ToList())
                {
                    var skill = selected[index];
                    if (skill.Scope != SkillScope.Project || Synced(registry, skill) is not { ProjectId: not null })
                        continue;
                    var here = await FolderProjectAsync(registry, session.AccessToken, skill, heres, cancellationToken);
                    if (!here.Known)
                    {
                        // The record's base is a version of the project it names, which may not be the folder's now (#138).
                        if (pending.RemoveAll(p => p.Index == index) > 0)
                            entries[index] = new SkillPushEntry(skill, Unchecked(Synced(registry, skill)!));
                        continue;
                    }

                    // A record of a skill a link moved follows it first (to this folder's project, as a rule), so a move is never
                    // mistaken for a copy left behind by an unlink.
                    var answer = answers.GetValueOrDefault(index);
                    await StillInRegistryAsync(registry, session.AccessToken, skill, skills, answer, cancellationToken);
                    if (Synced(registry, skill) is not { ProjectId: { } syncedIn } recorded || !LinkedSkillCopy.NamesOtherProject(recorded, here.Id))
                        continue;

                    if (answer?.LeftBehind is { } fate)
                    {
                        // The registry says whose the copy is now.
                        if (fate == LeftBehindFate.Removed)
                            continue;
                        if (fate == LeftBehindFate.StillLinked && answer.Current is { } still &&
                            skills.FirstOrDefault(s => s.ProjectId == still.ProjectId && string.Equals(s.Name, still.Name, StringComparison.Ordinal)) is { } linked)
                        {
                            held[index] = linked;
                        }
                        else
                        {
                            disowned[index] = LinkedSkillCopy.WhyNotStill(recorded, hash, skills);
                        }

                        continue;
                    }

                    if (list.RemovalOf(recorded.Name ?? skill.Name, syncedIn, recorded.Version) is not null)
                        continue;

                    if (LinkedSkillCopy.StillOf(recorded, hash, here.Id, skills) is { } owner)
                        held[index] = owner;
                    else
                        disowned[index] = LinkedSkillCopy.WhyNotStill(recorded, hash, skills);
                }

                // A copy whose registry skill is gone is either a copy of a skill deleted or renamed since it synced, which is
                // reported and never uploaded (that would undo the delete or rename), or of one the registry has no memory of,
                // which is backed up again. With --force a removed skill is restored on purpose, as a new skill.
                foreach (var (index, _, hash) in pending.ToList())
                {
                    var skill = selected[index];
                    var answer = answers.GetValueOrDefault(index);
                    if (disowned.ContainsKey(index) || await StillInRegistryAsync(registry, session.AccessToken, skill, skills, answer, cancellationToken))
                        continue;
                    gone.Add(index);
                    if (Removal(registry, skill, list, answer) is { } removal && !request.Force)
                    {
                        pending.RemoveAll(p => p.Index == index);
                        entries[index] = new SkillPushEntry(skill, RefuseRemoved(registry, skill, hash, removal));
                    }
                }

                foreach (var (index, files, hash) in unconfirmed)
                {
                    var skill = selected[index];
                    var recorded = _ledger.Get(registry, skill.Path)!;
                    if (disowned.ContainsKey(index))
                    {
                        pending.Add((index, files, hash));
                    }
                    else if (held.TryGetValue(index, out var owner))
                    {
                        entries[index] = new SkillPushEntry(skill, new SkillPushOutcome(SkillPushStatus.Unchanged, recorded.Version,
                            LinkedSkillCopy.StillNote(owner), owner.ProjectId, owner.ProjectName));
                    }
                    else if (await StillInRegistryAsync(registry, session.AccessToken, skill, skills, answers.GetValueOrDefault(index), cancellationToken))
                    {
                        entries[index] = new SkillPushEntry(skill, new SkillPushOutcome(SkillPushStatus.Unchanged, recorded.Version, null, recorded.ProjectId));
                    }
                    else if (Removal(registry, skill, list, answers.GetValueOrDefault(index)) is { } removal)
                    {
                        // Unedited since it synced, so there is nothing of this machine's to protect: only report it.
                        entries[index] = new SkillPushEntry(skill, new SkillPushOutcome(SkillPushStatus.Removed, removal.LastVersion,
                            RemovedMessage(skill.Name, removal, edited: false), recorded.ProjectId, RenamedTo: removal.RenamedTo));
                    }
                    else
                    {
                        gone.Add(index);
                        pending.Add((index, files, hash));
                    }
                }
            }
        }

        // A copy the list settled as this folder's project's (disowned, above) joined the uploads after the first check.
        unknownBranch ??= HoldOffBranch(selected, pending, entries);
        string? warning = null;
        if (pending.Count > 0)
        {
            if (await CheckRegistryAsync(registry, [.. pending.Select(p => selected[p.Index])], request.Force, cancellationToken) is { } check)
            {
                if (check.Failure != SkillPushRunFailure.None)
                    return check;
                warning = check.Warning;
            }

            await _registration.EnsureAsync(registry, session.AccessToken, cancellationToken);

            // A recorded base is a version of the project the record names. The command settled that above; the hook, which
            // lists nothing, asks which project the folder is in now, once per folder and only for a copy it is about to send
            // anyway, so a base from a project the folder has since left is never sent to the one it is in (#138).
            if (!verify && request.As is null)
                await SettleHookBasesAsync(registry, session.AccessToken, selected, pending, entries, gone, disowned, heres, cancellationToken);

            foreach (var (index, files, hash) in pending.OrderBy(p => p.Index))
            {
                var skill = selected[index];
                entries[index] = new SkillPushEntry(skill, request.As is { } newName
                    ? await PushAsAsync(registry, session.AccessToken, skill, files, newName, cancellationToken)
                    : await PushOneAsync(registry, session.AccessToken, skill, files, hash, request.Force, gone.Contains(index), disowned.GetValueOrDefault(index), cancellationToken));
            }
        }

        warning = string.Join(" ", new[] { warning, unknownBranch }.OfType<string>()) is { Length: > 0 } both ? both : null;
        return new SkillPushRunResult(SkillPushRunFailure.None, null, registry, entries.OfType<SkillPushEntry>().ToList(), warning);
    }

    // Takes every pending project skill whose checkout is off its default branch out of the uploads, as a row that says why
    // (cli#78). Returns the note a run gives once when a pending project skill's checkout has no default branch to tell,
    // which is then pushed as before; null when there is none.
    private string? HoldOffBranch(List<DiscoveredSkill> selected, List<(int Index, IReadOnlyList<SkillUploadFile> Files, string Hash)> pending, SkillPushEntry?[] entries)
    {
        string? unknown = null;
        foreach (var (index, _, _) in pending.ToList())
        {
            var skill = selected[index];
            if (skill.Scope != SkillScope.Project)
                continue;
            var branch = _branches.Of(skill.ProjectRoot ?? skill.Path);
            if (branch.Holds("project skills") is { } held)
            {
                pending.RemoveAll(p => p.Index == index);
                entries[index] = new SkillPushEntry(skill, new SkillPushOutcome(SkillPushStatus.OffDefaultBranch, null, held));
            }
            else
            {
                unknown ??= branch.Unknown("project skills");
            }
        }

        return unknown;
    }

    private static SkillPushRunFailure Failure(SessionSyncFailure failure) => failure switch
    {
        SessionSyncFailure.NotLoggedIn => SkillPushRunFailure.NotLoggedIn,
        SessionSyncFailure.SessionExpired => SkillPushRunFailure.SessionExpired,
        SessionSyncFailure.RegistryUnreachable => SkillPushRunFailure.RegistryUnreachable,
        SessionSyncFailure.Incompatible => SkillPushRunFailure.Incompatible,
        _ => SkillPushRunFailure.NoCluster,
    };

    /// <summary>What a push says when the registry lists capabilities without <c>stale-skill-push</c>.</summary>
    internal const string NoStaleProtection =
        "This registry is too old for detecting overwritten skills: a push could replace a newer version pushed from another machine without noticing.";

    // Null when the registry is reachable, speaks this CLI's API, and has what pushing `pushing` needs; a failure that stops
    // the run otherwise, or a result carrying only a warning when --force pushes to a registry without stale protection.
    // A registry that lists no capabilities predates the list and is pushed to as before: it ignores what it does not know.
    private async Task<SkillPushRunResult?> CheckRegistryAsync(
        Uri registry, IReadOnlyList<DiscoveredSkill> pushing, bool force, CancellationToken cancellationToken)
    {
        // A registry without project skills would file a project skill as global, so it is refused rather than asked.
        var check = pushing.Any(s => s.Scope == SkillScope.Project)
            ? await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Skills, RegistryCapability.ProjectSkills, RegistryCapability.Projects)
            : await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Skills);
        if (!check.Ok)
        {
            var failure = check.Failure == RegistryCheckFailure.Unreachable ? SkillPushRunFailure.RegistryUnreachable : SkillPushRunFailure.Incompatible;
            return SkillPushRunResult.Fail(failure, check.Detail, registry);
        }

        if (pushing.Count == 0 || check.Supports(RegistryCapability.StaleSkillPush) != CapabilitySupport.Missing)
            return null;

        // Without stale protection the registry stores whatever comes, so a push could silently replace another machine's
        // newer version. Only --force, which means "keep mine" anyway, goes ahead; the hook never forces, so it waits.
        return force
            ? new SkillPushRunResult(SkillPushRunFailure.None, null, registry, [], NoStaleProtection + " Pushed anyway (--force).")
            : SkillPushRunResult.Fail(SkillPushRunFailure.Incompatible, NoStaleProtection + " Update the registry, or push with --force to overwrite anyway.", registry);
    }

    // Whether the registry's list carries each removed skill's version hashes, so an unsynced copy can be recognised.
    private async Task<bool> SendsRemovedHashesAsync(Uri registry, CancellationToken cancellationToken) =>
        (await _capabilities.RequireAsync(registry, cancellationToken)).Supports(RegistryCapability.SkillTombstoneHashes) == CapabilitySupport.Listed;

    // Recognises each pending copy that no sync record vouches for but whose content is a version of a skill deleted or
    // renamed in its scope (RegistrySkillList.CopiesOf). It is recorded as having synced that version, which is what it
    // is, so every later run treats it like any other copy of a removed skill; then it is reported rather than uploaded,
    // or, with --force, restored on purpose as a new skill. A project skill's folder is resolved only when a removed skill
    // of some project matches it, so a never-synced copy of a new skill costs no extra request.
    private async Task MatchUnsyncedAsync(
        Uri registry, string accessToken, IReadOnlyList<DiscoveredSkill> selected, List<(int Index, IReadOnlyList<SkillUploadFile> Files, string Hash)> pending,
        SkillPushEntry?[] entries, HashSet<int> gone, RegistrySkillList list, Dictionary<string, (bool Known, Guid? Id)> heres, bool force,
        IReadOnlyDictionary<int, SyncStateAnswer> answers, CancellationToken cancellationToken)
    {
        foreach (var (index, files, hash) in pending.ToList())
        {
            var skill = selected[index];
            if (Synced(registry, skill) is not null)
                continue;

            RegistryRemovedSkill removal;
            int version;
            if (answers.TryGetValue(index, out var answer))
            {
                // The registry recognised the copy (or not); its scope is the folder's project the question named.
                if (answer is not { State: RegistrySyncState.CopyOfRemoved, CopyOfVersion: { } of })
                    continue;
                var scope = skill.Scope == SkillScope.Project ? heres[skill.ProjectRoot ?? skill.Path].Id : null;
                (removal, version) = (new RegistryRemovedSkill(skill.Name, scope, answer.LastVersion ?? of, answer.RenamedTo), of);
            }
            else
            {
                var matches = list.CopiesOf(skill.Name, SkillFileReader.RegistryHash(files)).ToList();
                if (matches.Count == 0)
                    continue;

                Guid? scope = null;
                if (skill.Scope == SkillScope.Project)
                {
                    if (!matches.Any(m => m.Removal.ProjectId is not null))
                        continue;
                    var here = await FolderProjectAsync(registry, accessToken, skill, heres, cancellationToken);
                    if (here.Id is not { } id)
                        continue;
                    scope = id;
                }

                if (matches.FirstOrDefault(m => m.Removal.ProjectId == scope) is not { Removal: { } found, Version: var at })
                    continue;
                (removal, version) = (found, at);
            }

            _ledger.Record(registry, skill.Path, new SkillLedgerEntry(hash, version, removal.Name, removal.ProjectId));
            // What the registry answers for the copy now that it is recorded at that version: removed, and not edited since.
            _answers.Learned(registry,
                SkillSyncQuestions.For(removal.Name, removal.ProjectId, version, SkillFileReader.RegistryHash(files), skill.Scope == SkillScope.Project, removal.ProjectId),
                new SyncStateAnswer(RegistrySyncState.Removed, Edited: false, LastVersion: removal.LastVersion, RenamedTo: removal.RenamedTo));
            if (force)
            {
                gone.Add(index);
                continue;
            }

            pending.RemoveAll(p => p.Index == index);
            entries[index] = new SkillPushEntry(skill, new SkillPushOutcome(SkillPushStatus.Removed, removal.LastVersion,
                UnsyncedCopyMessage(skill.Name, removal, version), removal.ProjectId, RenamedTo: removal.RenamedTo));
        }
    }

    // Why a copy with no sync record that equals a version of a removed skill was not backed up, and the way out.
    internal static string UnsyncedCopyMessage(string name, RegistryRemovedSkill removal, int version)
    {
        var same = $"This copy has no sync record here, but it is identical to v{version} of '{name}'";
        return removal.RenamedTo is { } renamedTo
            ? $"{same}, which was renamed to '{renamedTo}' in the registry (at v{removal.LastVersion}). It was not uploaded under the old name. " +
              $"`protostar skills pull` renames this copy to '{renamedTo}'."
            : $"{same}, which was deleted from the registry (at v{removal.LastVersion}). It was not uploaded again. " +
              $"Run {ShellWord.Inline($"protostar skills push {name} --force")} to restore it, or remove this copy.";
    }

    // The ledger's record of this copy when it vouches for the copy's registry skill; null when it never synced as it.
    private SkillLedgerEntry? Synced(Uri registry, DiscoveredSkill skill) =>
        _ledger.Get(registry, skill.Path) is { } recorded && Vouches(recorded, skill) ? recorded : null;

    // Which project the folder of a project skill is in, asked once per folder per run (POST /v1/projects/resolve, which
    // changes nothing). Not known when the registry cannot say; Id is null for a folder with no project yet.
    private async Task<(bool Known, Guid? Id)> FolderProjectAsync(
        Uri registry, string accessToken, DiscoveredSkill skill, Dictionary<string, (bool Known, Guid? Id)> asked, CancellationToken cancellationToken)
    {
        var folder = skill.ProjectRoot ?? skill.Path;
        if (asked.TryGetValue(folder, out var known))
            return known;
        var project = ProjectOf(skill)!;
        var resolved = await _projects.ResolveProjectAsync(registry, accessToken, project.MachineId, project.Facts, cancellationToken);
        return asked[folder] = resolved.Ok ? (true, resolved.Value!.ProjectId) : (false, null);
    }

    // The hook's half of LinkedSkillCopy: a pending project skill copy whose record names a project other than its folder's
    // is pushed with no base (disowned), as the command pushes it, so the registry refuses it as changed in both places when
    // the folder's project has a skill of that name. Without the skill list the hook cannot tell the other project's name,
    // and an edited copy (the only kind the hook sends) is never still that project's. When the folder's project cannot be
    // told, the copy is not sent: its base cannot be shown to be this project's, and the next run asks again.
    private async Task SettleHookBasesAsync(
        Uri registry, string accessToken, List<DiscoveredSkill> selected, List<(int Index, IReadOnlyList<SkillUploadFile> Files, string Hash)> pending,
        SkillPushEntry?[] entries, HashSet<int> gone, Dictionary<int, string> disowned, Dictionary<string, (bool Known, Guid? Id)> heres,
        CancellationToken cancellationToken)
    {
        foreach (var (index, _, hash) in pending.ToList())
        {
            var skill = selected[index];
            if (skill.Scope != SkillScope.Project || gone.Contains(index) || Synced(registry, skill) is not { ProjectId: not null } recorded)
                continue;

            var here = await FolderProjectAsync(registry, accessToken, skill, heres, cancellationToken);
            if (!here.Known)
            {
                pending.RemoveAll(p => p.Index == index);
                entries[index] = new SkillPushEntry(skill, Unchecked(recorded));
            }
            else if (LinkedSkillCopy.NamesOtherProject(recorded, here.Id))
            {
                disowned[index] = LinkedSkillCopy.WhyNotStill(recorded, hash, []);
            }
        }
    }

    // A copy not sent because the registry could not say which project its folder is in, so its recorded base went unchecked.
    private static SkillPushOutcome Unchecked(SkillLedgerEntry recorded) =>
        new(SkillPushStatus.Failed, null,
            $"Could not tell which project this folder is in now, so this copy's base (v{recorded.Version ?? 0}, recorded against the project it last synced in) " +
            "could not be checked against it. Nothing was sent; the next push tries again.");

    // The registry's removal of the skill this copy last synced as, when the copy came from it (RegistrySkillList.RemovalOf).
    // The registry's answer about the copy says it, when it was asked (SkillSyncQuestions.Removal).
    private RegistryRemovedSkill? Removal(Uri registry, DiscoveredSkill skill, RegistrySkillList list, SyncStateAnswer? answer) =>
        Synced(registry, skill) is not { } recorded ? null
        : answer is not null ? SkillSyncQuestions.Removal(answer, recorded.Name ?? skill.Name, recorded.ProjectId)
        : list.RemovalOf(recorded.Name ?? skill.Name, recorded.ProjectId, recorded.Version);

    // Asks the registry, in one request, about every copy in `settling` as SkillSyncQuestions describes it, and returns each
    // copy's answer as its sync record says it synced, or as never synced when no record vouches for it. A project skill's
    // folder is resolved first (once per folder); a copy whose folder cannot be resolved is not asked about. Empty from a
    // registry without sync-state, which is not asked anything, so nothing more is resolved for it either.
    private async Task<IReadOnlyDictionary<int, SyncStateAnswer>> AskAsync(
        Uri registry, string accessToken, IReadOnlyList<DiscoveredSkill> selected, IEnumerable<(int Index, IReadOnlyList<SkillUploadFile> Files, string Hash)> settling,
        Dictionary<string, (bool Known, Guid? Id)> heres, CancellationToken cancellationToken)
    {
        if (!await _answers.DecidesAsync(registry, cancellationToken))
            return new Dictionary<int, SyncStateAnswer>();

        var copies = new List<(int Index, SyncStateQuestion Question)>();
        var questions = new List<SyncStateQuestion>();
        foreach (var (index, files, _) in settling)
        {
            var skill = selected[index];
            var inProject = skill.Scope == SkillScope.Project;
            Guid? folder = null;
            if (inProject)
            {
                var here = await FolderProjectAsync(registry, accessToken, skill, heres, cancellationToken);
                if (!here.Known)
                    continue;
                folder = here.Id;
            }

            var registryHash = SkillFileReader.RegistryHash(files);
            var recorded = _ledger.Get(registry, skill.Path);
            questions.AddRange(SkillSyncQuestions.AllFor(recorded, skill.Name, registryHash, inProject, folder));
            var question = Synced(registry, skill) is { } synced
                ? SkillSyncQuestions.Recorded(synced, skill.Name, registryHash, inProject, folder)
                : SkillSyncQuestions.Unsynced(skill.Name, registryHash, inProject, folder);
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

    // An edited copy of a removed skill: nothing is uploaded, and the refusal is recorded like a stale one, so the hook does
    // not send the same content again and a new skill that later takes the name shows as changed here and in the registry.
    private SkillPushOutcome RefuseRemoved(Uri registry, DiscoveredSkill skill, string hash, RegistryRemovedSkill removal)
    {
        var recorded = Synced(registry, skill)!;
        _ledger.Record(registry, skill.Path, recorded with
        {
            RefusedHash = hash, RefusedVersion = removal.LastVersion, RefusedAsRemoved = true, RefusedRenamedTo = removal.RenamedTo,
        });
        return new SkillPushOutcome(SkillPushStatus.Removed, removal.LastVersion,
            RemovedMessage(skill.Name, removal, edited: true), recorded.ProjectId, RenamedTo: removal.RenamedTo);
    }

    // Whether the registry skill this copy last synced as (its name and project, from the ledger) is in the registry's
    // list. A copy that never synced has nothing to lose, so it counts as present. The list holds every project's
    // skills, so a skill of another project is never mistaken for this one, and a skill that a link moved to another
    // project is followed there (MovedSkillLedger) rather than treated as deleted.
    // The registry's answer about the copy, when it was asked, says so instead, and names where a link moved it.
    private async Task<bool> StillInRegistryAsync(
        Uri registry, string accessToken, DiscoveredSkill skill, IReadOnlyList<RegistrySkill> skills, SyncStateAnswer? answer, CancellationToken cancellationToken)
    {
        if (Synced(registry, skill) is not { } recorded)
            return true;

        if (answer is not null)
        {
            if (answer is { State: RegistrySyncState.MovedToProject, Current: { } moved } && recorded.ProjectId != moved.ProjectId)
                _ledger.Record(registry, skill.Path, recorded with { ProjectId = moved.ProjectId });
            return SkillSyncQuestions.StillThere(answer);
        }

        // A skill of that name whose versions start after this copy's is a new skill that reused the name, not this one.
        var name = recorded.Name ?? skill.Name;
        if (skills.Any(s => s.ProjectId == recorded.ProjectId && string.Equals(s.Name, name, StringComparison.Ordinal) &&
                            !(recorded.Version is { } synced && synced >= 1 && synced < s.FirstVersion)))
            return true;

        foreach (var moved in skills.Where(s => s.ProjectId is not null && s.ProjectId != recorded.ProjectId && string.Equals(s.Name, name, StringComparison.Ordinal)))
        {
            var followed = await MovedSkillLedger.FollowAsync(_registry, _ledger, registry, accessToken, skill.Path, recorded with { Name = name }, moved, skills, cancellationToken);
            if (followed?.ProjectId == moved.ProjectId)
                return true;
        }

        return false;
    }

    // Pushes one skill based on the version its copy last synced, and records the result. A stale refusal is recorded,
    // never retried; with force it is answered by pushing again based on the registry's current version, which the
    // registry has just named, so the replace is deliberate and a third push in between is still refused. A copy whose
    // registry skill is gone is pushed as a new skill, base 0, and says why: one the registry has no memory of, or, with
    // force, a removed one being restored. A refusal as a copy of a removed skill (the hook, which does not list, or a
    // removal between the list and the push) is recorded like a stale one; with force it is answered with base 0.
    private async Task<SkillPushOutcome> PushOneAsync(
        Uri registry, string accessToken, DiscoveredSkill skill, IReadOnlyList<SkillUploadFile> files, string hash, bool force, bool gone, string? disowned,
        CancellationToken cancellationToken)
    {
        var syncedIn = gone ? null : Synced(registry, skill)?.ProjectId;
        var basis = gone || disowned is not null ? null : Synced(registry, skill);
        var based = basis is null ? 0 : basis.Version;
        var project = ProjectOf(skill);
        using var source = PushSource.Begin(skill.Path);

        var outcome = await _registry.PushSkillAsync(registry, accessToken, skill.Name, files, project, based, _machine.Get().Id, cancellationToken);
        var replacedCurrent = false;
        if (outcome.Status == SkillPushStatus.Removed && force)
        {
            gone = true;
            outcome = await _registry.PushSkillAsync(registry, accessToken, skill.Name, files, project, 0, _machine.Get().Id, cancellationToken);
        }
        else if (outcome is { Status: SkillPushStatus.Stale, Version: { } current } && force)
        {
            outcome = await _registry.PushSkillAsync(registry, accessToken, skill.Name, files, project, current, _machine.Get().Id, cancellationToken);
            replacedCurrent = outcome.Status == SkillPushStatus.Created;
            if (replacedCurrent)
            {
                outcome = outcome with
                {
                    Message = $"Replaced v{current}, which reached the registry after this copy's {Basis(based ?? 0)}. " +
                        $"v{current} stays in its history: {ShellWord.Inline($"protostar skills pull {skill.Name} --version {current}")} gets it back.",
                };
            }
        }

        if (disowned is not null && outcome.Succeeded && !replacedCurrent)
        {
            outcome = outcome with { Message = $"{disowned}: backed it up there as a new skill." };
        }
        else if (gone && outcome.Succeeded && !replacedCurrent)
        {
            outcome = outcome with
            {
                Message = force
                    ? $"Restored: '{skill.Name}' had been deleted or renamed in the registry; pushed this copy as a new skill named '{skill.Name}'."
                    : $"'{skill.Name}' was renamed or deleted in the registry; backed it up again as '{skill.Name}'.",
            };
        }

        if (outcome.Succeeded)
        {
            // The registry files a project skill under its folder's project, which is not the one the copy last synced in
            // after an unlink. The command explains that up front (disowned); the hook, which resolves nothing, learns it here
            // from the push's answer, so its line and log can name where the copy went (cli#129).
            if (syncedIn is { } left && outcome.ProjectId is { } filed && left != filed)
                outcome = outcome with { LeftProject = left };
            _ledger.Record(registry, skill.Path, new SkillLedgerEntry(hash, outcome.Version, skill.Name, outcome.ProjectId));
            if (outcome.Version is { } pushed)
                _answers.Learned(registry, SkillSyncQuestions.For(skill.Name, outcome.ProjectId, pushed, SkillFileReader.RegistryHash(files), inProject: false, null),
                    new SyncStateAnswer(RegistrySyncState.UpToDate, Edited: false));
        }
        else if (outcome.Status == SkillPushStatus.Stale)
        {
            var entry = basis ?? new SkillLedgerEntry(string.Empty, 0, skill.Name, outcome.ProjectId);
            _ledger.Record(registry, skill.Path, entry with { RefusedHash = hash, RefusedVersion = outcome.Version, RefusedAsRemoved = false, RefusedRenamedTo = null });
            outcome = outcome with { Message = StaleMessage(based ?? 0, outcome.Version, syncedElsewhere: disowned is not null) };
        }
        else if (outcome.Status == SkillPushStatus.Removed && basis is not null)
        {
            // Only a push that named a base from 1 up is refused this way, so the copy has a record.
            _ledger.Record(registry, skill.Path, basis with
            {
                RefusedHash = hash, RefusedVersion = outcome.Version, RefusedAsRemoved = true, RefusedRenamedTo = outcome.RenamedTo,
            });
            outcome = outcome with { Message = RemovedMessage(skill.Name, new RegistryRemovedSkill(skill.Name, outcome.ProjectId, outcome.Version ?? 0, outcome.RenamedTo), edited: true) };
        }

        return outcome;
    }

    // Keep both: pushes the copy as a new registry skill named newName (its SKILL.md name rewritten to match), then
    // renames the local copy the same way, so the original name is free here for the registry's version of it.
    // Base 0: newName must be a new skill, so an existing skill of that name is refused, never overwritten.
    private async Task<SkillPushOutcome> PushAsAsync(
        Uri registry, string accessToken, DiscoveredSkill skill, IReadOnlyList<SkillUploadFile> files, string newName, CancellationToken cancellationToken)
    {
        var (renamed, _) = SkillChangeService.RenameInManifest(files, newName);
        var outcome = await _registry.PushSkillAsync(registry, accessToken, newName, renamed, ProjectOf(skill), 0, _machine.Get().Id, cancellationToken);
        if (outcome.Status == SkillPushStatus.Stale)
            return new SkillPushOutcome(SkillPushStatus.Refused, null, $"The registry already has a skill named '{newName}' with other content, so nothing was pushed. Choose another name.");
        if (!outcome.Succeeded)
            return outcome;

        var (path, _, note) = SkillChangeService.RenameCopy(skill.Path, skill.Name, newName);
        if (path != skill.Path)
            _ledger.Forget(registry, skill.Path);

        string hash;
        try
        {
            hash = SkillFileReader.Hash(SkillFileReader.Read(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            hash = SkillFileReader.Hash(renamed);
        }

        _ledger.Record(registry, path, new SkillLedgerEntry(hash, outcome.Version, newName, outcome.ProjectId));
        var message = $"Pushed as '{newName}' and renamed here to {path}. {ShellWord.Inline($"protostar skills pull {skill.Name}")} installs the registry's '{skill.Name}' beside it.";
        return outcome with { Message = note is null ? message : $"{message} Note: {note}." };
    }

    // Why --as cannot go ahead: it pushes exactly one local skill under a name the registry can use.
    private static string? AsProblem(IReadOnlyList<string> names, IReadOnlyList<DiscoveredSkill> selected, string newName)
    {
        if (names.Count != 1)
            return "--as pushes one skill under a new name: name exactly one skill.";
        if (selected.Count != 1)
            return $"'{names[0]}' matches {selected.Count} local skills (a personal and a project skill, or several harnesses). Narrow it with --personal-only, --harness or --project.";
        if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(['/', '\\']) >= 0)
            return $"'{newName}' cannot name a skill: it must not be blank or contain '/' or '\\'.";
        if (string.Equals(newName, selected[0].Name, StringComparison.Ordinal))
            return $"'{newName}' is already this skill's name. --as takes a different one.";
        return null;
    }

    // What already answers to newName in the scope of the skill being renamed, on this machine: another skill of that
    // name or in a folder of that name, or any folder of that name beside it (which the rename would move into). Null when free.
    private static string? LocalHolder(DiscoveredSkill skill, string newName, IReadOnlyList<DiscoveredSkill> local)
    {
        foreach (var other in local.Where(s => s.Path != skill.Path && SameScope(s, skill)))
        {
            if (string.Equals(other.Name, newName, StringComparison.OrdinalIgnoreCase))
                return $"the {Describe(other.Scope)} skill at {other.Path} is called '{other.Name}'";
            if (string.Equals(Path.GetFileName(other.Path), newName, StringComparison.OrdinalIgnoreCase))
                return $"the {Describe(other.Scope)} skill '{other.Name}' is in a folder named '{Path.GetFileName(other.Path)}' ({other.Path})";
        }

        try
        {
            var parent = Path.GetDirectoryName(skill.Path);
            if (parent is not null && Directory.Exists(parent) &&
                new DirectoryInfo(parent).EnumerateFileSystemInfos().FirstOrDefault(e => string.Equals(e.Name, newName, StringComparison.OrdinalIgnoreCase)) is { } entry)
            {
                return $"{entry.FullName} already exists beside it";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"the folder beside it could not be checked for '{newName}' ({ex.Message})";
        }

        return null;
    }

    // The registry's skill names, live and removed, in the scope of the skill being renamed: its project's (or none when
    // the folder has no project yet), or the global ones.
    private async Task<RegistryNames> RegistryNamesAsync(Uri registry, string accessToken, DiscoveredSkill skill, CancellationToken cancellationToken)
    {
        Guid? projectId = null;
        if (ProjectOf(skill) is { } project)
        {
            var resolved = await _projects.ResolveProjectAsync(registry, accessToken, project.MachineId, project.Facts, cancellationToken);
            if (!resolved.Ok)
                return new RegistryNames(null, [], [], SkillPushRunResult.Fail(SkillPushRunFailure.ListFailed, resolved.Error, registry));
            if (resolved.Value!.ProjectId is not { } id)
                return new RegistryNames(null, [], [], null);
            projectId = id;
        }

        var list = await _registry.ListSkillsAsync(registry, accessToken, cancellationToken);
        if (list.Skills is not { } skills)
            return new RegistryNames(projectId, [], [], await CheckRegistryAsync(registry, [], force: false, cancellationToken) ?? SkillPushRunResult.Fail(SkillPushRunFailure.ListFailed, list.Error, registry));

        return new RegistryNames(
            projectId,
            skills.Where(s => s.ProjectId == projectId).ToList(),
            (list.Removed ?? []).Where(r => r.ProjectId == projectId).ToList(),
            null);
    }

    // What answers to newName in the registry's scope: a skill, or a removed one whose copies may still be about. Null when free.
    private static string? RegistryHolder(string newName, RegistryNames names)
    {
        var where = names.ProjectId is null ? "personal skill" : "skill in this project";
        if (names.Skills.FirstOrDefault(s => string.Equals(s.Name, newName, StringComparison.OrdinalIgnoreCase)) is { } live)
            return $"the registry already has a {where} named '{live.Name}'";
        if (names.Removed.FirstOrDefault(r => string.Equals(r.Name, newName, StringComparison.OrdinalIgnoreCase)) is { } removed)
        {
            var how = removed.RenamedTo is { } renamedTo ? $"renamed to '{renamedTo}'" : "deleted";
            return $"the registry had a {where} named '{removed.Name}' ({how} at v{removed.LastVersion}), and copies of it may still be synced under that name";
        }

        return null;
    }

    // Why --as cannot use newName, with a free name to try instead: the first of newName-2, newName-3, ... that nothing
    // here, and nothing in the registry when it was asked, answers to.
    private static string Taken(string newName, string holder, DiscoveredSkill skill, IReadOnlyList<DiscoveredSkill> local, RegistryNames? names)
    {
        var suggestion = Enumerable.Range(2, 98).Select(n => $"{newName}-{n}")
            .FirstOrDefault(candidate => LocalHolder(skill, candidate, local) is null && (names is null || RegistryHolder(candidate, names) is null));
        var instead = suggestion is null ? "Choose another name." : $"Choose another name, such as '{suggestion}'.";
        return $"'{newName}' is already taken: {holder}. Nothing was pushed or changed. {instead}";
    }

    private static bool SameScope(DiscoveredSkill a, DiscoveredSkill b) =>
        a.Scope == b.Scope && (a.Scope == SkillScope.Global || string.Equals(
            a.ProjectRoot is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(a.ProjectRoot)),
            b.ProjectRoot is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(b.ProjectRoot)),
            StringComparison.Ordinal));

    private static string Describe(SkillScope scope) => SkillsPresenter.ScopeWord(scope);

    // The registry's names in one scope (a project, or global when ProjectId is null), or the failure that stops the run.
    private sealed record RegistryNames(Guid? ProjectId, IReadOnlyList<RegistrySkill> Skills, IReadOnlyList<RegistryRemovedSkill> Removed, SkillPushRunResult? Failure);

    // A record vouches for a copy's base only when it was synced as this skill: the same scope, and the same name
    // (records from before names were kept say none). Otherwise the copy is treated as never synced (base 0).
    private static bool Vouches(SkillLedgerEntry recorded, DiscoveredSkill skill) =>
        recorded.ProjectId is not null == (skill.Scope == SkillScope.Project) &&
        (recorded.Name is null || string.Equals(recorded.Name, skill.Name, StringComparison.Ordinal));

    private static string Basis(int based) => based == 0 ? "last sync (it never synced a version)" : $"v{based}";

    // Base 0 is named by a copy with no sync record of this skill. That is not the same as never synced: a copy pulled while
    // its folder was linked elsewhere, then backed up as its own project's skill after an unlink, has none of the project it
    // is in again after a re-link (cli#129). Only the command knows which (syncedElsewhere), so the hook says what is certain.
    internal static string StaleMessage(int based, int? current, bool syncedElsewhere = false) =>
        $"Changed here and in the registry: the registry has v{current}, but " + (based != 0
            ? $"this copy is based on v{based}."
            : syncedElsewhere
                ? "this copy last synced as another project's skill, not as this project's, so it is based on none of its versions."
                : "this machine has no record of this copy being based on any of its versions.") +
        " Nothing was overwritten.";

    // Why a copy of a removed skill was not backed up, and the ways out. Pull follows a rename for an unedited copy; an
    // edited one, or a deleted skill, is the user's call: remove the copy, or restore it on purpose with --force.
    internal static string RemovedMessage(string name, RegistryRemovedSkill removal, bool edited)
    {
        var changed = edited ? "Changed here, but " : "";
        var kept = edited ? "Nothing was uploaded and your changes are kept here." : "It was not uploaded again.";
        if (removal.Replaced)
        {
            return $"{changed}'{name}' was deleted from the registry (at v{removal.LastVersion}) after this copy last synced, and a new skill named '{name}' " +
                $"has been created since. This copy is of the old one. {kept} Run {ShellWord.Inline($"protostar skills push {name} --as NEW-NAME")} to keep it as a " +
                $"separate skill, or {ShellWord.Inline($"protostar skills pull {name} --force")} to replace it with the new one.";
        }

        var dismiss = $"{ShellWord.Inline($"protostar skills dismiss {name}")} to keep it here unsynced and stop being asked";
        if (removal.RenamedTo is not { } renamedTo)
        {
            return $"{changed}'{name}' was deleted from the registry (at v{removal.LastVersion}) after this copy last synced. {kept} " +
                $"Run {ShellWord.Inline($"protostar skills push {name} --force")} to restore it{(edited ? " with your changes" : "")}, remove this copy, or run {dismiss}.";
        }

        var what = $"'{name}' was renamed to '{renamedTo}' in the registry (at v{removal.LastVersion}) after this copy last synced";
        return edited
            ? $"Changed here, but {what}. {kept} Move them into '{renamedTo}' (`protostar skills pull` installs it beside this copy, and " +
              $"`protostar skills list` gives the exact steps), then delete this copy. Or run {ShellWord.Inline($"protostar skills push {name} --force")} to keep " +
              $"this as a separate skill named '{name}', or {dismiss}."
            : $"{what}, so it was not uploaded again under the old name. `protostar skills pull` renames this copy to '{renamedTo}'.";
    }

    // The project folder a project skill is pushed as part of: the folder its project config was found in,
    // resolved the same way session backups resolve a working directory. Null for a global skill.
    private SkillProject? ProjectOf(DiscoveredSkill skill) =>
        skill.Scope == SkillScope.Project
            ? new SkillProject(_machine.Get().Id, _facts.Resolve(skill.ProjectRoot ?? skill.Path))
            : null;

    // A later skill whose name was already taken in this run, in the same scope. The registry holds one skill per
    // name in each scope, so the later copy can only be left out safely when its content is identical to the one
    // being backed up.
    private static SkillPushOutcome CompareWithFirst(DiscoveredSkill first, string? firstHash, string? hash)
    {
        var where = $"the {SkillsPresenter.ScopeWord(first.Scope)} skill at {first.Path}";
        if (firstHash is not null && firstHash == hash)
            return new SkillPushOutcome(SkillPushStatus.Skipped, null, $"Identical to {where}.");

        var why = firstHash is null || hash is null
            ? $"Could not compare it with {where}, which has the same name."
            : $"Differs from {where}, which has the same name.";
        return new SkillPushOutcome(SkillPushStatus.Conflict, null,
            $"{why} The registry holds one {SkillsPresenter.ScopeWord(first.Scope)} skill per name, so this copy was not backed up.");
    }

    // Skill names compare ignoring case, as the harness's folders do on some file systems.
    private sealed class ScopedNameComparer : IEqualityComparer<(SkillScope Scope, string Name)>
    {
        public static readonly ScopedNameComparer Instance = new();

        public bool Equals((SkillScope Scope, string Name) x, (SkillScope Scope, string Name) y) =>
            x.Scope == y.Scope && StringComparer.OrdinalIgnoreCase.Equals(x.Name, y.Name);

        public int GetHashCode((SkillScope Scope, string Name) obj) =>
            HashCode.Combine(obj.Scope, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }

    // Every discovered skill when no names were given; otherwise the skills matching each name, with
    // the first name that matched nothing reported back so the caller can say which one is missing.
    private static List<DiscoveredSkill> Select(IReadOnlyList<DiscoveredSkill> skills, IReadOnlyList<string> names, out string? missing)
    {
        missing = null;
        if (names.Count == 0)
            return skills.ToList();

        var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        missing = names.FirstOrDefault(n => !skills.Any(s => string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase)));
        return skills.Where(s => wanted.Contains(s.Name)).ToList();
    }
}
