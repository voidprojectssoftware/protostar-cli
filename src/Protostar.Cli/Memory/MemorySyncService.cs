using System.Security.Cryptography;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Memory;

/// <summary>Backs up the agent memory on this machine to the registry, and reports what is not backed up.</summary>
/// <remarks>Shared by <c>protostar memories push</c>, <c>memories status</c> and the capture hooks' background push.</remarks>
internal interface IMemorySyncService
{
    /// <summary>Uploads the memory files that changed, appeared or were deleted since the registry last confirmed them.</summary>
    Task<MemoryPushResult> PushAsync(MemoryPushRequest request, CancellationToken cancellationToken);

    /// <summary>Compares the memory on disk with the ledger, without contacting the registry.</summary>
    MemoryStatusResult Status(string? registry, string? harnessHome);

    /// <summary>The registry's memory files for every project and which machines sent each, with this machine's own files and their state.</summary>
    /// <remarks>Changes nothing, here or in the registry. Never reads or compares what two machines' versions say.</remarks>
    Task<MemoryListResult> ListAsync(MemoryListRequest request, CancellationToken cancellationToken);

    /// <summary>Writes the registry's memory into the memory folder of each local checkout of its project, never losing a local change.</summary>
    Task<MemoryPullResult> PullAsync(MemoryPullRequest request, CancellationToken cancellationToken);

    /// <summary>Starts a create or edit of one memory file: checks it can go ahead, and makes the draft to change.</summary>
    /// <remarks>
    /// The draft of an edit holds the registry's stored bytes, never the redacted text, and the project need not be checked
    /// out here. A copy on this machine with changes not pushed stops it before any draft is made.
    /// </remarks>
    Task<MemoryChangeStart> StartChangeAsync(MemoryChangeRequest request, CancellationToken cancellationToken);

    /// <summary>Sends the changed draft, based on the version downloaded, then brings this machine's unedited copies level with it.</summary>
    /// <remarks>
    /// Nothing is sent when the draft did not change. A base that is no longer current is refused, and the draft is kept.
    /// </remarks>
    Task<MemoryChangeResult> FinishChangeAsync(MemoryDraft draft, CancellationToken cancellationToken);

    /// <summary>Finds the memory file a delete names, with what its question says: how many versions it has and this machine's copies.</summary>
    /// <remarks>Changes nothing. A file already deleted (or, with <c>--all-versions</c>, already erased) stops here with nothing to ask.</remarks>
    Task<MemoryDeleteStart> FindDeleteAsync(MemoryDeleteRequest request, CancellationToken cancellationToken);

    /// <summary>Deletes the file from the registry for every machine, keeping or erasing its versions. No local file is touched.</summary>
    Task<MemoryDeleteResult> DeleteAsync(MemoryDeleteTarget target, CancellationToken cancellationToken);

    /// <summary>Moves one memory file, by id, to another project, keeping its id and versions (registry#161).</summary>
    /// <remarks>No local file is touched: each machine's next pull lets go of the old project's copy, or keeps it if it was changed there.</remarks>
    Task<MemoryMoveResult> MoveAsync(MemoryMoveRequest request, CancellationToken cancellationToken);
}

/// <summary>What to back up.</summary>
/// <param name="Registry">The <c>--registry</c> option, or <c>null</c> for the environment or default.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="SessionPath">
/// Back up only the memory of the project this session transcript ran in, as a hook names it; <c>null</c> for every
/// project folder. Found from the transcript alone, so a hook needs no <paramref name="HarnessHome"/>.
/// </param>
/// <param name="Start">
/// The folder the command runs in, or <c>null</c>. The git checkout containing it is backed up even when no transcript
/// records it, as on a machine where the repo was just cloned. Only that checkout: its subfolders are not searched.
/// </param>
internal sealed record MemoryPushRequest(string? Registry, string? HarnessHome, string? SessionPath = null, string? Start = null)
{
    /// <summary>The cluster this machine keeps to, which then decides what is pushed; <c>null</c> for a command, which takes what it is told.</summary>
    public ClusterFilter? Cluster { get; init; }
}

/// <summary>A memory folder that was not backed up, and why.</summary>
/// <param name="Folder">The harness's project folder name, for example <c>-home-me-src-repo</c>.</param>
/// <param name="Reason">Why.</param>
internal sealed record SkippedMemoryFolder(string Folder, string Reason)
{
    /// <summary>Whether the folder is a second memory folder of a checkout whose memory is backed up from another one.</summary>
    /// <remarks>Nothing is lost then, so text output leaves these out (cli#218); <c>--json</c> keeps them with this flag as their kind.</remarks>
    public bool Shared { get; init; }
}

/// <summary>A memory file over the registry's limit for one, never uploaded.</summary>
internal sealed record OversizedMemoryFile(string Path, long Size)
{
    /// <summary>The limit it is over, in bytes: the registry's when it lists <c>meta-limits</c>, else <see cref="MemorySyncService.MaxFileBytes"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Limit { get; init; } = MemorySyncService.MaxFileBytes;
}

/// <summary>A memory file kept here after it was moved to another project, with changes the registry never got.</summary>
internal sealed record MovedMemoryFile(string Path, string Project);

