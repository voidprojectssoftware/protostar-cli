using Protostar.Cli.Auth;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Memory;

/// <summary>What to list.</summary>
/// <param name="Registry">The <c>--registry</c> option, or <c>null</c> for the environment or default.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="Project">A project id or text in its name, <c>.</c> for the project of <paramref name="Directory"/>, or <c>null</c> for every project.</param>
/// <param name="LocalOnly">List only this machine's files, without contacting the registry.</param>
/// <param name="Directory">The folder the command runs in: what <c>.</c> stands for, and whose checkout accounts for its memory folder when no transcript does.</param>
/// <param name="HereOnly">
/// Ask the registry only for the files of projects with a memory folder on this machine, as <c>protostar status</c> does: the
/// others cannot be behind here, and listing each costs a request.
/// </param>
internal sealed record MemoryListRequest(string? Registry, string? HarnessHome, string? Project, bool LocalOnly, string Directory, bool HereOnly = false);

/// <summary>How a memory file on this machine stands against what this machine last synced.</summary>
/// <remarks>Never says how it compares with another machine's version.</remarks>
internal enum MemoryLocalState
{
    /// <summary>As last synced.</summary>
    BackedUp,

    /// <summary>Not backed up yet.</summary>
    New,

    /// <summary>Changed here since the version it was last synced at.</summary>
    Changed,

    /// <summary>Deleted here, and the registry has not been told yet.</summary>
    DeletedHere,

    /// <summary>Over the registry's limit for a memory file, so never backed up.</summary>
    TooLarge,

    /// <summary>Another machine's version left beside this machine's by a pull; never backed up.</summary>
    ConflictCopy,

    /// <summary>This machine recorded it as synced, but the registry does not hold that version (its database was rebuilt, say).</summary>
    Missing,

    /// <summary>Moved to another project while changed here (registry#161): kept, and not backed up from this folder.</summary>
    MovedAway,
}

/// <summary>One machine's copy of a memory file.</summary>
/// <param name="MachineName"><c>null</c> once the machine is no longer registered.</param>
/// <param name="Folder">The checkout the copy belongs to on that machine.</param>
/// <param name="Version">The registry version the machine last sent or, for a file on this machine, last synced; <c>null</c> when it never was.</param>
/// <param name="DeletedAt">When the registry was told the file was deleted there; <c>null</c> while it is present.</param>
/// <param name="ThisMachine">Whether it is the machine the command runs on.</param>
/// <param name="State">The file's state on disk; <c>null</c> for another machine's copy, and for this machine's when no file of it is here.</param>
internal sealed record MemoryCopy(
    Guid MachineId, string? MachineName, string Folder, int? Version, DateTimeOffset? DeletedAt, bool ThisMachine, MemoryLocalState? State);

/// <summary>One memory file of a project.</summary>
/// <param name="Versions">How many versions the registry keeps, numbered from 1; <c>null</c> when it has none of the file or was not asked.</param>
/// <param name="UpdatedAt">When the registry last recorded a change to it, on any machine; <c>null</c> as for <paramref name="Versions"/>.</param>
internal sealed record MemoryListedFile(string Path, int? Versions, DateTimeOffset? UpdatedAt, IReadOnlyList<MemoryCopy> Copies)
{
    /// <summary>When the file was deleted from the registry for every machine (<c>memories delete</c>); <c>null</c> while it is not.</summary>
    public DateTimeOffset? DeletedAt { get; init; }

    /// <summary>Whether every version was erased from the registry (<c>memories delete --all-versions</c>).</summary>
    public bool Erased { get; init; }

    /// <summary>The file's id in the registry (registry ADR 0009); <c>null</c> for a file only on this machine, or from a registry without <c>memory-file-ids</c>.</summary>
    public Guid? Id { get; init; }

