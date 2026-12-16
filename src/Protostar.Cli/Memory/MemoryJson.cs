using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Memory;

/// <summary>The records <c>memories list</c> and <c>memories show</c> print with <c>--json</c>, under the contract of <see cref="Sessions.SessionsJson"/>.</summary>
internal static class MemoryJson
{
    /// <summary>A project name matches more than one project with memory; the error's <c>projects</c> lists them.</summary>
    public const string AmbiguousProject = "ambiguous_project";

    /// <summary>The <c>projects</c> an error lists to choose from.</summary>
    public static JsonObject Projects(IReadOnlyList<RemoteMemoryProject> projects) => new()
    {
        ["projects"] = new JsonArray([.. projects.Select(p => (JsonNode)new JsonObject { ["projectId"] = p.ProjectId, ["project"] = p.ProjectName, ["origin"] = p.ProjectOrigin, ["files"] = p.Files > 0 ? (JsonNode)p.Files : null })]),
    };

    /// <summary>A <c>memories list</c> record: one file of one project, with each machine's copy.</summary>
    public static JsonNode FileRecord(MemoryListedProject project, MemoryListedFile file) => JsonSerializer.SerializeToNode(
        new FileRow(
            "file", file.Id, project.ProjectId, project.Name, file.Path, file.Versions, file.UpdatedAt, file.WrittenAt, file.DeletedAt, file.Erased ? true : null,
            [.. file.Copies.Select(c => new CopyRow(c.MachineId, c.MachineName, c.ThisMachine ? true : null, c.Folder, c.Version, c.DeletedAt, c.State))]),
        TranscriptJson.Options)!;

    /// <summary>A <c>memories list</c> record for a local memory folder that was not backed up: <c>kind</c> is <c>unknown</c> when its project could not be found, <c>shared</c> when its checkout's memory is backed up from another folder.</summary>
    public static JsonNode SkippedRecord(SkippedMemoryFolder skipped) =>
        new JsonObject { ["type"] = "skippedFolder", ["kind"] = skipped.Shared ? "shared" : "unknown", ["folder"] = skipped.Folder, ["reason"] = skipped.Reason };

    /// <summary>The <c>memories show</c> record: one version of one file, with its redacted text.</summary>
    public static JsonNode ShowRecord(RemoteMemoryContent project, RemoteMemoryFile file) => JsonSerializer.SerializeToNode(
        new ShowRow(
            file.Id, project.ProjectId, project.ProjectName, file.Path, file.Version, file.Current, file.MachineId, file.MachineName,
            file.DeletedEverywhere ? true : null, Encoding.UTF8.GetString(file.Content), file.Provenance, file.WrittenAt),
        TranscriptJson.Options)!;

    /// <summary>A <c>memories push</c> record: one memory folder on this machine and what the push did with it.</summary>
    public static JsonNode PushRecord(MemoryFolderOutcome folder) => JsonSerializer.SerializeToNode(
        new PushRow(
            "folder", folder.Folder, folder.Directory, folder.ProjectName, folder.Uploaded, folder.Deleted, folder.UpToDate,
            folder.Oversized.Count == 0 ? null : [.. folder.Oversized.Select(o => new OversizedRow(o.Path, o.Size))],
            folder.Conflicts.Count == 0 ? null : folder.Conflicts, folder.Erased.Count == 0 ? null : folder.Erased, folder.Placed ? true : null,
            folder.Error),
        TranscriptJson.Options)!;

    /// <summary>A pull record, as <c>sync --json</c> prints it: one checkout the registry's memory was brought to.</summary>
    public static JsonNode PullRecord(MemoryPullFolder folder) => JsonSerializer.SerializeToNode(
        new PullRow(
            "folder", folder.ProjectName, folder.Directory, folder.Written, folder.Updated, folder.UpToDate,
            folder.Notes.Count == 0 ? null : [.. folder.Notes.Select(n => new NoteRow(n.Path, n.Kind, n.Machines.Count == 0 ? null : n.Machines, n.Detail))],
            folder.Error),
        TranscriptJson.Options)!;

