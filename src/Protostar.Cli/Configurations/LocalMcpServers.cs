using System.Text.Json.Nodes;
using Protostar.Cli.Harness;

namespace Protostar.Cli.Configurations;

/// <summary>Where the registry places a folder that has local-scope MCP servers.</summary>
/// <param name="Folder">The folder, as this machine has it.</param>
/// <param name="ProjectId">The folder's registry project; <c>null</c> when it has none, and its servers are skipped.</param>
/// <param name="ProjectName">The project's name, for notes.</param>
/// <param name="MainWorktree">Whether the folder is its checkout's main worktree, whose servers win when two folders of one project disagree.</param>
/// <param name="Reason">Why a folder with no project was skipped, for the person pushing.</param>
internal sealed record FolderPlace(string Folder, Guid? ProjectId, string? ProjectName, bool MainWorktree, string? Reason);

/// <summary>A folder whose local-scope MCP servers were not backed up, and why.</summary>
/// <param name="Folder">The folder, as this machine has it; shown, never sent.</param>
/// <param name="Servers">The servers' names, sorted.</param>
/// <param name="Reason">Why, such as that the registry has no project for it.</param>
internal sealed record SkippedFolder(string Folder, IReadOnlyList<string> Servers, string Reason);

/// <summary>Local-scope MCP servers placed by project: the entries, the folders skipped, and notes on folders that disagreed.</summary>
internal sealed record PlacedServers(IReadOnlyList<HarnessConfigurationEntry> Entries, IReadOnlyList<SkippedFolder> Skipped, IReadOnlyList<string> Notes);

/// <summary>Turns Claude Code's local-scope MCP servers into <c>mcp/PROJECT/NAME</c> entries keyed by registry project (protostar-cli#229).</summary>
/// <remarks>
/// <para>
/// A local-scope server is keyed by its folder's absolute path on disk, which differs between machines, so the entry is keyed
/// by the folder's registry project id instead (registry ADR 0002): the same on every machine that has the checkout. The
/// folder path is never sent. A folder the registry has no project for is skipped and listed, not stored under a path.
/// </para>
/// <para>
/// Two folders can place in one project (worktrees of one repo, or a subfolder opened on its own). A server named in both
/// with the same definition is one entry. With different definitions, the main worktree's wins, else the folder that sorts
/// first, and a note names the other, so the document is the same however the folders were listed.
/// </para>
/// </remarks>
internal static class LocalMcpServers
{
    /// <summary>The entry kind of every MCP server, user or local scope.</summary>
    public const string Kind = "mcp-server";

    /// <summary>The entry key of a local-scope server: <c>mcp/PROJECT ID/NAME</c>, the id lowercase with hyphens.</summary>
    public static string Key(Guid projectId, string name) => $"mcp/{projectId:D}/{name}";

    /// <summary>Places <paramref name="servers"/> by <paramref name="places"/>, which has one place per folder among them.</summary>
    public static PlacedServers Place(
        IReadOnlyList<HarnessLocalMcpServer> servers, IReadOnlyDictionary<string, FolderPlace> places)
    {
        var skipped = servers
            .Where(s => places[s.Folder].ProjectId is null)
            .GroupBy(s => s.Folder, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new SkippedFolder(g.Key, [.. g.Select(s => s.Name).Order(StringComparer.Ordinal)], places[g.Key].Reason ?? "it is not a project in the registry"))
            .ToList();

        var entries = new List<HarnessConfigurationEntry>();
        var notes = new List<string>();
        var placed = servers
            .Where(s => places[s.Folder].ProjectId is not null)
            .GroupBy(s => Key(places[s.Folder].ProjectId!.Value, s.Name), StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);
        foreach (var group in placed)
        {
            var ordered = group
                .OrderByDescending(s => places[s.Folder].MainWorktree)
                .ThenBy(s => s.Folder, StringComparer.Ordinal)
                .ToList();
            var kept = ordered[0];
            entries.Add(new HarnessConfigurationEntry(group.Key, Kind, kept.Definition.DeepClone()));

            foreach (var other in ordered.Skip(1).Where(o => !JsonNode.DeepEquals(o.Definition, kept.Definition)))
            {
                notes.Add($"The MCP server '{kept.Name}' is set differently in {other.Folder} and {kept.Folder}, both in project "
                    + $"{places[kept.Folder].ProjectName}; backed up the one in {kept.Folder}.");
            }
        }

        return new PlacedServers(entries, skipped, notes);
    }
}