/// <summary>One memory folder's backup state on this machine.</summary>
/// <param name="Folder">The harness's project folder name.</param>
/// <param name="Directory">The checkout the memory belongs to: the main worktree for git, else the working directory.</param>
/// <param name="New">Files the registry has never confirmed, or that reappeared after a deletion.</param>
/// <param name="Changed">Files whose content differs from what the registry confirmed.</param>
/// <param name="Deleted">Files the registry confirmed that are gone from disk and not yet recorded as deleted.</param>
/// <param name="UpToDate">Files the registry holds as they are.</param>
/// <param name="Oversized">Files too large to back up.</param>
/// <param name="Conflicts">
/// Conflict copies still here (<see cref="MemoryIndex.IsConflictCopy"/>): another machine's version of a file this machine
/// changed too, left by a pull until the user merges it and deletes the copy. Never backed up.
/// </param>
internal sealed record MemoryFolderStatus(
    string Folder, string Directory, IReadOnlyList<string> New, IReadOnlyList<string> Changed, IReadOnlyList<string> Deleted, int UpToDate,
    IReadOnlyList<OversizedMemoryFile> Oversized, IReadOnlyList<string> Conflicts)
{
    /// <summary>
    /// Files moved to another project (registry#161) while changed here: kept, never backed up from this folder. Each with the
    /// project it went to. Not pending: the changes reach the registry only by hand, with <c>memories edit</c> in that project.
    /// </summary>
    public IReadOnlyList<MovedMemoryFile> Moved { get; init; } = [];

    public int Pending => New.Count + Changed.Count + Deleted.Count;
}

/// <summary>Every memory folder's backup state on this machine.</summary>
internal sealed record MemoryStatusResult(
    SessionSyncFailure Failure, string? Detail, Uri? Registry, IReadOnlyList<MemoryFolderStatus> Folders, IReadOnlyList<SkippedMemoryFolder> Skipped)
{
    /// <summary>True when nothing is pending and no conflict is left to resolve. Skipped folders and oversized files are reported, but backing up again would not change them.</summary>
    public bool FullySynced => Failure == SessionSyncFailure.None && Folders.All(f => f.Pending == 0 && f.Conflicts.Count == 0 && f.Moved.Count == 0);
}

/// <summary>What a push did for one memory folder.</summary>
/// <param name="Folder">The harness's project folder name.</param>
/// <param name="Directory">The checkout the memory belongs to.</param>
/// <param name="ProjectName">The registry's name for the project; <c>null</c> when nothing was sent.</param>
/// <param name="Uploaded">Files sent with new content (new to the registry, or a new version).</param>
/// <param name="Deleted">Files the registry now records as deleted on this machine.</param>
/// <param name="UpToDate">Files that needed nothing.</param>
/// <param name="Oversized">Files too large to back up.</param>
/// <param name="Error">Why the folder was not (fully) backed up; <c>null</c> on success.</param>
internal sealed record MemoryFolderOutcome(
    string Folder, string Directory, string? ProjectName, int Uploaded, int Deleted, int UpToDate, IReadOnlyList<OversizedMemoryFile> Oversized, string? Error)
{
    /// <summary>The harness memory folder backed up.</summary>
    public string MemoryFolder { get; init; } = "";

    /// <summary>Conflict copies an earlier pull left here, as in <see cref="MemoryFolderStatus"/>; never backed up.</summary>
    public IReadOnlyList<string> Conflicts { get; init; } = [];

    /// <summary>Files the registry refused because they were erased from it with every version (<c>memories delete --all-versions</c>).</summary>
    public IReadOnlyList<string> Erased { get; init; } = [];

    /// <summary>Whether this push placed a folder backed up under a stand-in before, moving its memory to <see cref="ProjectName"/>.</summary>
    public bool Placed { get; init; }
}

/// <summary>The result of a memories push.</summary>
/// <param name="Machine">This machine's name, which the registry labels the backups with.</param>
internal sealed record MemoryPushResult(
    SessionSyncFailure Failure, string? Detail, Uri? Registry, string? Machine, IReadOnlyList<MemoryFolderOutcome> Folders, IReadOnlyList<SkippedMemoryFolder> Skipped)
{
    /// <summary>True when the push went ahead and no folder failed.</summary>
    public bool Complete => Failure == SessionSyncFailure.None && Folders.All(f => f.Error is null);

    public static MemoryPushResult Fail(SessionSyncFailure failure, string? detail, Uri? registry = null) => new(failure, detail, registry, null, [], []);
}