    /// <summary>When its newest version was written, not when a machine pulled it; <c>null</c> as for <c>Versions</c>, or from a registry that does not say.</summary>
    /// <remarks>
    /// On the machine that sent it, from a registry with <c>memory-written-at</c> when that machine said (registry#227); else when the
    /// registry received it.
    /// </remarks>
    /// <remarks><see cref="MemoryListedFile.UpdatedAt"/> moves when a pull is recorded too, so it is no date to show for the file (council wave 3).</remarks>
    public DateTimeOffset? WrittenAt { get; init; }

    /// <summary>The highest version number the registry keeps; <c>null</c> as for <c>Versions</c>.</summary>
    /// <remarks>Not always <c>Versions</c>: a file created again after an erase is numbered after the erased versions.</remarks>
    public int? Latest { get; init; }
}

/// <summary>A project's memory files, by path.</summary>
/// <param name="ProjectId"><c>null</c> when the registry has no such project yet or was not asked.</param>
/// <param name="Name">The registry's name, or the folder's own when the registry was not asked.</param>
internal sealed record MemoryListedProject(Guid? ProjectId, string Name, IReadOnlyList<MemoryListedFile> Files);

/// <summary>The result of listing memory.</summary>
/// <param name="Failure">Why the registry's files are missing, or <see cref="SessionSyncFailure.None"/>; this machine's are listed either way.</param>
/// <param name="Skipped">Memory folders on this machine that could not be matched to a project of their own, whatever the filter.</param>
/// <param name="FolderProject">For <c>--project .</c>, the name of the folder's project.</param>
internal sealed record MemoryListResult(
    SessionSyncFailure Failure, string? Detail, Uri? Registry, IReadOnlyList<MemoryListedProject> Projects, IReadOnlyList<SkippedMemoryFolder> Skipped,
    string? FolderProject = null)
{
    /// <summary>
    /// <see cref="NameLookupOutcome.Ambiguous"/> or <see cref="NameLookupOutcome.NotFound"/> when the registry's project lookup
    /// (<c>project-lookup</c>) refused <c>--project</c>, so nothing is listed; <c>null</c> otherwise.
    /// </summary>
    public NameLookupOutcome? Refused { get; init; }

    /// <summary>For <see cref="Refused"/>, the projects the registry offered.</summary>
    public IReadOnlyList<RemoteMemoryProject> Candidates { get; init; } = [];
}

