using System.Security.Cryptography;
using System.Text;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Memory;

/// <summary>What to bring down.</summary>
/// <param name="Registry">The <c>--registry</c> option, or <c>null</c> for the environment or default.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="Scan">Folders named with <c>--scan</c>: each, and its direct subfolders, is a candidate checkout besides those transcripts record.</param>
/// <param name="Start">
/// The folder the command runs in, or <c>null</c>. The git checkout containing it is a candidate even when no transcript
/// records it, as on a machine where the repo was just cloned. Only that checkout: its subfolders are not searched.
/// </param>
internal sealed record MemoryPullRequest(string? Registry, string? HarnessHome, IReadOnlyList<string> Scan, string? Start = null)
{
    /// <summary>The cluster this machine keeps to, which then decides what is pulled; <c>null</c> for a command, which takes what it is told.</summary>
    public ClusterFilter? Cluster { get; init; }
}

/// <summary>What to know about one registry memory file after a pull.</summary>
internal enum MemoryPullNoteKind
{
    /// <summary>Changed here and on another machine since this machine last synced it; the local file is kept and the other version written beside it.</summary>
    Conflicted,

    /// <summary><c>MEMORY.md</c> changed here and on another machine; the two were merged line by line.</summary>
    Merged,

    /// <summary>Deleted here, then changed on another machine; the change wins and the file is back.</summary>
    Restored,

    /// <summary>The file is gone here but this machine's ledger knows it, so it was deleted here; not brought back.</summary>
    DeletedHere,

    /// <summary>Every machine's copy has deleted the file; not written.</summary>
    DeletedEverywhere,

    /// <summary>Another machine deleted the file; the copy here is kept.</summary>
    DeletedElsewhere,

    /// <summary><c>MEMORY.md</c> is longer than Claude Code loads into a session, so its last lines are not seen.</summary>
    IndexTooLong,

    /// <summary>The download did not match its hash, or its path would leave the memory folder or pass a symbolic link; not written.</summary>
    Refused,

    /// <summary>Moved to another project (registry#161) and unchanged here since it was synced: the copy here was removed.</summary>
    MovedAway,

    /// <summary>Moved to another project (registry#161), but changed here since it was synced: kept, and no longer backed up from here.</summary>
    MovedKept,
}

/// <summary>One file worth reporting from a pull.</summary>
/// <param name="Path">Its path within the memory folder.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Machines">
/// The other machines involved: for <see cref="MemoryPullNoteKind.DeletedElsewhere"/> those that deleted it; for
/// <see cref="MemoryPullNoteKind.Conflicted"/>, <see cref="MemoryPullNoteKind.Merged"/> and
/// <see cref="MemoryPullNoteKind.Restored"/> the one whose version arrived. Else empty.
/// </param>
/// <param name="Detail">
/// For <see cref="MemoryPullNoteKind.Conflicted"/>, the conflict copy's path; for <see cref="MemoryPullNoteKind.Merged"/>,
/// the lines added; for <see cref="MemoryPullNoteKind.IndexTooLong"/>, its length in lines; for
/// <see cref="MemoryPullNoteKind.MovedAway"/> and <see cref="MemoryPullNoteKind.MovedKept"/>, the project it moved to. Else <c>null</c>.
/// </param>
internal sealed record MemoryPullNote(string Path, MemoryPullNoteKind Kind, IReadOnlyList<string> Machines, string? Detail = null);

/// <summary>What a pull did for one local checkout.</summary>
/// <param name="ProjectName">The registry's name for the project.</param>
/// <param name="Directory">The checkout: its main worktree for git.</param>
/// <param name="MemoryFolder">The harness memory folder written to.</param>
/// <param name="Written">Files written because they were not here (new, or restored).</param>
/// <param name="Updated">Files unchanged here since this machine last synced them, updated to another machine's newer version.</param>
/// <param name="UpToDate">Files already here with the registry's content.</param>
/// <param name="Notes">Files conflicted, merged, restored, kept, refused, or deleted elsewhere, in path order.</param>
/// <param name="Error">Why the folder was not (fully) written; <c>null</c> on success.</param>
internal sealed record MemoryPullFolder(
    string ProjectName, string Directory, string MemoryFolder, int Written, int Updated, int UpToDate, IReadOnlyList<MemoryPullNote> Notes, string? Error);

/// <summary>A project with memory in the registry and no checkout on this machine.</summary>
internal sealed record MemoryPullAbsent(Guid ProjectId, string ProjectName, int Files);

