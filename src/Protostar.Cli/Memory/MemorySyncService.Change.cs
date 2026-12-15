using System.Security.Cryptography;
using System.Text;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Memory;

/// <summary>Which memory file to create or edit.</summary>
/// <param name="Registry">The <c>--registry</c> option, or <c>null</c> for the environment or default.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="Project">The project's id, text in its name, or <c>.</c> for <paramref name="Directory"/>'s project.</param>
/// <param name="Path">The file's path in the project's memory folder.</param>
/// <param name="Create">Create the file, which must not exist; otherwise edit it, which must.</param>
/// <param name="Directory">The folder the command runs in: what <c>.</c> stands for, and a checkout whose memory follows.</param>
/// <param name="Id">For an edit, the file's id (registry ADR 0009) instead of <paramref name="Project"/> and <paramref name="Path"/>, which are then filled in from the registry.</param>
internal sealed record MemoryChangeRequest(string? Registry, string? HarnessHome, string Project, string Path, bool Create, string? Directory, MemoryFileId? Id = null);

/// <summary>A create or edit under way: the <see cref="Draft"/> the user changes, and what finishing it needs.</summary>
/// <param name="Path">The draft file (<see cref="Draft.Create"/>), named as the memory file is.</param>
/// <param name="Original">What the draft started as: the stored bytes for an edit, the registry's template (or nothing) for a create.</param>
/// <param name="BaseVersion">The version downloaded, which the write names as its base; <c>null</c> for a create.</param>
/// <param name="RemoteSha">Lowercase hex SHA-256 of <paramref name="Original"/> for an edit; <c>null</c> for a create.</param>
/// <param name="Copies">This machine's copies of the file, checked before the draft was made, which follow the write.</param>
internal sealed record MemoryDraft(
    MemoryChangeRequest Request, Uri Registry, string AccessToken, Guid MachineId, Guid ProjectId, string ProjectName,
    string Path, byte[] Original, int? BaseVersion, string? RemoteSha, IReadOnlyList<MemoryCopyHere> Copies);

/// <summary>One copy of a memory file on this machine: in a checkout of its project, in that harness's memory folder.</summary>
/// <param name="Root">The memory folder.</param>
/// <param name="File">The file's full path in it.</param>
/// <param name="Facts">The checkout's facts, recorded with the ledger so a push can file the folder.</param>
internal sealed record MemoryCopyHere(string Root, string File, Projects.ProjectFacts Facts);

/// <summary>The start of a create or edit: the draft, or the result to stop with.</summary>
internal sealed record MemoryChangeStart(MemoryDraft? Draft, MemoryChangeResult? Stopped);

/// <summary>How a memories create or edit ended.</summary>
internal enum MemoryChangeOutcome
{
    /// <summary>The registry stored the new content as <see cref="MemoryChangeResult.Version"/>.</summary>
    Written,

    /// <summary>The content was not changed (or a new file was left empty), so nothing was sent.</summary>
    NothingChanged,

    /// <summary>The project or, for an edit, the file is not in the registry; <see cref="MemoryChangeResult.Detail"/> says which.</summary>
    NotFound,

    /// <summary>The project's name matches more than one project; <see cref="MemoryChangeResult.Candidates"/> lists them.</summary>
    Ambiguous,

    /// <summary>A copy on this machine has changes not pushed yet; <see cref="MemoryChangeResult.Blocked"/> lists them. Nothing was opened or sent.</summary>
    LocalChanges,

    /// <summary>The file changed in the registry since it was downloaded; nothing was stored, and the edit is at <see cref="MemoryChangeResult.KeptAt"/>.</summary>
    Stale,

    /// <summary>A create named a file the registry has, at <see cref="MemoryChangeResult.Version"/>.</summary>
    Exists,

    /// <summary>The draft could not be read back; nothing was sent.</summary>
    Unreadable,

    /// <summary>The new content is over the size limit; nothing was sent.</summary>
    TooLarge,