/// <summary>Production <see cref="IMemorySyncService"/>.</summary>
/// <remarks>
/// <para>
/// <b>Which project.</b> A memory folder's project is found from the working directory a transcript in the same
/// project folder records (<see cref="IMemoryCapability.ReadWorkingDirectory"/>), resolved to facts by
/// <see cref="IProjectFactsResolver"/> and sent with the files; the registry matches them as it does a session's. The
/// folder name is never decoded (ADR 0002). Claude Code keeps a repo's memory in its main worktree's folder, while a
/// session in a linked worktree or a subfolder writes its transcript to a folder of its own, so a memory folder
/// whose own transcripts record nothing borrows a transcript from a folder whose name extends its own, but only when
/// that transcript's checkout encodes forward to exactly this folder's name. Next come the checkout the folder was
/// started in, then the checkout a pull or push recorded in the ledger (cli#180, cli#218), and last the disk: an
/// <see cref="IEncodedDirectorySearch"/> for directories that encode forward to the name, used only when exactly one
/// exists. A memory folder none of these places is never guessed: it is backed up under a stand-in project for its folder name
/// on this machine (registry ADR 0008), or, from a registry without <c>memory-stand-in</c>, skipped and reported. Once a later
/// run places it, the next push sends every file with the facts and the folder name, and the registry moves the stand-in's
/// memory to the checkout's project. A folder whose recorded checkout is no longer there is still skipped: the record says
/// whose it was, and a stand-in would file it apart from that project.
/// </para>
/// <para>
/// <b>Worktrees.</b> Every memory folder is filed under its checkout's main worktree. When two memory folders
/// resolve to the same checkout, only the one named after it is backed up, so nothing is uploaded twice.
/// </para>
/// <para>
/// <b>Cost.</b> Planning reads only the ledger and a stat of each file; a file whose size and write time match the
/// ledger is never read. Git runs once per memory folder, for its facts. The registry is contacted only when a
/// folder has something to send. A hook's push (<see cref="MemoryPushRequest.SessionPath"/>) looks at most at two
/// folders: the session's own and its main worktree's, and never searches the disk.
/// </para>
/// <para><b>Privacy.</b> Contents go only to the signed-in user's registry, and nothing here logs them: outcomes carry paths and counts.</para>
/// </remarks>
internal sealed partial class MemorySyncService : IMemorySyncService
{
    /// <summary>The largest memory file backed up, the registry's own limit, for a registry that does not list <c>meta-limits</c>.</summary>
    /// <remarks>Memory is short markdown notes; see the registry's <c>MemoryFileSizePolicy</c> for why 256 KiB. A registry that lists <c>meta-limits</c> says its own (<see cref="RegistryLimits"/>).</remarks>
    internal const int MaxFileBytes = 256 * 1024;

    /// <summary>The most files, sent and deleted together, in one request (the registry's limit), for a registry that does not list <c>meta-limits</c>.</summary>
    internal const int MaxFilesPerRequest = 100;

    /// <summary>The most content bytes in one request, before base64; keeps a request well under the registry's size limit.</summary>
    internal const int MaxBytesPerRequest = 8 * 1024 * 1024;

    // How close a file's write time may be to when its ledger entry was recorded before a matching stat stops
    // counting as unchanged. Covers coarse file system timestamps (FAT keeps two seconds).
    private static readonly TimeSpan RacyWindow = TimeSpan.FromSeconds(2);

    // Folders whose names extend a memory folder's are tried for a transcript only up to this many, so one memory
    // folder with hundreds of agent-worktree siblings costs a bounded number of git runs.
    private const int BorrowLimit = 20;

    private readonly IHarnessCatalog _catalog;
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly ITranscriptApi _machines;
    private readonly IMemoryApi _api;
    private readonly IMemoryLedger _ledger;
    private readonly IMachineIdentity _machine;
    private readonly IProjectFactsResolver _projects;
    private readonly IProjectApi _projectApi;
    private readonly IEncodedDirectorySearch _disk;

    public MemorySyncService(
        IHarnessCatalog catalog, IAccessTokenProvider tokens, IRegistryCapabilities capabilities, ITranscriptApi machines, IMemoryApi api,
        IMemoryLedger ledger, IMachineIdentity machine, IProjectFactsResolver projects, IProjectApi projectApi, IEncodedDirectorySearch disk)
    {
        _projectApi = projectApi;
        _disk = disk;
        _catalog = catalog;
        _tokens = tokens;
        _capabilities = capabilities;
        _machines = machines;
        _api = api;
        _ledger = ledger;
        _machine = machine;
        _projects = projects;
    }

    /// <inheritdoc />
    public async Task<MemoryPushResult> PushAsync(MemoryPushRequest request, CancellationToken cancellationToken)
    {
        if (!TryResolveRegistry(request.Registry, out var registry, out var detail))
            return MemoryPushResult.Fail(SessionSyncFailure.InvalidRegistry, detail);

        var (folders, skipped) = Find(registry, request.HarnessHome, request.SessionPath, request.Start);
        Session? session = null;
        var outcomes = new List<MemoryFolderOutcome>();
        foreach (var folder in folders)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            using var held = _ledger.TryLock(registry, folder.Memory.MemoryPath!);
            var plan = held is null ? null : Plan(registry, folder, RegistryLimits.Fallback);
            // Placed since a push filed it under a stand-in: every file goes, whatever changed, so the registry moves the stand-in.
            var placing = plan is not null && folder.Facts is not null && _ledger.StandIn(registry, folder.Memory.MemoryPath!) is not null;
            if (placing)
                plan = Everything(plan!);

            // A cluster names projects, and a folder nobody can place is in none of them.
            if (request.Cluster is not null && folder.Facts is null)
                continue;

            // Asked only for a folder with something to say, so a push with nothing new stays offline.
            if (request.Cluster is { } cluster && plan is not { Pending: 0, Conflicts.Count: 0, Oversized.Count: 0 })
            {
                var membership = await cluster.FolderAsync(folder.Facts!, cancellationToken);
                if (membership.Problem is { } problem)
                    return MemoryPushResult.Fail(problem.Failure, problem.InOneLine, registry);
                if (!membership.Included)
                    continue;
            }

            if (plan is null)
            {
                outcomes.Add(Outcome(folder, null, 0, 0, 0, [], "Another protostar process is backing it up."));
                continue;
            }

            var checkout = CheckoutToRecord(registry, folder);
            if (plan.Pending == 0)
            {
                // Refresh write times the ledger had wrong, so the next run need not read these files again.
                if (plan.Refreshed || checkout is not null)
                    _ledger.Save(registry, folder.Memory.MemoryPath!, plan.Entries, checkout);
                outcomes.Add(Outcome(folder, null, 0, 0, plan.UpToDate.Count, plan.Oversized, null) with { Conflicts = plan.Conflicts });
                continue;
            }

            // The network is needed from here on: connect once, lazily, so a push with nothing new stays offline.
            if (session is null)
            {
                var connected = await ConnectAsync(registry, push: true, cancellationToken);
                if (connected.Failure != SessionSyncFailure.None)
                    return MemoryPushResult.Fail(connected.Failure, connected.Detail, registry);
                session = connected.Session!;
            }

            // Planned offline with the CLI's own limits, so a push with nothing new asks nothing; once the registry is asked
            // anyway, a file size limit it says is different plans the folder again by it.
            var limits = await LimitsAsync(registry, cancellationToken);
            if (limits.MemoryFileBytes != RegistryLimits.Fallback.MemoryFileBytes)
            {
                plan = Plan(registry, folder, limits);
                if (placing)
                    plan = Everything(plan);
            }

            // A registry that cannot take a stand-in would refuse a push without facts: skip it as before, with the reason it had.
            if (folder.Facts is null && !await TakesStandInsAsync(registry, cancellationToken))
            {
                skipped.Add(new SkippedMemoryFolder(folder.Memory.Name, folder.Unplaced!));
                continue;
            }

            outcomes.Add(await UploadAsync(registry, session, folder, plan, checkout, placing, limits, cancellationToken) with { Conflicts = plan.Conflicts });
        }