/// <summary>The result of a memories pull.</summary>
/// <param name="Projects">How many projects the registry has memory for.</param>
/// <param name="Folders">One entry per local checkout written to.</param>
/// <param name="NotHere">Projects skipped because no checkout of them was found on this machine.</param>
internal sealed record MemoryPullResult(
    SessionSyncFailure Failure, string? Detail, Uri? Registry, int Projects, IReadOnlyList<MemoryPullFolder> Folders, IReadOnlyList<MemoryPullAbsent> NotHere)
{
    /// <summary>True when the pull went ahead and no folder failed. Kept files and absent projects are reported, not failures.</summary>
    public bool Complete => Failure == SessionSyncFailure.None && Folders.All(f => f.Error is null);

    /// <summary>No harness that keeps memory was found on this machine, so nothing was asked of the registry.</summary>
    public bool NoHarness { get; init; }

    /// <summary>Files written across every folder.</summary>
    public int Written => Folders.Sum(f => f.Written);

    /// <summary>Files fast-forwarded across every folder.</summary>
    public int Updated => Folders.Sum(f => f.Updated);

    public static MemoryPullResult Fail(SessionSyncFailure failure, string? detail, Uri? registry = null) => new(failure, detail, registry, 0, [], []);
}

/// <summary>The pull half of <see cref="MemorySyncService"/>.</summary>
/// <remarks>
/// <para>
/// <b>Finding a checkout.</b> The registry knows a project's facts, not where it is on this machine. Candidates are the
/// working directories recorded by transcripts under the harness root (the folders this machine has opened in the
/// harness), plus <c>--scan</c> folders and their direct subfolders, plus the checkout containing
/// <see cref="MemoryPullRequest.Start"/>. Nothing else is searched: no disk crawl. Each
/// candidate that exists is resolved to facts, grouped by main worktree, and asked of the registry with
/// <c>POST /v1/projects/resolve</c>, the same matching that files sessions; a checkout whose answer is a project with
/// memory receives that memory.
/// </para>
/// <para>
/// <b>Where it goes.</b> The memory folder is the main worktree's path encoded forward (<see cref="IMemoryCapability.MemoryFolderFor"/>),
/// created when missing. Two checkouts of one project at different paths each get the memory, as each has a memory
/// folder of its own and a session in either should start with it.
/// </para>
/// <para>
/// <b>Merging two machines.</b> The ledger entry is the base: the version this machine last synced and its hash.
/// Push sends it with each file, and the registry keeps it on the version it creates, so the registry's version
/// either builds on the base (the base is among its ancestors), is the base, is older than it, or was made in
/// parallel without it. Then:
/// <list type="bullet">
/// <item>a local file still equal to the base is fast-forwarded to a version that builds on it (the old one stays in the registry);</item>
/// <item>a local file changed as well, or any local file against a parallel version, is kept, and the other version
/// is written beside it as a conflict copy (<see cref="MemoryIndex.ConflictCopyPath"/>) with a pointer line in
/// <c>MEMORY.md</c>; no model merges anything. That version's content is remembered as dismissed
/// (<see cref="MemoryLedgerEntry.Dismissed"/>), so once this machine keeps its own file it is never written beside it again;</item>
/// <item><c>MEMORY.md</c> changed on both sides is merged as a set union of its lines (<see cref="MemoryIndex.Union"/>);</item>
/// <item>a file deleted here and changed elsewhere since comes back; one deleted here and not changed elsewhere stays deleted.</item>
/// </list>
/// A local file edited here while the registry has nothing new for it is left for the next push. A file every machine
/// deleted is not written; one another machine deleted is kept here and reported. Files are written via a temp file
/// and a move, never through a symbolic link, and only inside the memory folder. Every file written or found equal is
/// recorded in the ledger with the registry's version, so the next push does not send it back.
/// </para>
/// </remarks>
internal sealed partial class MemorySyncService
{
    /// <inheritdoc />
    public async Task<MemoryPullResult> PullAsync(MemoryPullRequest request, CancellationToken cancellationToken)
    {
        if (!TryResolveRegistry(request.Registry, out var registry, out var detail))
            return MemoryPullResult.Fail(SessionSyncFailure.InvalidRegistry, detail);

        var harnesses = new List<(IMemoryCapability Memory, HarnessLocation Location)>();
        foreach (var harness in _catalog.All)
        {
            if (harness is IMemoryCapability memory && harness.TryLocate(request.HarnessHome, out var location))
                harnesses.Add((memory, location));
        }

        if (harnesses.Count == 0)
            return new MemoryPullResult(SessionSyncFailure.None, null, registry, 0, [], []) { NoHarness = true };

        var connected = await ConnectAsync(registry, push: false, cancellationToken, RegistryCapability.MemoryContent);
        if (connected.Failure != SessionSyncFailure.None)
            return MemoryPullResult.Fail(connected.Failure, connected.Detail, registry);
        var session = connected.Session!;

        var listed = await _api.ListMemoryProjectsAsync(registry, session.AccessToken, cancellationToken);
        if (!listed.Ok)
            return MemoryPullResult.Fail(SessionSyncFailure.RegistryUnreachable, listed.Error, registry);
        var remote = listed.Value!.Where(p => request.Cluster?.HasProject(p.ProjectId) ?? true).ToList();
        if (remote.Count == 0)
            return new MemoryPullResult(SessionSyncFailure.None, null, registry, 0, [], []);

        // Which local checkout belongs to which project, asked once per checkout.
        var checkouts = Checkouts(registry, harnesses, request.Scan, request.Start);
        var byProject = new Dictionary<Guid, List<Checkout>>();
        foreach (var checkout in checkouts)
        {
            if (cancellationToken.IsCancellationRequested)
                break;
            var resolved = await _projectApi.ResolveProjectAsync(registry, session.AccessToken, session.MachineId, checkout.Facts, cancellationToken);
            if (!resolved.Ok)
                return MemoryPullResult.Fail(SessionSyncFailure.RegistryUnreachable, resolved.Error, registry);
            if (resolved.Value!.ProjectId is not { } projectId)
                continue;
            if (!byProject.TryGetValue(projectId, out var list))
                byProject[projectId] = list = [];
            list.Add(checkout);
        }

        // Telling the registry what each checkout took is a write, so a read-only token pulls without it (cli#158).
        var check = await _capabilities.RequireAsync(registry, cancellationToken);
        var recordPulls = !session.ReadOnlyToken && check.Supports(RegistryCapability.MemoryPulledCopies) == CapabilitySupport.Listed;
        // How each copy stands against the registry's version is the registry's to say when it lists memory-base-relations (registry#133).
        var askRelations = check.Supports(RegistryCapability.MemoryBaseRelations) == CapabilitySupport.Listed;
        var folders = new List<MemoryPullFolder>();
        var notHere = new List<MemoryPullAbsent>();
        foreach (var project in remote.OrderBy(p => p.ProjectName, StringComparer.Ordinal))
        {
            if (cancellationToken.IsCancellationRequested)
                break;
            if (!byProject.TryGetValue(project.ProjectId, out var targets))
            {
                // A stand-in has no checkout anywhere: there is nothing to clone, so it is not reported as missing here.
                if (!project.StandIn)
                    notHere.Add(new MemoryPullAbsent(project.ProjectId, project.ProjectName, project.Files));
                continue;
            }

            var content = await _api.GetMemoryContentAsync(registry, session.AccessToken, project.ProjectId, cancellationToken);
            foreach (var target in targets.OrderBy(t => t.Directory, StringComparer.Ordinal))
            {
                var folder = target.Memory.MemoryFolderFor(target.Location, target.Directory);
                if (!content.Ok)
                {
                    folders.Add(new MemoryPullFolder(project.ProjectName, target.Directory, folder, 0, 0, 0, [], content.Error));
                    continue;
                }

                var movedAway = await LetGoOfMovedAsync(
                    registry, session.AccessToken, project.ProjectId, [.. content.Value!.Files.Select(f => f.Id).OfType<Guid>()], folder, cancellationToken);
                var relations = askRelations ? await RelationsAsync(registry, session.AccessToken, project.ProjectId, folder, cancellationToken) : null;
                var (written, taken) = WriteFolder(registry, session.MachineId, project.ProjectName, target, folder, content.Value!, movedAway, relations);
                folders.Add(written);
                if (!recordPulls)
                    continue;
                // So memories list names this machine as holding them (registry#101). Not worth failing a pull over: the
                // files are written, and the next pull, which finds them up to date, reports them again.
                foreach (var batch in taken.Chunk(MaxPulledPerReport))
                    await _api.RecordPulledMemoryAsync(registry, session.AccessToken, session.MachineId, project.ProjectId, target.Facts, batch, cancellationToken);
            }
        }

        // A project whose every file was moved away has no memory to list, but its checkouts here still hold the copies.
        var listedIds = listed.Value!.Select(p => p.ProjectId).ToHashSet();
        foreach (var (projectId, targets) in byProject.Where(p => !listedIds.Contains(p.Key)))
        {
            foreach (var target in targets.OrderBy(t => t.Directory, StringComparer.Ordinal))
            {
                var folder = target.Memory.MemoryFolderFor(target.Location, target.Directory);
                var movedAway = await LetGoOfMovedAsync(registry, session.AccessToken, projectId, [], folder, cancellationToken);
                if (movedAway.Count > 0)
                    folders.Add(new MemoryPullFolder(FolderName(target.Directory), target.Directory, folder, 0, 0, 0, movedAway, null));
            }
        }

        return new MemoryPullResult(SessionSyncFailure.None, null, registry, remote.Count, folders, notHere);
    }