    /// <summary>The registry could not be asked, or refused; <see cref="MemoryChangeResult.Failure"/> and <see cref="MemoryChangeResult.Detail"/> say why.</summary>
    Failed,
}

/// <summary>How a memories create or edit ended, from <see cref="IMemorySyncService.StartChangeAsync"/> or <see cref="IMemorySyncService.FinishChangeAsync"/>.</summary>
/// <remarks>Carries paths and versions, never the file's content: it may hold a secret.</remarks>
internal sealed record MemoryChangeResult(MemoryChangeOutcome Outcome, SessionSyncFailure Failure, string? Detail, Uri? Registry)
{
    public string? ProjectName { get; init; }

    public string Path { get; init; } = "";

    /// <summary>The file's own id (registry ADR 0009) once written; <c>null</c> otherwise, or from a registry that does not say.</summary>
    public Guid? Id { get; init; }

    /// <summary>The file's version now: the one written, or the registry's current one when the write was refused.</summary>
    public int? Version { get; init; }

    /// <summary>Whether the registry already had the content written, so no new version was stored.</summary>
    public bool AlreadyStored { get; init; }

    /// <summary>The draft, kept because its content was not stored; <c>null</c> when it was, or nothing changed.</summary>
    public string? KeptAt { get; init; }

    /// <summary>This machine's copies brought level with the registry, as full paths.</summary>
    public IReadOnlyList<string> Updated { get; init; } = [];

    /// <summary>This machine's copies left as they were, each with why; the next pull brings them level.</summary>
    public IReadOnlyList<(string File, string Reason)> NotUpdated { get; init; } = [];

    /// <summary>For <see cref="MemoryChangeOutcome.LocalChanges"/>, this machine's copies with changes not pushed, as full paths.</summary>
    public IReadOnlyList<string> Blocked { get; init; } = [];

    /// <summary>For <see cref="MemoryChangeOutcome.Ambiguous"/> and an unknown project, the projects to choose from.</summary>
    public IReadOnlyList<RemoteMemoryProject> Candidates { get; init; } = [];

    public static MemoryChangeResult Fail(SessionSyncFailure failure, string? detail, Uri? registry, string path) =>
        new(MemoryChangeOutcome.Failed, failure, detail, registry) { Path = path };
}

