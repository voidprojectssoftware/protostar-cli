using System.Security.Cryptography;
using System.Text;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Memory;

/// <summary>Which memory file to create or edit, and where its new content comes from.</summary>
/// <param name="Registry">The <c>--registry</c> option, or <c>null</c> for the environment or default.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="Project">The project's id, text in its name, or <c>.</c> for <paramref name="Directory"/>'s project.</param>
/// <param name="Path">The file's path in the project's memory folder.</param>
/// <param name="Create">Create the file, which must not exist; otherwise edit it, which must.</param>
/// <param name="Directory">The folder the command runs in: what <c>.</c> stands for, and a checkout whose memory follows.</param>
internal sealed record MemoryChangeRequest(string? Registry, string? HarnessHome, string Project, string Path, bool Create, string? Directory)
{
    /// <summary>The new content, from <c>--from</c>; <c>null</c> to open <see cref="Editor"/>.</summary>
    public byte[]? From { get; init; }

    /// <summary>Opens the file to change when <see cref="From"/> is <c>null</c>.</summary>
    public ITextEditor? Editor { get; init; }
}

/// <summary>How a memory create or edit ended.</summary>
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

    /// <summary>The editor could not be started or failed; nothing was sent.</summary>
    EditorFailed,

    /// <summary>The new content is over the size limit; nothing was sent.</summary>
    TooLarge,

    /// <summary>The registry could not be asked, or refused; <see cref="MemoryChangeResult.Failure"/> and <see cref="MemoryChangeResult.Detail"/> say why.</summary>
    Failed,
}

/// <summary>The result of <see cref="IMemorySyncService.ChangeAsync"/>.</summary>
/// <remarks>Carries paths and versions, never the file's content: it may hold a secret.</remarks>
internal sealed record MemoryChangeResult(MemoryChangeOutcome Outcome, SessionSyncFailure Failure, string? Detail, Uri? Registry)
{
    public string? ProjectName { get; init; }

    public string Path { get; init; } = "";

    /// <summary>The file's version now: the one written, or the registry's current one when the write was refused.</summary>
    public int? Version { get; init; }

    /// <summary>Whether the registry already had the content written, so no new version was stored.</summary>
    public bool AlreadyStored { get; init; }

