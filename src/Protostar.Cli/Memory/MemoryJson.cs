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
        ["projects"] = new JsonArray([.. projects.Select(p => (JsonNode)new JsonObject { ["projectId"] = p.ProjectId, ["project"] = p.ProjectName, ["files"] = p.Files })]),
    };

    /// <summary>A <c>memories list</c> record: one file of one project, with each machine's copy.</summary>
    public static JsonNode FileRecord(MemoryListedProject project, MemoryListedFile file) => JsonSerializer.SerializeToNode(
        new FileRow(
            "file", file.Id, project.ProjectId, project.Name, file.Path, file.Versions, file.UpdatedAt, file.DeletedAt, file.Erased ? true : null,
            [.. file.Copies.Select(c => new CopyRow(c.MachineId, c.MachineName, c.ThisMachine ? true : null, c.Folder, c.Version, c.DeletedAt, c.State))]),
        TranscriptJson.Options)!;

    /// <summary>A <c>memories list</c> record for a local memory folder that was not backed up: <c>kind</c> is <c>unknown</c> when its project could not be found, <c>shared</c> when its checkout's memory is backed up from another folder.</summary>
    public static JsonNode SkippedRecord(SkippedMemoryFolder skipped) =>
        new JsonObject { ["type"] = "skippedFolder", ["kind"] = skipped.Shared ? "shared" : "unknown", ["folder"] = skipped.Folder, ["reason"] = skipped.Reason };

    /// <summary>The <c>memories show</c> record: one version of one file, with its redacted text.</summary>
    public static JsonNode ShowRecord(RemoteMemoryContent project, RemoteMemoryFile file) => JsonSerializer.SerializeToNode(
        new ShowRow(
            file.Id, project.ProjectId, project.ProjectName, file.Path, file.Version, file.Current, file.MachineId, file.MachineName,
            file.DeletedEverywhere ? true : null, Encoding.UTF8.GetString(file.Content)),
        TranscriptJson.Options)!;

    private sealed record FileRow(
        string Type, Guid? Id, Guid? ProjectId, string Project, string Path, int? Versions, DateTimeOffset? UpdatedAt, DateTimeOffset? DeletedAt, bool? Erased,
        IReadOnlyList<CopyRow> Copies);

    private sealed record CopyRow(
        Guid MachineId, string? MachineName, bool? ThisMachine, string Folder, int? Version, DateTimeOffset? DeletedAt, MemoryLocalState? State);

    private sealed record ShowRow(
        Guid? Id, Guid ProjectId, string Project, string Path, int Version, bool Current, Guid MachineId, string? MachineName, bool? DeletedEverywhere, string Content);
}