/// <summary>The create and edit half of <see cref="MemorySyncService"/>.</summary>
/// <remarks>
/// <para>
/// <b>What is edited.</b> The registry's current version, downloaded as stored, never as redacted: saving redacted text
/// would put markers over real values. It goes to a <see cref="Draft"/>, in a folder only this user can open, which is
/// removed once the edit is stored or nothing changed, and kept, with its path printed, when it is not. The command opens
/// the editor between <see cref="StartChangeAsync"/> and <see cref="FinishChangeAsync"/>, as skills and agents do, so no
/// waiting line is drawn over it. Nothing here prints the content.
/// </para>
/// <para>
/// <b>This machine's copies.</b> Every checkout of the project here (found as a pull finds them) is checked before the
/// editor opens: a copy with changes not pushed stops the command, as it would otherwise be left behind the registry
/// with nothing to say so. After the write each copy is updated and recorded in the ledger at the new version, so the
/// next push or sync has nothing to send. A copy that changed while the editor was open is left alone.
/// </para>
/// </remarks>
internal sealed partial class MemorySyncService
{
    /// <inheritdoc />
    public async Task<MemoryChangeStart> StartChangeAsync(MemoryChangeRequest request, CancellationToken cancellationToken)
    {
        var path = request.Path;
        if (!TryResolveRegistry(request.Registry, out var registry, out var detail))
            return Stop(MemoryChangeResult.Fail(SessionSyncFailure.InvalidRegistry, detail, null, path));
        if (MemoryIndex.IsConflictCopy(path))
            return Stop(MemoryChangeResult.Fail(SessionSyncFailure.None, $"{path} is a conflict copy a pull wrote beside a file; it is never backed up. Edit the file it sits beside.", registry, path));

        var connected = await ConnectAsync(
            registry, push: true, cancellationToken,
            request.Id is null ? [RegistryCapability.MemoryContent, RegistryCapability.MemoryWrite] : [RegistryCapability.MemoryContent, RegistryCapability.MemoryWrite, RegistryCapability.MemoryFileIds]);
        if (connected.Failure != SessionSyncFailure.None)
            return Stop(MemoryChangeResult.Fail(connected.Failure, connected.Detail, registry, path));
        var session = connected.Session!;

        (Guid Id, string Name) project;
        MemoryReadResult? stopped = null;
        if (request.Id is { } id)
        {
            // Named by id: the rest of the edit works on the project and path the registry has it under now.
            var (located, missing) = await MemoryProjects.LocateAsync(_api, registry, session.AccessToken, id, cancellationToken);
            stopped = missing;
            project = located is null ? default : (located.ProjectId, located.ProjectName);
            if (located is not null)
                (request, path) = (request with { Project = located.ProjectId.ToString(), Path = located.Path }, located.Path);
        }
        else
        {
            (project, stopped) = await MemoryProjects.FindAsync(
                _api, _projectApi, _projects, session.MachineId, registry, session.AccessToken, request.Project, request.Directory,
                ProjectLookup.Applies(await _capabilities.RequireAsync(registry, cancellationToken), request.Project), cancellationToken);
        }

        if (stopped is not null)
        {
            var outcome = stopped.Outcome switch
            {
                MemoryReadOutcome.NotFound => MemoryChangeOutcome.NotFound,
                MemoryReadOutcome.Ambiguous => MemoryChangeOutcome.Ambiguous,
                _ => MemoryChangeOutcome.Failed,
            };
            return Stop(new MemoryChangeResult(outcome, stopped.Failure, stopped.Detail, registry) { Path = path, Candidates = stopped.Candidates });
        }

        RemoteMemoryFile? current = null;
        if (!request.Create)
        {
            var file = await _api.GetMemoryFileAsync(registry, session.AccessToken, project.Id, path, cancellationToken);
            if (!file.Ok)
            {
                return Stop(file.MemoryUnknown || file.Refused
                    ? new MemoryChangeResult(MemoryChangeOutcome.NotFound, SessionSyncFailure.None,
                        $"{project.Name} has no memory file {path}. Create it with {ShellWord.Inline($"protostar memories create {path}")}.", registry) { Path = path, ProjectName = project.Name }
                    : MemoryChangeResult.Fail(SessionSyncFailure.RegistryUnreachable, file.Error, registry, path) with { ProjectName = project.Name });
            }

            current = file.Value!;
            if (!Convert.ToHexString(SHA256.HashData(current.Content)).Equals(current.Sha256, StringComparison.OrdinalIgnoreCase))
                return Stop(MemoryChangeResult.Fail(SessionSyncFailure.RegistryUnreachable, $"The download of {path} did not match its hash. Try again.", registry, path));
        }

        // What a new note starts from is the registry's to say when it lists memory-template (registry#133); an older one gets an empty file.
        byte[]? template = null;
        if (request.Create && (await _capabilities.RequireAsync(registry, cancellationToken)).Supports(RegistryCapability.MemoryTemplate) == CapabilitySupport.Listed)
        {
            var started = await _api.GetMemoryTemplateAsync(registry, session.AccessToken, path, cancellationToken);
            if (!started.Ok)
            {
                return Stop(MemoryChangeResult.Fail(
                    started.Refused ? SessionSyncFailure.None : SessionSyncFailure.RegistryUnreachable, started.Error, registry, path) with { ProjectName = project.Name });
            }

            template = Encoding.UTF8.GetBytes(started.Value!);
        }

        var copies = await CopiesHereAsync(registry, session, project.Id, request, cancellationToken);
        if (copies.Error is { } error)
            return Stop(MemoryChangeResult.Fail(SessionSyncFailure.RegistryUnreachable, error, registry, path));
        var remoteSha = current is null ? null : Convert.ToHexStringLower(SHA256.HashData(current.Content));
        var blocked = copies.Targets.Where(t => !Follows(registry, t, path, remoteSha)).Select(t => t.File).ToList();
        if (blocked.Count > 0)
            return Stop(new MemoryChangeResult(MemoryChangeOutcome.LocalChanges, SessionSyncFailure.None, null, registry) { Path = path, ProjectName = project.Name, Blocked = blocked });

        var original = current?.Content ?? template ?? [];
        // Named as the memory file is, so the editor knows its kind.
        var draft = Draft.Create(System.IO.Path.GetFileName(path), original);
        return new MemoryChangeStart(
            new MemoryDraft(request, registry, session.AccessToken, session.MachineId, project.Id, project.Name, draft, original, current?.Version, remoteSha, copies.Targets),
            null);

        static MemoryChangeStart Stop(MemoryChangeResult result) => new(null, result);
    }