    /// <summary>The object <c>memories create --json</c> and <c>memories edit --json</c> print when the file was stored, or nothing needed sending.</summary>
    /// <remarks>Paths, ids and versions, never the file's content.</remarks>
    public static JsonObject ChangeRecord(MemoryChangeResult result, bool create)
    {
        var record = new JsonObject
        {
            ["outcome"] = result.Outcome == MemoryChangeOutcome.NothingChanged ? "unchanged"
                : result.AlreadyStored ? "alreadyStored"
                : create ? "created" : "saved",
            ["path"] = result.Path,
        };
        if (result.Id is { } id)
            record["id"] = id;
        if (result.ProjectName is { } project)
            record["project"] = project;
        if (result.Outcome == MemoryChangeOutcome.Written)
        {
            record["version"] = result.Version;
            record["updated"] = new JsonArray([.. result.Updated.Select(f => (JsonNode)f)]);
            record["notUpdated"] = new JsonArray([.. result.NotUpdated.Select(n => (JsonNode)new JsonObject { ["file"] = n.File, ["reason"] = n.Reason })]);
        }

        return record;
    }

    /// <summary>The object <c>memories move --json</c> prints: where the file is now, and where it was.</summary>
    public static JsonObject MoveRecord(MemoryMoveResult result)
    {
        var answer = result.Answer!;
        var record = new JsonObject
        {
            ["outcome"] = result.Outcome == MemoryMoveOutcome.Merged ? "merged" : "moved",
            ["id"] = answer.Id,
            ["projectId"] = answer.ProjectId,
            ["project"] = answer.ProjectName,
            ["path"] = answer.Path,
        };
        if (answer.From is { } from)
            record["from"] = new JsonObject { ["projectId"] = from.ProjectId, ["project"] = from.ProjectName, ["path"] = from.Path };
        if (result.Outcome == MemoryMoveOutcome.Merged && answer.Id != result.Request.Id)
            record["mergedFrom"] = result.Request.Id;
        return record;
    }

    /// <summary>A <c>memories pull</c> record for a project with memory in the registry and no checkout on this machine.</summary>
    public static JsonNode NotHereRecord(MemoryPullAbsent absent) =>
        new JsonObject { ["type"] = "notHere", ["projectId"] = absent.ProjectId, ["project"] = absent.ProjectName, ["files"] = absent.Files };

    private sealed record PushRow(
        string Type, string Folder, string Directory, string? Project, int Uploaded, int Deleted, int UpToDate, IReadOnlyList<OversizedRow>? Oversized,
        IReadOnlyList<string>? Conflicts, IReadOnlyList<string>? Erased, bool? Placed, string? Error);

    private sealed record OversizedRow(string Path, long Size);

    private sealed record PullRow(
        string Type, string Project, string Directory, int Written, int Updated, int UpToDate, IReadOnlyList<NoteRow>? Notes, string? Error);

    private sealed record NoteRow(string Path, MemoryPullNoteKind Kind, IReadOnlyList<string>? Machines, string? Detail);

    private sealed record FileRow(
        string Type, Guid? Id, Guid? ProjectId, string Project, string Path, int? Versions, DateTimeOffset? UpdatedAt, DateTimeOffset? WrittenAt, DateTimeOffset? DeletedAt,
        bool? Erased, IReadOnlyList<CopyRow> Copies);

    private sealed record CopyRow(
        Guid MachineId, string? MachineName, bool? ThisMachine, string Folder, int? Version, DateTimeOffset? DeletedAt, MemoryLocalState? State);

    private sealed record ShowRow(
        Guid? Id, Guid ProjectId, string Project, string Path, int Version, bool Current, Guid MachineId, string? MachineName, bool? DeletedEverywhere, string Content,
        RegistryProvenance? Provenance, DateTimeOffset? WrittenAt);
}