/// <summary>The <c>memories list</c> half of <see cref="MemorySyncService"/>.</summary>
/// <remarks>
/// <para>
/// Two sources, merged by project and path: the registry's files with the machines that sent each, and this machine's
/// files as <c>memories status</c> plans them. Where the registry's copies include this machine's own folder, the file
/// on disk replaces that copy, because it is the newer word on what this machine holds. Nothing here reads, compares
/// or ranks what two machines' versions say: it reports which version each has.
/// </para>
/// <para>
/// The registry keeps a copy for a machine that sent the file, and for one whose pull recorded that it took the file
/// (registry#101, the <c>memory-pulled-copies</c> capability). A machine that pulled with an older CLI, from an older
/// registry, or with a read-only access token recorded nothing, so it is listed only once it sends the file. This
/// machine's own pulled files are listed either way, from its ledger.
/// </para>
/// <para>
/// The registry's answer is used whole or not at all: when any request fails, only this machine's files are listed,
/// under their folders' names, so a partial answer never reads as the full list.
/// </para>
/// </remarks>
internal sealed partial class MemorySyncService
{
    /// <inheritdoc />
    public async Task<MemoryListResult> ListAsync(MemoryListRequest request, CancellationToken cancellationToken)
    {
        if (!TryResolveRegistry(request.Registry, out var registry, out var detail))
            return new MemoryListResult(SessionSyncFailure.InvalidRegistry, detail, null, [], []);

        var (folders, skipped) = Find(registry, request.HarnessHome, null, request.Directory);
        var here = request.Project == "." ? _projects.Resolve(Path.GetFullPath(request.Directory)) : null;

        var (failure, reason, answer) = request.LocalOnly
            ? (SessionSyncFailure.None, null, null)
            : await AskAsync(registry, folders, here, request.Project, request.HereOnly, cancellationToken);
        if (answer?.Refused is { } refused)
            return new MemoryListResult(SessionSyncFailure.None, null, registry, [], skipped) { Refused = refused, Candidates = answer.Candidates };

        // Asked of the registry only when it was asked anyway: a local list stays offline.
        var limits = answer is null ? RegistryLimits.Fallback : await LimitsAsync(registry, cancellationToken);
        // A whole name picks only that project (registry ADR 0010), so a local folder must be named it too.
        var whole = request.Project is { } typed && answer?.Files.Any(p => string.Equals(p.ProjectName, typed, StringComparison.OrdinalIgnoreCase)) == true;
        var projects = new Dictionary<string, (Guid? Id, string Name, Dictionary<string, MemoryListedFile> Files)>(StringComparer.Ordinal);
        foreach (var remote in answer?.Files ?? [])
            projects[remote.ProjectId.ToString()] = (remote.ProjectId, remote.ProjectName, remote.Files.ToDictionary(f => f.Path, Listed, StringComparer.Ordinal));

        foreach (var folder in folders)
        {
            var known = answer?.Folders.GetValueOrDefault(folder.Directory);
            // A stand-in is known by id alone (from the ledger), so its name is the one the registry lists it under.
            var id = known?.ProjectId;
            var name = known?.Name is { Length: > 0 } named ? named
                : id is { } standIn && projects.TryGetValue(standIn.ToString(), out var listed) ? listed.Name
                : FolderName(folder.Directory);
            var isHere = here is not null && (DirectoryOf(here) == folder.Directory || id is not null && id == answer?.Here?.ProjectId);
            // A project the registry looked up is the folder's project or not; otherwise the CLI's own copy of the rule decides.
            var wanted = answer?.Picked is { } picked ? id == picked : Matches(id, name, null, request.Project, whole);
            if (here is null ? !wanted : !isHere)
                continue;

            var key = id?.ToString() ?? folder.Directory;
            if (!projects.TryGetValue(key, out var project))
                projects[key] = project = (id, name, new Dictionary<string, MemoryListedFile>(StringComparer.Ordinal));
            AddLocal(project.Files, folder, Plan(registry, folder, limits), asked: answer is not null);
        }

        return new MemoryListResult(
            failure, reason, registry,
            // A file deleted from the registry is listed only where this machine still has it, so its copy is explained.
            [.. projects.Values
                .Select(p => p with { Files = p.Files.Where(f => f.Value.DeletedAt is null || f.Value.Copies.Any(c => c.State is not null)).ToDictionary(StringComparer.Ordinal) })
                .Where(p => p.Files.Count > 0)
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => new MemoryListedProject(p.Id, p.Name, [.. p.Files.Values.OrderBy(f => f.Path, StringComparer.Ordinal)]))],
            skipped,
            here is null ? null : answer?.Here?.Name ?? FolderName(DirectoryOf(here)));
    }

    /// <summary>What the registry said, complete.</summary>
    /// <param name="Files">The files of each project with memory that the filter lets through.</param>
    /// <param name="Folders">The project of each local memory folder, by its checkout.</param>
    /// <param name="Here">The project <c>--project .</c> names; <c>null</c> for any other filter.</param>
    private sealed record RegistryAnswer(IReadOnlyList<RemoteMemoryProjectFiles> Files, IReadOnlyDictionary<string, RemoteProject> Folders, RemoteProject? Here)
    {
        /// <summary>The project the registry's lookup said <c>--project</c> names; <c>null</c> when it was not asked.</summary>
        public Guid? Picked { get; init; }

        /// <summary>Set when the lookup refused <c>--project</c>: nothing else was asked.</summary>
        public NameLookupOutcome? Refused { get; init; }

        public IReadOnlyList<RemoteMemoryProject> Candidates { get; init; } = [];
    }

    private async Task<(SessionSyncFailure Failure, string? Detail, RegistryAnswer? Answer)> AskAsync(
        Uri registry, IReadOnlyList<MemoryFolder> folders, ProjectFacts? here, string? filter, bool hereOnly, CancellationToken cancellationToken)
    {
        var connected = await ConnectReadOnlyAsync(registry, cancellationToken);
        if (connected.Session is not { } session)
            return (connected.Failure, connected.Detail, null);

        // Resolved once by the registry when it lists project-lookup (registry#133). Without withMemory, so a project with no
        // memory lists nothing rather than "no match". Text several projects share stops with them, as the registry's MCP does.
        Guid? picked = null;
        if (here is null && ProjectLookup.Applies(await _capabilities.RequireAsync(registry, cancellationToken), filter))
        {
            var found = await _projectApi.LookUpProjectAsync(registry, session.AccessToken, filter!, withMemory: false, cancellationToken);
            if (found.Outcome is NameLookupOutcome.Ambiguous or NameLookupOutcome.NotFound)
            {
                return (SessionSyncFailure.None, null, new RegistryAnswer([], new Dictionary<string, RemoteProject>(), null)
                {
                    Refused = found.Outcome, Candidates = MemoryProjects.Candidates(found.Candidates),
                });
            }

            if (found.Outcome != NameLookupOutcome.Found)
                return (SessionSyncFailure.RegistryUnreachable, found.Error, null);
            picked = found.Project!.Id;
        }

        RemoteProject? hereProject = null;
        if (here is not null)
        {
            var resolved = await _projectApi.ResolveProjectAsync(registry, session.AccessToken, session.MachineId, here, cancellationToken);
            if (!resolved.Ok)
                return (SessionSyncFailure.RegistryUnreachable, resolved.Error, null);
            hereProject = resolved.Value!;
        }

        var byFolder = new Dictionary<string, RemoteProject>(StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            // A folder nobody can place has no facts to resolve; its stand-in is the project its last push named, if any.
            if (folder.Facts is null)
            {
                if (_ledger.StandIn(registry, folder.Memory.MemoryPath!) is { } standIn)
                    byFolder[folder.Directory] = new RemoteProject { ProjectId = standIn, Folder = folder.Directory };
                continue;
            }

            var resolved = await _projectApi.ResolveProjectAsync(registry, session.AccessToken, session.MachineId, folder.Facts, cancellationToken);
            if (!resolved.Ok)
                return (SessionSyncFailure.RegistryUnreachable, resolved.Error, null);
            byFolder[folder.Directory] = resolved.Value!;
        }

        var listed = await _api.ListMemoryProjectsAsync(registry, session.AccessToken, cancellationToken);
        if (!listed.Ok)
        {
            var tooOld = listed.Error == ApiCompatibility.TooOld(RegistryCapability.Memory);
            return (tooOld ? SessionSyncFailure.Incompatible : SessionSyncFailure.RegistryUnreachable, listed.Error, null);
        }

        var files = new List<RemoteMemoryProjectFiles>();
        var whole = filter is not null && listed.Value!.Any(p => string.Equals(p.ProjectName, filter, StringComparison.OrdinalIgnoreCase));
        foreach (var project in listed.Value!.Where(p => !hereOnly || byFolder.Values.Any(f => f.ProjectId == p.ProjectId)).Where(p =>
            here is not null ? p.ProjectId == hereProject!.ProjectId : picked is { } id ? p.ProjectId == id : Matches(p.ProjectId, p.ProjectName, p.ProjectOrigin, filter, whole)))
        {
            var answered = await _api.ListMemoryFilesAsync(registry, session.AccessToken, project.ProjectId, cancellationToken);
            if (!answered.Ok)
                return (SessionSyncFailure.RegistryUnreachable, answered.Error, null);
            files.Add(answered.Value!);
        }

        return (SessionSyncFailure.None, null, new RegistryAnswer(files, byFolder, hereProject) { Picked = picked });
    }

    private MemoryListedFile Listed(RemoteMemoryListedFile file)
    {
        var machine = _machine.Get();
        return new MemoryListedFile(
            file.Path, file.Versions.Count, file.UpdatedAt,
            [.. file.Copies.Select(c => new MemoryCopy(c.MachineId, c.MachineName, c.Folder, c.Version, c.DeletedAt, c.MachineId == machine.Id, null))])
        {
            DeletedAt = file.DeletedAt,
            Erased = file.Erased,
            Id = file.Id,
            Latest = file.Versions.Count == 0 ? null : file.Versions.Max(v => v.Version),
            WrittenAt = file.Versions.MaxBy(v => v.Version) is { } newest ? newest.WrittenAt ?? newest.CreatedAt : null,
        };
    }

    // Adds a local folder's files to its project's, each in place of the registry's record of the same folder's copy.
    private void AddLocal(Dictionary<string, MemoryListedFile> files, MemoryFolder folder, UploadPlan plan, bool asked)
    {
        var machine = _machine.Get();
        foreach (var (path, state) in LocalFiles(plan))
        {
            var file = files.GetValueOrDefault(path) ?? new MemoryListedFile(path, null, null, []);
            int? version = state is MemoryLocalState.BackedUp or MemoryLocalState.Changed or MemoryLocalState.DeletedHere ? plan.Entries[path].Version : null;
            // Synced as another file, since merged into this one (registry#160): its number counts in that file, so the registry's
            // record of this copy, renumbered by the merge, is the one to show until the next pull or push records the new one.
            if (plan.Entries.GetValueOrDefault(path)?.Id is { } synced && file.Id is { } id && synced != id)
                version = file.Copies.FirstOrDefault(c => c.ThisMachine && c.Folder == folder.Directory)?.Version;
            // A number past the highest the registry keeps is one it does not hold. Numbers have no gaps, except below a file
            // created again after an erase, which starts after the erased ones.
            // An erased file has no versions left, which is not the registry losing this one.
            var missing = asked && state == MemoryLocalState.BackedUp && !file.Erased && !(version <= (file.Latest ?? file.Versions));
            var copy = new MemoryCopy(machine.Id, machine.Name, folder.Directory, version, null, true, missing ? MemoryLocalState.Missing : state);
            files[path] = file with { Copies = [.. file.Copies.Where(c => !(c.ThisMachine && c.Folder == folder.Directory)), copy] };
        }
    }

    private static IEnumerable<(string Path, MemoryLocalState State)> LocalFiles(UploadPlan plan) =>
        plan.UpToDate.Select(p => (p, MemoryLocalState.BackedUp))
            .Concat(plan.Send.Select(s => (s.Path, s.IsNew ? MemoryLocalState.New : MemoryLocalState.Changed)))
            .Concat(plan.Delete.Select(p => (p, MemoryLocalState.DeletedHere)))
            .Concat(plan.Oversized.Select(o => (o.Path, MemoryLocalState.TooLarge)))
            .Concat(plan.Conflicts.Select(p => (p, MemoryLocalState.ConflictCopy)))
            .Concat(plan.Moved.Select(m => (m.Path, MemoryLocalState.MovedAway)));

    // The registry's rule for --project (registry ADR 0010), for a registry without project-lookup and for --local: an id matches exactly; when some project's whole name is the
    // filter (whole), only that name matches; anything else is text in the name or origin, ignoring case.
    private static bool Matches(Guid? id, string name, string? origin, string? filter, bool whole) =>
        string.IsNullOrWhiteSpace(filter)
        || (Guid.TryParse(filter, out var wanted) ? id == wanted
            : whole ? string.Equals(name, filter, StringComparison.OrdinalIgnoreCase)
            : name.Contains(filter, StringComparison.OrdinalIgnoreCase) || origin?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true);

    private static string DirectoryOf(ProjectFacts facts) => facts.MainWorktree ?? facts.Directory;

    private static string FolderName(string directory) => Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
}
