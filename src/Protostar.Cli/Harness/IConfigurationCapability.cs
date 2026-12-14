using System.Text.Json.Nodes;

namespace Protostar.Cli.Harness;

/// <summary>Capability: a harness whose setup (settings, hooks, MCP servers, instruction files) protostar can back up as a configuration document.</summary>
/// <remarks>
/// The harness says what its setup is, entry by entry, as it is on disk (registry ADR 0004). It never writes, and it leaves out
/// what is protostar's own (its hooks, its MCP server), which <c>setup</c> manages on every machine. Turning the entries into
/// what may leave the machine (secret values held back, the home folder as <c>~</c>) is <see cref="Configurations.ConfigurationDocument"/>'s job,
/// the same for every harness.
/// </remarks>
internal interface IConfigurationCapability
{
    /// <summary>This machine's setup at <paramref name="location"/>. Never throws: an absent or unreadable file gives no entries and a note.</summary>
    HarnessConfiguration ReadConfiguration(HarnessLocation location);
}

/// <summary>A harness setup as read from disk.</summary>
/// <param name="Home">The home folder the harness's paths are under, which a push stores as <c>~</c>.</param>
/// <param name="Entries">The entries, in no particular order.</param>
/// <param name="Notes">What was left out and why, for the person pushing: an unreadable file, a file too large.</param>
internal sealed record HarnessConfiguration(string Home, IReadOnlyList<HarnessConfigurationEntry> Entries, IReadOnlyList<string> Notes)
{
    /// <summary>The MCP servers configured for one folder only (Claude Code's local scope), with the folder as this machine has it.</summary>
    /// <remarks>
    /// Not entries yet: an entry is keyed by the folder's registry project, which only the registry can say, so
    /// <see cref="Configurations.LocalMcpServers"/> places them once the registry has been asked.
    /// </remarks>
    public IReadOnlyList<HarnessLocalMcpServer> LocalMcpServers { get; init; } = [];
}

/// <summary>An MCP server configured for one folder only (Claude Code's local scope).</summary>
/// <param name="Folder">The absolute folder path, as this machine has it; never sent.</param>
/// <param name="Name">The server's name.</param>
/// <param name="Definition">The server's definition, as on disk.</param>
internal sealed record HarnessLocalMcpServer(string Folder, string Name, JsonObject Definition);

/// <summary>One entry of a harness setup as it is on disk.</summary>
/// <param name="Key">The entry key, such as <c>settings/model</c> or <c>file/CLAUDE.md</c>.</param>
/// <param name="Kind">The entry kind: <c>setting</c>, <c>env</c>, <c>hook</c>, <c>mcp-server</c> or <c>file</c>.</param>
/// <param name="Value">The JSON value; <c>null</c> for an <c>env</c> entry, whose value is never read, and for a file.</param>
/// <param name="Content">A file's bytes; <c>null</c> for every other kind.</param>
/// <param name="Executable">Whether a file has its executable bit set.</param>
internal sealed record HarnessConfigurationEntry(string Key, string Kind, JsonNode? Value, byte[]? Content = null, bool Executable = false);