    /// <inheritdoc />
    public async Task<MemoryChangeResult> FinishChangeAsync(MemoryDraft draft, CancellationToken cancellationToken)
    {
        var (registry, path) = (draft.Registry, draft.Request.Path);
        var result = new MemoryChangeResult(MemoryChangeOutcome.Written, SessionSyncFailure.None, null, registry) { Path = path, ProjectName = draft.ProjectName };
        byte[] content;
        try
        {
            content = File.ReadAllBytes(draft.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result with { Outcome = MemoryChangeOutcome.Unreadable, Detail = $"Could not read the edited file back: {ex.Message}", KeptAt = draft.Path };
        }

        if (content.AsSpan().SequenceEqual(draft.Original))
        {
            Draft.Discard(draft.Path);
            return result with { Outcome = MemoryChangeOutcome.NothingChanged };
        }

        var fileBytes = (await LimitsAsync(registry, cancellationToken)).MemoryFileBytes;
        if (content.Length > fileBytes)
        {
            return result with
            {
                Outcome = MemoryChangeOutcome.TooLarge,
                Detail = $"{path} would be {content.Length} bytes; a memory file may be at most {fileBytes / 1024} KiB.",
                KeptAt = draft.Path,
            };
        }

        var answer = await _api.WriteMemoryFileAsync(registry, draft.AccessToken, draft.MachineId, draft.ProjectId, path, content, draft.BaseVersion, cancellationToken);
        if (answer.MachineUnknown)
        {
            // Its database was rebuilt since this machine registered: register again, as a push does.
            var machine = _machine.Get();
            if ((await _machines.RegisterMachineAsync(registry, draft.AccessToken, machine.Id, machine.Name, machine.OperatingSystem, cancellationToken)).Ok)
                _machine.MarkRegistered(registry);
            answer = await _api.WriteMemoryFileAsync(registry, draft.AccessToken, draft.MachineId, draft.ProjectId, path, content, draft.BaseVersion, cancellationToken);
        }

        if (!answer.Ok)
        {
            var outcome = answer.MemoryUnknown ? MemoryChangeOutcome.NotFound : MemoryChangeOutcome.Failed;
            return result with
            {
                Outcome = outcome,
                Failure = answer.Refused || answer.MemoryUnknown ? SessionSyncFailure.None : SessionSyncFailure.RegistryUnreachable,
                Detail = answer.Error,
                KeptAt = draft.Path,
            };
        }

        var written = answer.Value!;
        if (written.Refusal != MemoryWriteRefusal.None)
        {
            var outcome = written.Refusal == MemoryWriteRefusal.Stale ? MemoryChangeOutcome.Stale : MemoryChangeOutcome.Exists;
            return result with { Outcome = outcome, Version = written.Version, Detail = written.Message, KeptAt = draft.Path };
        }

        Draft.Discard(draft.Path);
        var (updated, notUpdated) = UpdateCopies(registry, draft.Copies, path, draft.RemoteSha, content, written.Version);
        return result with { Id = written.Id, Version = written.Version, AlreadyStored = written.Change == "unchanged", Updated = updated, NotUpdated = notUpdated };
    }

    // ── this machine's copies ─────────────────────────────────────────────────────

    // The project's checkouts here, found and resolved as a pull finds them. A memory folder that is a link, or a path
    // that would leave it, is never written, so it is left out.
    private async Task<(List<MemoryCopyHere> Targets, string? Error)> CopiesHereAsync(
        Uri registry, Session session, Guid projectId, MemoryChangeRequest request, CancellationToken cancellationToken)
    {
        var harnesses = new List<(IMemoryCapability Memory, HarnessLocation Location)>();
        foreach (var harness in _catalog.All)
        {
            if (harness is IMemoryCapability memory && harness.TryLocate(request.HarnessHome, out var location))
                harnesses.Add((memory, location));
        }

        var targets = new List<MemoryCopyHere>();
        foreach (var checkout in Checkouts(registry, harnesses, [], request.Directory))
        {
            var resolved = await _projectApi.ResolveProjectAsync(registry, session.AccessToken, session.MachineId, checkout.Facts, cancellationToken);
            if (!resolved.Ok)
                return ([], resolved.Error);
            if (resolved.Value!.ProjectId != projectId)
                continue;
            var root = checkout.Memory.MemoryFolderFor(checkout.Location, checkout.Directory);
            if (LinkAt(root) is null && LinkAt(Path.GetDirectoryName(root)!) is null && IsSafe(root, request.Path, out var file))
                targets.Add(new MemoryCopyHere(root, file, checkout.Facts));
        }

        return (targets, null);
    }

    // Whether the copy can follow the registry without losing anything: it is missing and was never synced here, or
    // holds what this machine last synced, or already holds the registry's content. A deletion recorded in the
    // registry counts as synced, so the edit restores the file, as a pull would.
    private bool Follows(Uri registry, MemoryCopyHere copy, string path, string? remoteSha)
    {
        var entry = _ledger.Get(registry, copy.Root).GetValueOrDefault(path);
        if (!File.Exists(copy.File))
            return entry is null || entry.Deleted;
        var local = SyncedHashOf(path, copy.File);
        return local is not null && ((entry is { Deleted: false } && local == entry.Sha256) || local == remoteSha);
    }

    private (List<string> Updated, List<(string, string)> NotUpdated) UpdateCopies(
        Uri registry, IReadOnlyList<MemoryCopyHere> copies, string path, string? remoteSha, byte[] content, int version)
    {
        var updated = new List<string>();
        var notUpdated = new List<(string, string)>();
        var sha = Convert.ToHexStringLower(SHA256.HashData(content));
        foreach (var copy in copies)
        {
            using var held = _ledger.TryLock(registry, copy.Root);
            if (held is null)
            {
                notUpdated.Add((copy.File, "another protostar process is using its memory folder"));
                continue;
            }

            if (!Follows(registry, copy, path, remoteSha))
            {
                notUpdated.Add((copy.File, "it changed here while the editor was open"));
                continue;
            }

            try
            {
                var bytes = content;
                if (path == MemoryIndex.FileName && File.Exists(copy.File))
                {
                    // This machine's pointers to its conflict copies stay; they were never part of what is synced.
                    var local = Encoding.UTF8.GetString(File.ReadAllBytes(copy.File));
                    bytes = Encoding.UTF8.GetBytes(MemoryIndex.WithPointers(Encoding.UTF8.GetString(content), [.. MemoryIndex.Pointers(local).Values]));
                }

                Write(copy.File, bytes, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notUpdated.Add((copy.File, ex.Message));
                continue;
            }

            var entries = new Dictionary<string, MemoryLedgerEntry>(_ledger.Get(registry, copy.Root), StringComparer.Ordinal);
            var (size, modified) = Stat(copy.File);
            entries[path] = new MemoryLedgerEntry(sha, size, modified, version, DateTimeOffset.UtcNow, entries.GetValueOrDefault(path)?.Deleted ?? false, Id: entries.GetValueOrDefault(path)?.Id);
            _ledger.Save(registry, copy.Root, entries, MemoryCheckout.Of(copy.Facts));
            updated.Add(copy.File);
        }

        return (updated, notUpdated);
    }
}