    // ── how copies stand against the registry ─────────────────────────────────────

    /// <summary>Asks the registry how each copy this folder's ledger records stands against its file's current version.</summary>
    /// <returns>The answers by path, each with the question it answers; <c>null</c> when the request failed, so the CLI's own rules decide.</returns>
    /// <remarks>
    /// The ledger is read again under its lock when the folder is written, so an answer is used only while the entry still
    /// records the base and id it was asked with (<see cref="FolderWrite"/>). A copy the ledger has no entry for has no base
    /// and needs no asking: it is parallel either way.
    /// </remarks>
    private async Task<Dictionary<string, (MemoryRelationQuestion Question, MemoryRelationAnswer Answer)>?> RelationsAsync(
        Uri registry, string accessToken, Guid projectId, string root, CancellationToken cancellationToken)
    {
        var questions = _ledger.Get(registry, root)
            .OrderBy(e => e.Key, StringComparer.Ordinal)
            .Select(e => new MemoryRelationQuestion(e.Key, e.Value.Version, e.Value.Id))
            .ToList();
        var answers = new Dictionary<string, (MemoryRelationQuestion, MemoryRelationAnswer)>(StringComparer.Ordinal);
        foreach (var chunk in questions.Chunk(IMemoryApi.MaxRelationFiles))
        {
            var answered = await _api.GetMemoryRelationsAsync(registry, accessToken, projectId, chunk, cancellationToken);
            if (answered.Value is not { } list)
                return null;
            for (var i = 0; i < chunk.Length; i++)
                answers[chunk[i].Path] = (chunk[i], list[i]);
        }

        return answers;
    }