        return new MemoryPushResult(SessionSyncFailure.None, null, registry, _machine.Get().Name, outcomes, skipped);
    }

    /// <inheritdoc />
    public MemoryStatusResult Status(string? registryOption, string? harnessHome)
    {
        if (!TryResolveRegistry(registryOption, out var registry, out var detail))
            return new MemoryStatusResult(SessionSyncFailure.InvalidRegistry, detail, null, [], []);

        var (folders, skipped) = Find(registry, harnessHome, null, null);
        var statuses = folders.Select(folder =>
        {
            var plan = Plan(registry, folder, RegistryLimits.Fallback);
            return new MemoryFolderStatus(
                folder.Memory.Name, folder.Directory,
                [.. plan.Send.Where(s => s.IsNew).Select(s => s.Path)],
                [.. plan.Send.Where(s => !s.IsNew).Select(s => s.Path)],
                plan.Delete, plan.UpToDate.Count, plan.Oversized, plan.Conflicts) { Moved = plan.Moved };
        }).ToList();
        return new MemoryStatusResult(SessionSyncFailure.None, null, registry, statuses, skipped);
    }

    // ── finding memory folders and their projects ─────────────────────────────────

    /// <summary>A memory folder and the checkout it belongs to, or no checkout when nobody can place it.</summary>
    /// <param name="Facts">The checkout's facts; <c>null</c> for a folder backed up under a stand-in (registry ADR 0008).</param>
    private sealed record MemoryFolder(HarnessProjectFolder Memory, ProjectFacts? Facts)
    {
        /// <summary>Why nobody can place the folder, which is the reason it is skipped from a registry that cannot take a stand-in.</summary>
        public string? Unplaced { get; init; }

        /// <summary>The main worktree for git, else the folder git was run in: what memory is filed under. For a stand-in, the folder's name.</summary>
        public string Directory => Facts is null ? Memory.Name : Facts.MainWorktree ?? Facts.Directory;

        /// <summary>The folder as a push names it, for a stand-in or for placing one.</summary>
        public MemoryHarnessFolder HarnessFolder => new(Memory.Harness, Memory.Name);
    }

    private (List<MemoryFolder> Folders, List<SkippedMemoryFolder> Skipped) Find(Uri registry, string? harnessHome, string? sessionPath, string? start)
    {
        var found = new List<MemoryFolder>();
        var skipped = new List<SkippedMemoryFolder>();
        foreach (var harness in _catalog.All)
        {
            if (harness is not IMemoryCapability memory)
                continue;
            if (sessionPath is not null)
                found.AddRange(FindForSession(memory, sessionPath));
            else if (harness.TryLocate(harnessHome, out var location))
                FindAll(registry, memory, location, start, found, skipped);
        }

        // Worktrees share their main worktree's memory folder; a second memory folder of the same checkout is not sent.
        var chosen = new List<MemoryFolder>();
        foreach (var group in found.GroupBy(f => (f.Memory.Harness, f.Directory)))
        {
            var memory = (IMemoryCapability)_catalog.ById(group.Key.Harness)!;
            var keep = group.FirstOrDefault(f => f.Memory.Name == memory.ProjectFolderName(f.Directory))
                ?? group.OrderBy(f => f.Memory.Name, StringComparer.Ordinal).First();
            chosen.Add(keep);
            skipped.AddRange(group.Where(f => f != keep).Select(f =>
                new SkippedMemoryFolder(f.Memory.Name, $"{f.Directory} shares one memory folder; it is backed up from {keep.Memory.Name}.") { Shared = true }));
        }

        return ([.. chosen.OrderBy(f => f.Memory.Name, StringComparer.Ordinal)], skipped);
    }

    private void FindAll(Uri registry, IMemoryCapability memory, HarnessLocation location, string? start, List<MemoryFolder> found, List<SkippedMemoryFolder> skipped)
    {
        var all = memory.LocateProjectFolders(location);
        foreach (var folder in all.Where(f => f.MemoryPath is not null))
        {
            if (memory.ReadWorkingDirectory(folder) is { } directory)
            {
                found.Add(new MemoryFolder(folder, _projects.Resolve(directory)));
                continue;
            }

            var borrowed = all
                .Where(f => f != folder && f.Name.StartsWith(folder.Name + "-", StringComparison.Ordinal))
                .Take(BorrowLimit)
                .Select(f => memory.ReadWorkingDirectory(f) is { } d ? _projects.Resolve(d) : null)
                .FirstOrDefault(facts => facts is not null && memory.ProjectFolderName(facts.MainWorktree ?? facts.Directory) == folder.Name);
            // A pull into a fresh checkout makes a memory folder no transcript accounts for yet; the checkout we are in does,
            // by the same forward encoding a borrowed transcript needs.
            if (borrowed is null && StartCheckout(start) is { } here && memory.ProjectFolderName(here.MainWorktree ?? here.Directory) == folder.Name)
                borrowed = here;
            if (borrowed is not null)
            {
                found.Add(new MemoryFolder(folder, borrowed));
                continue;
            }

            // After any transcript: the checkout a pull or push recorded for the folder, if it is still that checkout.
            var recorded = Recorded(registry, memory, folder);
            if (recorded.Facts is not null)
            {
                found.Add(new MemoryFolder(folder, recorded.Facts));
                continue;
            }

            // The record names a checkout that moved, went or was replaced: whatever the disk holds at that name now is not
            // the checkout this memory was for, so the disk is not asked.
            if (recorded.Gone is { } gone)
            {
                skipped.Add(new SkippedMemoryFolder(folder.Name, $"It was backed up or pulled for {gone}, which is no longer that checkout, so its project is unknown."));
                continue;
            }

            // Last: the transcripts were cleaned up (Claude Code deletes them, never memory), so look for the directory itself.
            var disk = _disk.Find(folder.Name, memory.ProjectFolderName);
            if (disk.Only is { } onDisk)
                found.Add(new MemoryFolder(folder, _projects.Resolve(onDisk)));
            else
                found.Add(new MemoryFolder(folder, null)
                {
                    Unplaced = disk.Directories.Count > 1
                        ? $"Its name fits {Either(disk.Directories)}, so its project is unknown."
                        : "No transcript records the folder it belongs to, so its project is unknown.",
                });
        }
    }

    private static string Either(IReadOnlyList<string> directories) =>
        directories.Count == 2 ? $"both {directories[0]} and {directories[1]}" : $"{string.Join(", ", directories.SkipLast(1))} and {directories[^1]}";

    // The checkout a pull or push recorded for the folder, with its facts as they are now; or, when it is no longer there or
    // no longer the same repo, only its path. Neither when none was recorded (a folder synced before cli#180 or #218, or never).
    private (ProjectFacts? Facts, string? Gone) Recorded(Uri registry, IMemoryCapability memory, HarnessProjectFolder folder)
    {
        if (_ledger.Checkout(registry, folder.MemoryPath!) is not { } checkout)
            return (null, null);
        // Resolving a folder that is gone would answer for the nearest folder above it, which IsStill would refuse anyway.
        if (!Directory.Exists(checkout.Directory))
            return (null, checkout.Directory);
        var facts = _projects.Resolve(checkout.Directory);
        return checkout.IsStill(facts) && memory.ProjectFolderName(checkout.Directory) == folder.Name ? (facts, null) : (null, checkout.Directory);
    }

    // The checkout to record for a folder a push resolved, by whatever route, so it keeps resolving once its transcripts are
    // deleted; null when the ledger already holds it, or when Recorded could never use it: outside git, a checkout IsStill
    // cannot recognise, or one the folder is not named after (a worktree's own folder, which shares its main one's memory).
    private MemoryCheckout? CheckoutToRecord(Uri registry, MemoryFolder folder)
    {
        var memory = (IMemoryCapability)_catalog.ById(folder.Memory.Harness)!;
        if (folder.Facts is null || MemoryCheckout.Of(folder.Facts) is not { } now || !now.IsStill(folder.Facts) || memory.ProjectFolderName(now.Directory) != folder.Memory.Name)
            return null;
        return _ledger.Checkout(registry, folder.Memory.MemoryPath!) is { } had && had.IsStill(folder.Facts) ? null : now;
    }

    // The facts of the git checkout containing `start`; null outside git, where a folder is no project's checkout.
    private ProjectFacts? StartCheckout(string? start) =>
        start is not null && _projects.Resolve(start) is { IsGit: true } facts ? facts : null;

    // The session's own project folder, and its checkout's main worktree folder beside it, whichever have memory.
    private IEnumerable<MemoryFolder> FindForSession(IMemoryCapability memory, string sessionPath)
    {
        if (memory.ProjectFolderOf(sessionPath) is not { } own || memory.ReadWorkingDirectory(own) is not { } directory)
            yield break;

        var facts = _projects.Resolve(directory);
        if (own.MemoryPath is not null)
            yield return new MemoryFolder(own, facts);

        var mainName = memory.ProjectFolderName(facts.MainWorktree ?? facts.Directory);
        if (mainName == own.Name)
            yield break;
        var main = Path.Combine(Path.GetDirectoryName(own.Path)!, mainName);
        var memoryPath = Path.Combine(main, "memory");
        if (Directory.Exists(memoryPath))
            yield return new MemoryFolder(new HarnessProjectFolder(own.Harness, main, memoryPath), facts);
    }

    // ── planning ──────────────────────────────────────────────────────────────────

    private sealed record Pending(string Path, string FullPath, bool IsNew);

    /// <summary>What a folder needs, from the ledger and a stat of each file; content is read only when size or write time moved.</summary>
    /// <param name="Entries">The ledger's entries, with write times refreshed for files found unchanged by hash.</param>
    /// <param name="Refreshed">Whether <paramref name="Entries"/> differs from what the ledger holds.</param>
    private sealed record UploadPlan(
        string Root, Dictionary<string, MemoryLedgerEntry> Entries, bool Refreshed, IReadOnlyList<Pending> Send, IReadOnlyList<string> Delete,
        IReadOnlyList<string> UpToDate, IReadOnlyList<OversizedMemoryFile> Oversized, IReadOnlyList<string> Conflicts)
    {
        public IReadOnlyList<MovedMemoryFile> Moved { get; init; } = [];

        public int Pending => Send.Count + Delete.Count;
    }

    private UploadPlan Plan(Uri registry, MemoryFolder folder, RegistryLimits limits)
    {
        var root = folder.Memory.MemoryPath!;
        var entries = new Dictionary<string, MemoryLedgerEntry>(_ledger.Get(registry, root), StringComparer.Ordinal);
        var refreshed = false;
        var send = new List<Pending>();
        var upToDate = new List<string>();
        var oversized = new List<OversizedMemoryFile>();
        var conflicts = new List<string>();
        var onDisk = new HashSet<string>(StringComparer.Ordinal);
        var moved = new List<MovedMemoryFile>();

        foreach (var file in Files(root))
        {
            var path = Path.GetRelativePath(root, file).Replace('\\', '/');
            onDisk.Add(path);
            if (MemoryIndex.IsConflictCopy(path))
            {
                // Another machine's version, kept here by a pull: not this machine's learning, so never sent (MemoryIndex).
                conflicts.Add(path);
                continue;
            }

            var (size, modified) = Stat(file);
            if (size > limits.MemoryFileBytes)
            {
                oversized.Add(new OversizedMemoryFile(path, size) { Limit = limits.MemoryFileBytes });
                continue;
            }

            if (!entries.TryGetValue(path, out var entry) || entry.Deleted)
            {
                send.Add(new Pending(path, file, true));
                continue;
            }

            // Moved to another project with changes made here: sending it would file it back under this one (registry#161).
            if (entry.MovedTo is { } project)
            {
                moved.Add(new MovedMemoryFile(path, project));
                continue;
            }

            // A write in the same clock tick as the one recorded leaves size and write time alone, so a write time
            // within RacyWindow of when the entry was recorded proves nothing and the file is hashed (git's "racy clean").
            if (entry.Size == size && entry.ModifiedAt == modified && modified < entry.RecordedAt - RacyWindow)
            {
                upToDate.Add(path);
                continue;
            }

            if (entry.Size == size && SyncedHashOf(path, file) == entry.Sha256)
            {
                entries[path] = entry with { ModifiedAt = modified, RecordedAt = DateTimeOffset.UtcNow };
                refreshed = true;
                upToDate.Add(path);
                continue;
            }

            send.Add(new Pending(path, file, false));
        }

        // A moved file's copy deleted here is nothing to tell this project: it no longer has the file.
        foreach (var gone in entries.Where(e => e.Value.MovedTo is not null && !onDisk.Contains(e.Key)).Select(e => e.Key).ToList())
        {
            entries.Remove(gone);
            refreshed = true;
        }

        var delete = entries.Where(e => !e.Value.Deleted && !onDisk.Contains(e.Key)).Select(e => e.Key).Order(StringComparer.Ordinal).ToList();
        return new UploadPlan(root, entries, refreshed, send, delete, upToDate, oversized, conflicts) { Moved = moved };
    }

    // Every file of the plan to send, for the push that places a stand-in's folder: the move may renumber what the ledger holds.
    private static UploadPlan Everything(UploadPlan plan) => plan with
    {
        Send = [.. plan.Send, .. plan.UpToDate.Select(p => new Pending(p, Path.Combine(plan.Root, p), IsNew: false))],
        UpToDate = [],
    };

    // The registry's limits when it lists them, else the CLI's own; /v1/meta is read once per process.
    private async Task<RegistryLimits> LimitsAsync(Uri registry, CancellationToken cancellationToken) =>
        RegistryLimits.Of((await _capabilities.RequireAsync(registry, cancellationToken)).Meta);

    private async Task<bool> TakesWrittenAtAsync(Uri registry, CancellationToken cancellationToken) =>
        (await _capabilities.RequireAsync(registry, cancellationToken)).Supports(RegistryCapability.MemoryWrittenAt) == CapabilitySupport.Listed;

    private async Task<bool> TakesStandInsAsync(Uri registry, CancellationToken cancellationToken) =>
        (await _capabilities.RequireAsync(registry, cancellationToken)).Supports(RegistryCapability.MemoryStandIn) == CapabilitySupport.Listed;

    // ── uploading ─────────────────────────────────────────────────────────────────

    private sealed record Session(string AccessToken, Guid MachineId, bool ReadOnlyToken);

    // Sends the folder's pending files in batches; the ledger takes each batch's answer before the next is sent, so a
    // run stopped part way loses nothing and the next run sends only what is left.
    // A folder nobody can place goes with its harness folder name alone, under its stand-in; the push that places it goes with
    // both, so the registry moves the stand-in's memory, and with no bases, which name the stand-in's version numbers.
    private async Task<MemoryFolderOutcome> UploadAsync(
        Uri registry, Session session, MemoryFolder folder, UploadPlan plan, MemoryCheckout? checkout, bool placing, RegistryLimits limits,
        CancellationToken cancellationToken)
    {
        var harnessFolder = folder.Facts is null || placing ? folder.HarnessFolder : null;
        var root = folder.Memory.MemoryPath!;
        using var source = PushSource.Begin(root);
        var entries = plan.Entries;
        var uploaded = 0;
        var deleted = 0;
        var upToDate = plan.UpToDate.Count;
        var erased = new List<string>();
        string? projectName = null;
        // When each file was written here, its modification time (registry#227); a registry without the capability gets the
        // request it always did.
        var sendWrittenAt = await TakesWrittenAtAsync(registry, cancellationToken);

        foreach (var batch in Batches(plan, limits))
        {
            if (cancellationToken.IsCancellationRequested)
                return Outcome(folder, projectName, uploaded, deleted, upToDate, plan.Oversized, "Stopped part way; the rest goes next time.");

            var stats = new Dictionary<string, (long Size, DateTimeOffset Modified, string Sha256)>(StringComparer.Ordinal);
            var files = new List<MemoryUpload>();
            foreach (var pending in batch.Send)
            {
                // Stat before reading: a write after the stat leaves the ledger behind the file, so the next run looks again.
                var (_, modified) = Stat(pending.FullPath);
                byte[] read;
                try
                {
                    read = File.ReadAllBytes(pending.FullPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Gone or unreadable since planning; the next run plans it again.
                    continue;
                }

                var content = Synced(pending.Path, read);
                if (content.Length > limits.MemoryFileBytes)
                    continue;
                // The size is the file's, for the next plan's stat; the hash is of what was sent.
                stats[pending.Path] = (read.Length, modified, Convert.ToHexStringLower(SHA256.HashData(content)));
                var writtenAt = sendWrittenAt && modified != DateTimeOffset.MinValue ? modified : (DateTimeOffset?)null;
                files.Add(!placing && entries.TryGetValue(pending.Path, out var synced)
                    ? new MemoryUpload(pending.Path, content, synced.Version, synced.Id, writtenAt)
                    : new MemoryUpload(pending.Path, content, WrittenAt: writtenAt));
            }

            ApiResult<MemoryPushResponse> result;
            try
            {
                result = await PushAsync(registry, session, folder.Facts, harnessFolder, files, batch.Delete, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Outcome(folder, projectName, uploaded, deleted, upToDate, plan.Oversized, "Stopped part way; the rest goes next time.");
            }

            if (!result.Ok)
                return Outcome(folder, projectName, uploaded, deleted, upToDate, plan.Oversized, result.Error);

            var response = result.Value!;
            projectName = response.ProjectName;
            foreach (var file in response.Files)
            {
                if (file.Change == "erased" && stats.ContainsKey(file.Path))
                {
                    // Erased from the registry with every version: it will not take this file back, and the ledger keeps
                    // what it had, so the file stays listed as not backed up until it is removed or created again.
                    erased.Add(file.Path);
                    continue;
                }

                if (stats.TryGetValue(file.Path, out var stat) && file.Version is { } version)
                {
                    // A file the registry already had as it is here keeps the time a pull brought it, if one did.
                    var before = entries.GetValueOrDefault(file.Path);
                    entries[file.Path] = new MemoryLedgerEntry(
                        stat.Sha256, stat.Size, stat.Modified, version, DateTimeOffset.UtcNow, Dismissed: before?.Dismissed,
                        Id: file.Id ?? before?.Id, PulledAt: file.Change == "unchanged" && before?.Sha256 == stat.Sha256 ? before.PulledAt : null);
                    if (file.Change == "unchanged")
                        upToDate++;
                    else
                        uploaded++;
                }
                else if (entries.TryGetValue(file.Path, out var entry))
                {
                    // Also for "unknown" (a registry from before protostar-cli#47 has no copy to mark for a file this
                    // machine only pulled): the ledger must still remember the deletion, or the next pull would
                    // bring the file back.
                    entries[file.Path] = entry with { Deleted = true };
                    deleted++;
                }
            }

            _ledger.Save(registry, root, entries, checkout, folder.Facts is null ? response.ProjectId : null);
        }

        if (placing)
            _ledger.Place(registry, root);
        return Outcome(folder, projectName, uploaded, deleted, upToDate, plan.Oversized, null) with { Erased = erased, Placed = placing };
    }

    private static IEnumerable<(List<Pending> Send, List<string> Delete)> Batches(UploadPlan plan, RegistryLimits limits)
    {
        var send = new List<Pending>();
        var delete = new List<string>();
        long bytes = 0;
        foreach (var pending in plan.Send)
        {
            var size = Stat(pending.FullPath).Size;
            if (send.Count > 0 && (send.Count >= limits.MemoryFilesPerRequest || bytes + size > limits.MemoryBytesPerRequest))
            {
                yield return (send, delete);
                (send, delete, bytes) = ([], [], 0);
            }

            send.Add(pending);
            bytes += size;
        }

        foreach (var path in plan.Delete)
        {
            if (send.Count + delete.Count >= limits.MemoryFilesPerRequest)
            {
                yield return (send, delete);
                (send, delete) = ([], []);
            }

            delete.Add(path);
        }

        if (send.Count + delete.Count > 0)
            yield return (send, delete);
    }

    // Pushes, registering the machine again first when the registry has forgotten it (its database was rebuilt).
    private async Task<ApiResult<MemoryPushResponse>> PushAsync(
        Uri registry, Session session, ProjectFacts? facts, MemoryHarnessFolder? harnessFolder, List<MemoryUpload> files, List<string> deleted,
        CancellationToken cancellationToken)
    {
        var result = await _api.PushMemoryAsync(registry, session.AccessToken, session.MachineId, facts, files, deleted, harnessFolder, cancellationToken);
        if (!result.MachineUnknown)
            return result;

        var machine = _machine.Get();
        if ((await _machines.RegisterMachineAsync(registry, session.AccessToken, machine.Id, machine.Name, machine.OperatingSystem, cancellationToken)).Ok)
            _machine.MarkRegistered(registry);
        return await _api.PushMemoryAsync(registry, session.AccessToken, session.MachineId, facts, files, deleted, harnessFolder, cancellationToken);
    }

    // Push needs memory backups; pull also names memory-content. Base versions are optional: pull without history falls back to version numbers.
    private async Task<(SessionSyncFailure Failure, string? Detail, Session? Session)> ConnectAsync(
        Uri registry, bool push, CancellationToken cancellationToken, params string[] also)
    {
        var connected = await ConnectReadOnlyAsync(registry, cancellationToken, also);
        if (connected.Session is not { } session)
            return connected;
        if (push && session.ReadOnlyToken)
            return (SessionSyncFailure.ReadOnlyToken, null, null);
        // Registering is a write, so a read-only token's machine is never registered; a pull needs only its id.
        if (session.ReadOnlyToken || _machine.IsRegisteredWith(registry))
            return connected;

        var machine = _machine.Get();
        var registered = await _machines.RegisterMachineAsync(registry, session.AccessToken, machine.Id, machine.Name, machine.OperatingSystem, cancellationToken);
        if (!registered.Ok)
            return (SessionSyncFailure.RegistryUnreachable, registered.Error, null);
        _machine.MarkRegistered(registry);
        return connected;
    }

    // The sign-in and capability checks alone, without registering this machine, for a command that changes nothing.
    private async Task<(SessionSyncFailure Failure, string? Detail, Session? Session)> ConnectReadOnlyAsync(
        Uri registry, CancellationToken cancellationToken, params string[] also)
    {
        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } stored })
        {
            return (lookup.State switch
            {
                SessionState.None => SessionSyncFailure.NotLoggedIn,
                SessionState.RegistryUnreachable => SessionSyncFailure.RegistryUnreachable,
                _ => SessionSyncFailure.SessionExpired,
            }, lookup.Problem, null);
        }

        var check = await _capabilities.RequireAsync(registry, cancellationToken, [RegistryCapability.Memory, .. also]);
        if (!check.Ok)
            return (SessionSyncService.CheckFailure(check), check.Detail, null);

        return (SessionSyncFailure.None, null, new Session(stored.AccessToken, _machine.Get().Id, lookup.ReadOnly));
    }

    // ── helpers ───────────────────────────────────────────────────────────────────

    private static MemoryFolderOutcome Outcome(
        MemoryFolder folder, string? projectName, int uploaded, int deleted, int upToDate, IReadOnlyList<OversizedMemoryFile> oversized, string? error) =>
        new(folder.Memory.Name, folder.Directory, projectName, uploaded, deleted, upToDate, oversized, error) { MemoryFolder = folder.Memory.MemoryPath! };

    private static bool TryResolveRegistry(string? option, out Uri registry, out string? detail)
    {
        registry = null!;
        detail = null;
        try
        {
            registry = RegistryEndpoint.Resolve(option);
            return true;
        }
        catch (FormatException ex)
        {
            detail = ex.Message;
            return false;
        }
    }

    private static IEnumerable<string> Files(string root)
    {
        try
        {
            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static (long Size, DateTimeOffset Modified) Stat(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc) : (0, DateTimeOffset.MinValue);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (0, DateTimeOffset.MinValue);
        }
    }

    // What is synced of a memory file: all of it, except MEMORY.md's pointer lines to conflict copies (MemoryIndex).
    private static byte[] Synced(string path, byte[] content) => path == MemoryIndex.FileName ? MemoryIndex.Synced(content) : content;

    private static string? SyncedHashOf(string path, string fullPath)
    {
        if (path != MemoryIndex.FileName)
            return HashOf(fullPath);
        try
        {
            return Convert.ToHexStringLower(SHA256.HashData(MemoryIndex.Synced(File.ReadAllBytes(fullPath))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? HashOf(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexStringLower(SHA256.HashData(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