    /// <summary>Where the edited file was kept because it was not stored; <c>null</c> when it was, or came from <c>--from</c>.</summary>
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
/// would put markers over real values. It goes to a file only this user can read, under protostar's own folder, which is
/// removed once the edit is stored and kept, with its path printed, when it is not. Nothing here prints the content.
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
    public async Task<MemoryChangeResult> ChangeAsync(MemoryChangeRequest request, CancellationToken cancellationToken)
    {
        var path = request.Path;
        if (!TryResolveRegistry(request.Registry, out var registry, out var detail))
            return MemoryChangeResult.Fail(SessionSyncFailure.InvalidRegistry, detail, null, path);
        if (MemoryIndex.IsConflictCopy(path))
            return MemoryChangeResult.Fail(SessionSyncFailure.None, $"{path} is a conflict copy a pull wrote beside a file; it is never backed up. Edit the file it sits beside.", registry, path);

        var connected = await ConnectAsync(registry, push: true, cancellationToken, RegistryCapability.MemoryContent, RegistryCapability.MemoryWrite);
        if (connected.Failure != SessionSyncFailure.None)
            return MemoryChangeResult.Fail(connected.Failure, connected.Detail, registry, path);
        var session = connected.Session!;

        var (project, stopped) = await MemoryProjects.FindAsync(
            _api, _projectApi, _projects, session.MachineId, registry, session.AccessToken, request.Project, request.Directory, cancellationToken);
        if (stopped is not null)
        {
            var outcome = stopped.Outcome switch
            {
                MemoryReadOutcome.NotFound => MemoryChangeOutcome.NotFound,
                MemoryReadOutcome.Ambiguous => MemoryChangeOutcome.Ambiguous,
                _ => MemoryChangeOutcome.Failed,
            };
            return new MemoryChangeResult(outcome, stopped.Failure, stopped.Detail, registry) { Path = path, Candidates = stopped.Candidates };
        }

        RemoteMemoryFile? current = null;
        if (!request.Create)
        {
            var file = await _api.GetMemoryFileAsync(registry, session.AccessToken, project.Id, path, cancellationToken);
            if (!file.Ok)
            {
                return file.MemoryUnknown || file.Refused
                    ? new MemoryChangeResult(MemoryChangeOutcome.NotFound, SessionSyncFailure.None,
                        $"{project.Name} has no memory file {path}. Create it with `protostar memory create {path}`.", registry) { Path = path, ProjectName = project.Name }
                    : MemoryChangeResult.Fail(SessionSyncFailure.RegistryUnreachable, file.Error, registry, path) with { ProjectName = project.Name };
            }

            current = file.Value!;
            if (!Convert.ToHexString(SHA256.HashData(current.Content)).Equals(current.Sha256, StringComparison.OrdinalIgnoreCase))
                return MemoryChangeResult.Fail(SessionSyncFailure.RegistryUnreachable, $"The download of {path} did not match its hash. Try again.", registry, path);
        }

        var copies = await CopiesHereAsync(registry, session, project.Id, request, cancellationToken);
        if (copies.Error is { } error)
            return MemoryChangeResult.Fail(SessionSyncFailure.RegistryUnreachable, error, registry, path);
        var remoteSha = current is null ? null : Convert.ToHexStringLower(SHA256.HashData(current.Content));
        var blocked = copies.Targets.Where(t => !Follows(registry, t, path, remoteSha)).Select(t => t.File).ToList();
        if (blocked.Count > 0)
            return new MemoryChangeResult(MemoryChangeOutcome.LocalChanges, SessionSyncFailure.None, null, registry) { Path = path, ProjectName = project.Name, Blocked = blocked };

        var start = current?.Content ?? [];
        var edited = request.From is { } from ? new Edited(from, null, null) : Edit(path, start, request.Editor!);
        var result = new MemoryChangeResult(MemoryChangeOutcome.Written, SessionSyncFailure.None, null, registry) { Path = path, ProjectName = project.Name };
        if (edited.Problem is { } problem)
            return Done(edited, result with { Outcome = MemoryChangeOutcome.EditorFailed, Detail = problem }, keep: false);
        if (edited.Content.AsSpan().SequenceEqual(start) && (current is not null || request.From is null))
            return Done(edited, result with { Outcome = MemoryChangeOutcome.NothingChanged }, keep: false);
        if (edited.Content.Length > MaxFileBytes)
        {
            return Done(edited, result with
            {
                Outcome = MemoryChangeOutcome.TooLarge,
                Detail = $"{path} would be {edited.Content.Length} bytes; a memory file may be at most {MaxFileBytes / 1024} KiB.",
            }, keep: true);
        }

        var answer = await _api.WriteMemoryFileAsync(registry, session.AccessToken, session.MachineId, project.Id, path, edited.Content, current?.Version, cancellationToken);
        if (answer.MachineUnknown)
        {
            // Its database was rebuilt since this machine registered: register again, as a push does.
            var machine = _machine.Get();
            if ((await _machines.RegisterMachineAsync(registry, session.AccessToken, machine.Id, machine.Name, machine.OperatingSystem, cancellationToken)).Ok)
                _machine.MarkRegistered(registry);
            answer = await _api.WriteMemoryFileAsync(registry, session.AccessToken, session.MachineId, project.Id, path, edited.Content, current?.Version, cancellationToken);
        }

        if (!answer.Ok)
        {
            var outcome = answer.MemoryUnknown ? MemoryChangeOutcome.NotFound : MemoryChangeOutcome.Failed;
            return Done(edited, result with { Outcome = outcome, Failure = answer.Refused || answer.MemoryUnknown ? SessionSyncFailure.None : SessionSyncFailure.RegistryUnreachable, Detail = answer.Error }, keep: true);
        }

        var written = answer.Value!;
        if (written.Refusal != MemoryWriteRefusal.None)
        {
            var outcome = written.Refusal == MemoryWriteRefusal.Stale ? MemoryChangeOutcome.Stale : MemoryChangeOutcome.Exists;
            return Done(edited, result with { Outcome = outcome, Version = written.Version, Detail = written.Message }, keep: true);
        }

        var (updated, notUpdated) = UpdateCopies(registry, copies.Targets, path, remoteSha, edited.Content, written.Version);
        return Done(edited, result with { Version = written.Version, AlreadyStored = written.Change == "unchanged", Updated = updated, NotUpdated = notUpdated }, keep: false);
    }