    // ── files moved to another project ────────────────────────────────────────────

    /// <summary>
    /// Lets go of the files this folder synced that its project no longer has because they were moved to another project by
    /// hand (registry#161), and returns a note for each.
    /// </summary>
    /// <remarks>
    /// The ledger names each file by id; one whose id the project's memory no longer has is asked of
    /// <c>GET /v1/memories/{id}</c>, which says where it is now. Filed under another project, it moved, it was not deleted:
    /// a copy unchanged since it was synced is removed, as that project's checkouts get it; one changed here is kept, marked
    /// <see cref="MemoryLedgerEntry.MovedTo"/>, and no push sends it, which would file it back under this project. A file the
    /// registry cannot place (an older registry, an erased file) is left as it was. Nothing is asked when every id is present.
    /// </remarks>
    private async Task<IReadOnlyList<MemoryPullNote>> LetGoOfMovedAsync(
        Uri registry, string accessToken, Guid projectId, HashSet<Guid> present, string root, CancellationToken cancellationToken)
    {
        var missing = _ledger.Get(registry, root)
            .Where(e => !e.Value.Deleted && e.Value.MovedTo is null && e.Value.Id is { } id && !present.Contains(id))
            .ToList();
        if (missing.Count == 0)
            return [];

        var moved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, entry) in missing)
        {
            var located = await _api.LocateMemoryFileAsync(registry, accessToken, entry.Id!.Value, cancellationToken);
            if (located.Ok && located.Value!.ProjectId != projectId)
                moved[path] = located.Value.ProjectName;
        }

        if (moved.Count == 0 || LinkAt(root) is not null)
            return [];
        using var held = _ledger.TryLock(registry, root);
        if (held is null)
            return [];

        var entries = new Dictionary<string, MemoryLedgerEntry>(_ledger.Get(registry, root), StringComparer.Ordinal);
        var notes = new List<MemoryPullNote>();
        foreach (var (path, project) in moved)
        {
            if (!entries.TryGetValue(path, out var entry) || !IsSafe(root, path, out var target))
                continue;
            if (!File.Exists(target))
            {
                entries.Remove(path);
                continue;
            }

            if (SyncedHashOf(path, target) == entry.Sha256)
            {
                try
                {
                    File.Delete(target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                entries.Remove(path);
                notes.Add(new MemoryPullNote(path, MemoryPullNoteKind.MovedAway, [], project));
            }
            else
            {
                entries[path] = entry with { MovedTo = project };
                notes.Add(new MemoryPullNote(path, MemoryPullNoteKind.MovedKept, [], project));
            }
        }

        _ledger.Save(registry, root, entries);
        return notes;
    }

    // ── finding local checkouts ───────────────────────────────────────────────────

    private sealed record Checkout(IMemoryCapability Memory, HarnessLocation Location, string Directory, ProjectFacts Facts);

    // One per harness and main worktree. A folder that no longer exists is not a checkout, so it is never resolved
    // (git would answer for the nearest folder above it instead). A checkout an earlier pull recorded is one only while it
    // is still that checkout, so a repo put in its place never receives, nor later sends, the memory meant for the old one.
    private List<Checkout> Checkouts(Uri registry, List<(IMemoryCapability Memory, HarnessLocation Location)> harnesses, IReadOnlyList<string> scan, string? start)
    {
        var scanned = scan.SelectMany(Scanned).ToList();
        if (StartCheckout(start) is not null)
            scanned.Add(start!);
        var found = new List<Checkout>();
        foreach (var (memory, location) in harnesses)
        {
            var folders = memory.LocateProjectFolders(location);
            var recorded = folders
                .Where(f => f.MemoryPath is not null)
                .Select(f => Recorded(registry, memory, f).Facts?.MainWorktree);
            var candidates = folders
                .Select(memory.ReadWorkingDirectory)
                .Concat(recorded)
                .OfType<string>()
                .Concat(scanned)
                .Distinct(StringComparer.Ordinal)
                .Where(Directory.Exists);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var candidate in candidates)
            {
                var facts = _projects.Resolve(candidate);
                var directory = facts.MainWorktree ?? facts.Directory;
                if (seen.Add(directory))
                    found.Add(new Checkout(memory, location, directory, facts));
            }
        }

        return found;
    }

    // A --scan folder and its direct subfolders that are git checkouts. No deeper.
    private static IEnumerable<string> Scanned(string folder) => CheckoutScan.Under(folder, depth: 1);

    // ── writing ───────────────────────────────────────────────────────────────────

    // The most files one report of a pull carries, as the registry accepts per request (as many as a push).
    private const int MaxPulledPerReport = 100;

    // Also returns the files the folder now holds at the registry's version, for the registry to record (registry#101).
    private (MemoryPullFolder Folder, IReadOnlyList<PulledMemoryFile> Taken) WriteFolder(
        Uri registry, Guid machineId, string projectName, Checkout checkout, string root, RemoteMemoryContent content, IReadOnlyList<MemoryPullNote> movedAway,
        Dictionary<string, (MemoryRelationQuestion Question, MemoryRelationAnswer Answer)>? relations)
    {
        var directory = checkout.Directory;
        // The memory folder and the project folder above it must be real folders: writing through a link could land anywhere.
        if ((LinkAt(root) ?? LinkAt(Path.GetDirectoryName(root)!)) is { } link)
            return (new FolderWrite(root, machineId, directory, []).Result(projectName, $"'{link}' is a symbolic link, and protostar never writes through links."), []);

        using var held = _ledger.TryLock(registry, root);
        if (held is null)
            return (new FolderWrite(root, machineId, directory, []).Result(projectName, "Another protostar process is using this memory folder."), []);

        var write = new FolderWrite(root, machineId, directory, new Dictionary<string, MemoryLedgerEntry>(_ledger.Get(registry, root), StringComparer.Ordinal), relations);
        foreach (var note in movedAway)
            write.Note(note.Path, note.Kind, null, note.Detail);
        string? error = null;
        RemoteMemoryFile? index = null;
        foreach (var file in content.Files)
        {
            var hash = SHA256.HashData(file.Content);
            if (!IsSafe(root, file.Path, out var target) || !Convert.ToHexString(hash).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                write.Note(file.Path, MemoryPullNoteKind.Refused);
                continue;
            }

            // The index goes last: it lists the conflict copies the other files may leave.
            if (file.Path == MemoryIndex.FileName)
            {
                index = file;
                continue;
            }

            try
            {
                write.Take(file, target, Convert.ToHexStringLower(hash));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = $"Could not write {file.Path}: {ex.Message}";
                break;
            }
        }

        if (error is null)
        {
            try
            {
                write.TakeIndex(index);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = $"Could not write {MemoryIndex.FileName}: {ex.Message}";
            }
        }

        // Which checkout this is, so a push from anywhere can file the folder before a transcript in it says so (cli#180).
        _ledger.Save(registry, root, write.Entries, MemoryCheckout.Of(checkout.Facts));
        return (write.Result(projectName, error), write.Taken);
    }

    /// <summary>Brings one project's registry memory into one local memory folder, keeping count of what it did.</summary>
    private sealed class FolderWrite
    {
        private readonly string _root;
        private readonly Guid _machineId;
        private readonly string _directory;
        private readonly Dictionary<string, (MemoryRelationQuestion Question, MemoryRelationAnswer Answer)>? _relations;
        private readonly List<MemoryPullNote> _notes = [];
        private readonly List<PulledMemoryFile> _taken = [];
        private int _written;
        private int _updated;
        private int _upToDate;

        public FolderWrite(
            string root, Guid machineId, string directory, Dictionary<string, MemoryLedgerEntry> entries,
            Dictionary<string, (MemoryRelationQuestion Question, MemoryRelationAnswer Answer)>? relations = null)
        {
            _root = root;
            _relations = relations;
            _machineId = machineId;
            _directory = directory;
            Entries = entries;
        }

        /// <summary>The folder's ledger entries, updated as files are taken.</summary>
        public Dictionary<string, MemoryLedgerEntry> Entries { get; }

        /// <summary>The files this folder now holds at the registry's version: written, fast-forwarded, restored or found equal.</summary>
        public IReadOnlyList<PulledMemoryFile> Taken => _taken;

        public MemoryPullFolder Result(string projectName, string? error) =>
            new(projectName, _directory, _root, _written, _updated, _upToDate, [.. _notes.OrderBy(n => n.Path, StringComparer.Ordinal)], error);

        public void Note(string path, MemoryPullNoteKind kind, IReadOnlyList<string>? machines = null, string? detail = null) =>
            _notes.Add(new MemoryPullNote(path, kind, machines ?? [], detail));

        /// <summary>Takes one memory file other than the index, by the rules in <see cref="MemorySyncService"/>'s remarks.</summary>
        public void Take(RemoteMemoryFile file, string target, string sha)
        {
            Entries.TryGetValue(file.Path, out var entry);
            if (File.Exists(target))
            {
                NoteDeletedElsewhere(file);
                var local = HashOf(target);
                if (local == sha)
                {
                    _upToDate++;
                    Confirm(file, target, sha, entry, pulled: false);
                }
                else if (Since(file, entry) is Remote.Unchanged or Remote.Older)
                {
                    // Changed here only: the next push sends it.
                }
                else if (Since(file, entry) == Remote.BuildsOnIt && local == entry!.Sha256)
                {
                    Write(target, file.Content, overwrite: true);
                    _updated++;
                    Confirm(file, target, sha, entry, pulled: true);
                }
                else if (entry?.Dismissed == sha)
                {
                    // Already put beside this file once, and this machine kept its own: settled (cli#167).
                }
                else if (KeepBeside(file, sha) is { } copy)
                {
                    Note(file.Path, MemoryPullNoteKind.Conflicted, [MachineOf(file)], copy);
                    Seen(file, sha, entry);
                }
                else
                {
                    Note(file.Path, MemoryPullNoteKind.Refused);
                }

                return;
            }

            if (entry is not null)
            {
                if (Since(file, entry) is (Remote.BuildsOnIt or Remote.Parallel) && !DeletedEverywhere(file, entry))
                {
                    Write(target, file.Content, overwrite: false);
                    _written++;
                    Confirm(file, target, sha, entry, pulled: true);
                    Note(file.Path, MemoryPullNoteKind.Restored, [MachineOf(file)]);
                }
                else
                {
                    Note(file.Path, MemoryPullNoteKind.DeletedHere);
                }

                return;
            }

            if (DeletedEverywhere(file, entry))
            {
                Note(file.Path, MemoryPullNoteKind.DeletedEverywhere);
                return;
            }

            Write(target, file.Content, overwrite: false);
            _written++;
            Confirm(file, target, sha, entry, pulled: true);
        }

        /// <summary>Takes <c>MEMORY.md</c> (<c>null</c> when the registry has none), merging line by line, and lists the conflict copies at its top.</summary>
        /// <remarks>
        /// Its hash is always taken of the synced part (<see cref="MemoryIndex.Strip"/>), so the pointer lines this
        /// machine adds never count as a change. Run after every other file, so the copies they left are listed.
        /// </remarks>
        public void TakeIndex(RemoteMemoryFile? file)
        {
            if (!IsSafe(_root, MemoryIndex.FileName, out var target))
            {
                Note(MemoryIndex.FileName, MemoryPullNoteKind.Refused);
                return;
            }

            var local = File.Exists(target) ? Encoding.UTF8.GetString(File.ReadAllBytes(target)) : null;
            var body = local is null ? null : MemoryIndex.Strip(local);
            Entries.TryGetValue(MemoryIndex.FileName, out var entry);
            string? sha = null;
            var confirm = false;
            var seen = false;
            if (file is not null)
            {
                sha = Convert.ToHexStringLower(SHA256.HashData(file.Content));
                var remote = Encoding.UTF8.GetString(file.Content);
                if (body is not null)
                {
                    NoteDeletedElsewhere(file);
                    var bodySha = HashOfText(body);
                    if (bodySha == sha)
                    {
                        _upToDate++;
                        confirm = true;
                    }
                    else if (Since(file, entry) is Remote.Unchanged or Remote.Older)
                    {
                        // Changed here only: the next push sends it.
                    }
                    else if (Since(file, entry) == Remote.BuildsOnIt && bodySha == entry!.Sha256)
                    {
                        body = remote;
                        _updated++;
                        confirm = true;
                    }
                    else
                    {
                        (body, var added) = MemoryIndex.Union(body, remote);
                        if (added > 0)
                            Note(MemoryIndex.FileName, MemoryPullNoteKind.Merged, [MachineOf(file)], added.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        seen = true;
                    }
                }
                else if (entry is not null)
                {
                    if (Since(file, entry) is (Remote.BuildsOnIt or Remote.Parallel) && !DeletedEverywhere(file, entry))
                    {
                        body = remote;
                        _written++;
                        confirm = true;
                        Note(MemoryIndex.FileName, MemoryPullNoteKind.Restored, [MachineOf(file)]);
                    }
                    else
                    {
                        Note(MemoryIndex.FileName, MemoryPullNoteKind.DeletedHere);
                    }
                }
                else if (DeletedEverywhere(file, entry))
                {
                    Note(MemoryIndex.FileName, MemoryPullNoteKind.DeletedEverywhere);
                }
                else
                {
                    body = remote;
                    _written++;
                    confirm = true;
                }
            }

            // One pointer per conflict copy on disk: a new copy gains one, a copy the user deleted loses its own.
            var copies = Files(_root).Select(f => Path.GetRelativePath(_root, f).Replace('\\', '/')).Where(MemoryIndex.IsConflictCopy).ToList();
            if (body is null && copies.Count == 0)
                return;
            var pointers = local is null ? [] : MemoryIndex.Pointers(local);
            var desired = MemoryIndex.WithPointers(body ?? "", [.. copies.Select(c => pointers.GetValueOrDefault(c) ?? MemoryIndex.PointerLine(c))]);
            var changed = desired != local;
            if (changed)
                Write(target, Encoding.UTF8.GetBytes(desired), overwrite: local is not null);

            if (confirm)
                Confirm(file!, target, sha!, entry, pulled: changed);
            else if (seen)
                Seen(file!, sha!, entry);
            else if (changed && entry is { Deleted: false } && entry.ModifiedAt != DateTimeOffset.MinValue && HashOfText(MemoryIndex.Strip(desired)) == entry.Sha256)
                Confirm(entry, target); // only pointer lines changed: the synced part is still what the registry has

            var lines = MemoryIndex.LineCount(desired);
            if (changed && (lines > MemoryIndex.LoadedLines || Encoding.UTF8.GetByteCount(desired) > MemoryIndex.LoadedBytes))
                Note(MemoryIndex.FileName, MemoryPullNoteKind.IndexTooLong, null, lines.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>How the registry's version relates to the base, the version this machine last synced.</summary>
        private enum Remote
        {
            /// <summary>It is the base.</summary>
            Unchanged,

            /// <summary>It was edited from the base, directly or through later versions: taking it loses nothing here.</summary>
            BuildsOnIt,

            /// <summary>The base was edited from it: an older version another copy still holds. Never taken.</summary>
            Older,

            /// <summary>Made without the base, on another machine in parallel, or there is no base.</summary>
            Parallel,
        }

        // The registry's answer for the copy, while the ledger still records the base and id it was asked with and the download is of
        // the version it answered about; otherwise (a push landed between) the CLI's own rule decides.
        private MemoryRelationAnswer? Answer(RemoteMemoryFile file, MemoryLedgerEntry? entry) =>
            entry is not null && _relations is not null && _relations.TryGetValue(file.Path, out var asked)
            && asked.Question.BaseVersion == entry.Version && asked.Question.Id == entry.Id && asked.Answer.CurrentVersion == file.Version
            && asked.Answer.Relation is not (MemoryRelation.NotInRegistry or MemoryRelation.Erased)
                ? asked.Answer
                : null;

        // Whether the file is deleted for every machine: the registry's answer for the copy when it gave one, else the download's.
        private bool DeletedEverywhere(RemoteMemoryFile file, MemoryLedgerEntry? entry) =>
            Answer(file, entry)?.DeletedEverywhere ?? file.DeletedEverywhere;

        // How the registry's version stands against the copy's base: the registry's answer when it gave one (memory-base-relations),
        // else the CLI's own copy of the rule, for an older registry.
        private Remote Since(RemoteMemoryFile file, MemoryLedgerEntry? entry) => Answer(file, entry)?.Relation switch
        {
            MemoryRelation.Unchanged => Remote.Unchanged,
            MemoryRelation.BuildsOn => Remote.BuildsOnIt,
            MemoryRelation.Older => Remote.Older,
            MemoryRelation.Parallel => Remote.Parallel,
            _ => LocalSince(file, entry),
        };

        // Follows each version's base back from the registry's version, and from the base. The number alone would take
        // a parallel edit for a newer one: a machine that never saw version 1 still sends version 2. A registry from
        // before protostar-cli#47 sends no history, so then a higher number is all there is to go on. A base recorded for another
        // file (one merged into this since, or the path's file in the project the folder was in before a link, registry#160) numbers
        // nothing here, so it is no base.
        private static Remote LocalSince(RemoteMemoryFile file, MemoryLedgerEntry? entry)
        {
            if (entry is null || (entry.Id is { } synced && file.Id is { } id && synced != id))
                return Remote.Parallel;
            if (file.Version == entry.Version)
                return Remote.Unchanged;
            if (file.History.Count == 0)
                return file.Version > entry.Version ? Remote.BuildsOnIt : Remote.Older;

            var bases = file.History.ToDictionary(h => h.Version, h => h.Base);
            if (Ancestors(file.Version).Contains(entry.Version))
                return Remote.BuildsOnIt;
            return Ancestors(entry.Version).Contains(file.Version) ? Remote.Older : Remote.Parallel;

            HashSet<int> Ancestors(int version)
            {
                var found = new HashSet<int>();
                while (bases.GetValueOrDefault(version) is { } parent && found.Add(parent))
                    version = parent;
                return found;
            }
        }

        private static string MachineOf(RemoteMemoryFile file) => file.MachineName ?? "another machine";

        // Copies deleted on another machine, or in another checkout here; this checkout's own deletion is not news.
        private void NoteDeletedElsewhere(RemoteMemoryFile file)
        {
            var others = file.DeletedOn.Where(c => c.MachineId != _machineId || c.Folder != _directory).Select(c => c.MachineName ?? c.MachineId.ToString()).ToList();
            if (others.Count > 0)
                Note(file.Path, MemoryPullNoteKind.DeletedElsewhere, others);
        }

        // Writes the other machine's version beside the local file, under the first free name; a copy already there
        // with the same content is reused, so pulling twice never makes a second one.
        private string? KeepBeside(RemoteMemoryFile file, string sha)
        {
            for (var attempt = 1; ; attempt++)
            {
                var copy = MemoryIndex.ConflictCopyPath(file.Path, file.MachineName, attempt);
                if (!IsSafe(_root, copy, out var target))
                    return null;
                if (!File.Exists(target))
                {
                    Write(target, file.Content, overwrite: false);
                    return copy;
                }

                if (HashOf(target) == sha)
                    return copy;
            }
        }

        // The file now holds the registry's version. A deletion the registry recorded for this machine stays recorded,
        // so the next push sends the file and the registry knows this machine has it again. Pulled: this pull wrote it,
        // so it came down now; otherwise it was already the same, and an earlier pull's time stays (cli#326).
        private void Confirm(RemoteMemoryFile file, string target, string sha, MemoryLedgerEntry? entry, bool pulled)
        {
            var (size, modified) = Stat(target);
            var now = DateTimeOffset.UtcNow;
            Entries[file.Path] = new MemoryLedgerEntry(
                sha, size, modified, file.Version, now, entry?.Deleted ?? false, Id: file.Id ?? entry?.Id,
                PulledAt: pulled ? now : entry?.Sha256 == sha ? entry.PulledAt : null);
            _taken.Add(new PulledMemoryFile(file.Path, file.Version));
        }

        private void Confirm(MemoryLedgerEntry entry, string target)
        {
            var (size, modified) = Stat(target);
            Entries[MemoryIndex.FileName] = entry with { Size = size, ModifiedAt = modified, RecordedAt = DateTimeOffset.UtcNow };
        }

        // This machine has seen the version (it is beside the file, or merged in), so it becomes the base, and a pull
        // with nothing newer reports nothing again. No file has the minimum write time, so the next push hashes the
        // local file, finds it differs from that version, and sends it. The version is remembered as dismissed too, since
        // that push may answer with an older version and so lose the base (cli#167).
        private void Seen(RemoteMemoryFile file, string sha, MemoryLedgerEntry? entry) =>
            Entries[file.Path] = new MemoryLedgerEntry(sha, file.Content.Length, DateTimeOffset.MinValue, file.Version, DateTimeOffset.UtcNow, entry?.Deleted ?? false, sha, file.Id ?? entry?.Id);

        private static string HashOfText(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    // A registry path is relative with '/' separators. Refuses a rooted path, empty, '.' or '..' segments, a path that
    // resolves outside the memory folder, and one whose folders or file already exist as a symbolic link.
    private static bool IsSafe(string root, string path, out string target)
    {
        target = "";
        var segments = path.Split('/');
        if (path.Length == 0 || Path.IsPathRooted(path) || path.Contains('\\') || segments.Any(s => s is "" or "." or ".."))
            return false;

        target = Path.GetFullPath(Path.Combine(root, Path.Combine(segments)));
        if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return false;

        var current = root;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            if (LinkAt(current) is not null)
                return false;
        }

        return true;
    }

    private static string? LinkAt(string path) =>
        new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null ? path : null;

    // Written beside the target and moved into place, so a reader never sees half a file.
    private static void Write(string target, byte[] content, bool overwrite)
    {
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Path.GetFileName(target)}.protostar-{Guid.NewGuid():N}");
        File.WriteAllBytes(temp, content);
        try
        {
            // Only a replace can be refused by a reader of the old file; a new name has nothing to wait for.
            if (overwrite)
                FileRetry.Replace(temp, target);
            else
                File.Move(temp, target);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