    // ── this machine's copies ─────────────────────────────────────────────────────

    /// <summary>One local copy of the file: in a checkout of the project, in that harness's memory folder.</summary>
    private sealed record CopyHere(Checkout Checkout, string Root, string File);

    // The project's checkouts here, found and resolved as a pull finds them. A memory folder that is a link, or a path
    // that would leave it, is never written, so it is left out.
    private async Task<(List<CopyHere> Targets, string? Error)> CopiesHereAsync(
        Uri registry, Session session, Guid projectId, MemoryChangeRequest request, CancellationToken cancellationToken)
    {
        var harnesses = new List<(IMemoryCapability Memory, HarnessLocation Location)>();
        foreach (var harness in _catalog.All)
        {
            if (harness is IMemoryCapability memory && harness.TryLocate(request.HarnessHome, out var location))
                harnesses.Add((memory, location));
        }

        var targets = new List<CopyHere>();
        foreach (var checkout in Checkouts(registry, harnesses, [], request.Directory))
        {
            var resolved = await _projectApi.ResolveProjectAsync(registry, session.AccessToken, session.MachineId, checkout.Facts, cancellationToken);
            if (!resolved.Ok)
                return ([], resolved.Error);
            if (resolved.Value!.ProjectId != projectId)
                continue;
            var root = checkout.Memory.MemoryFolderFor(checkout.Location, checkout.Directory);
            if (LinkAt(root) is null && LinkAt(Path.GetDirectoryName(root)!) is null && IsSafe(root, request.Path, out var file))
                targets.Add(new CopyHere(checkout, root, file));
        }

        return (targets, null);
    }

    // Whether the copy can follow the registry without losing anything: it is missing and was never synced here, or
    // holds what this machine last synced, or already holds the registry's content. A deletion recorded in the
    // registry counts as synced, so the edit restores the file, as a pull would.
    private bool Follows(Uri registry, CopyHere copy, string path, string? remoteSha)
    {
        var entry = _ledger.Get(registry, copy.Root).GetValueOrDefault(path);
        if (!File.Exists(copy.File))
            return entry is null || entry.Deleted;
        var local = SyncedHashOf(path, copy.File);
        return local is not null && ((entry is { Deleted: false } && local == entry.Sha256) || local == remoteSha);
    }

    private (List<string> Updated, List<(string, string)> NotUpdated) UpdateCopies(
        Uri registry, List<CopyHere> copies, string path, string? remoteSha, byte[] content, int version)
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
            entries[path] = new MemoryLedgerEntry(sha, size, modified, version, DateTimeOffset.UtcNow, entries.GetValueOrDefault(path)?.Deleted ?? false);
            _ledger.Save(registry, copy.Root, entries, MemoryCheckout.Of(copy.Checkout.Facts));
            updated.Add(copy.File);
        }

        return (updated, notUpdated);
    }

    // ── the editor ────────────────────────────────────────────────────────────────

    /// <summary>What came back from the editor: the content, the file it is in, and why it could not be had.</summary>
    private sealed record Edited(byte[] Content, string? File, string? Problem);

    // Opens a private copy of the content and reads it back by path once the editor exits.
    private static Edited Edit(string path, byte[] content, ITextEditor editor)
    {
        var folder = Path.Combine(ProtostarPaths.ConfigDir(), "edit", Guid.NewGuid().ToString("N"));
        try
        {
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(folder);
            else
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw ProtostarPaths.Unwritable(ex);
        }

        // Named as the memory file is, so the editor knows its kind.
        var file = Path.Combine(folder, Path.GetFileName(path));
        File.WriteAllBytes(file, content);
        if (editor.Open(file) is { } problem)
            return new Edited(content, file, problem);
        try
        {
            return new Edited(File.ReadAllBytes(file), file, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Edited(content, file, $"Could not read the edited file back: {ex.Message}");
        }
    }

    // Removes the private copy unless it holds an edit the registry did not take, which is then reported where it is.
    private static MemoryChangeResult Done(Edited edited, MemoryChangeResult result, bool keep)
    {
        if (edited.File is not { } file)
            return result;
        if (keep)
            return result with { KeptAt = file };
        try
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in protostar's own folder, readable by this user alone.
        }

        return result;
    }
}
