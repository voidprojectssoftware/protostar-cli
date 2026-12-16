using System.Text.Json.Nodes;

namespace Protostar.Cli.Harness;

/// <summary>Capability: a harness whose setup (settings, hooks, MCP servers, instruction files) protostar can back up as a configuration document.</summary>
/// <remarks>
/// The harness says what its setup is, entry by entry, as it is on disk (registry ADR 0004), and writes entries back in its
/// own files when a setup is applied (<c>configs pull</c>). Both leave out what is protostar's own (its hooks, its MCP
/// server), which <c>setup</c> manages on every machine. Turning the entries into what may leave the machine (secret values
/// held back, the home folder as <c>~</c>) and back is <see cref="Configurations.ConfigurationDocument"/>'s and
/// <see cref="Configurations.ConfigApply"/>'s job, the same for every harness.
/// </remarks>
internal interface IConfigurationCapability
{
    /// <summary>This machine's setup at <paramref name="location"/>. Never throws: an absent or unreadable file gives no entries and a note.</summary>
    HarnessConfiguration ReadConfiguration(HarnessLocation location);

    /// <summary>Writes <paramref name="writes"/> into the setup at <paramref name="location"/>, each on its own: one that fails does not stop the rest.</summary>
    /// <remarks>Never throws for a file it cannot read or write: that write's outcome says so.</remarks>
    /// <param name="location">The harness setup to write into.</param>
    /// <param name="writes">The entries to write or remove.</param>
    /// <param name="secrets">
    /// The patterns the push to the registry the writes came from holds values back with, which decide whether an MCP server holds
    /// a secret (protostar-cli#363); <see cref="Configurations.SecretMatcher.BuiltIn"/> when <c>null</c>, as with no registry.
    /// </param>
    IReadOnlyList<ConfigurationWriteOutcome> WriteConfiguration(HarnessLocation location, IReadOnlyList<ConfigurationWrite> writes, Configurations.SecretMatcher? secrets = null);
}

/// <summary>One entry to write into a harness setup, or to remove from it.</summary>
/// <param name="Key">The entry key, such as <c>settings/model</c>.</param>
/// <param name="Kind">The entry kind.</param>
/// <param name="Value">The value to write, with this machine's home and secret values in it; <c>null</c> for a file or a removal.</param>
/// <param name="Content">A file's bytes; <c>null</c> for any other kind or a removal.</param>
/// <param name="Executable">Whether a file is written executable.</param>
/// <param name="Remove">Remove the entry instead of writing it.</param>
/// <param name="Shown">For an MCP server, the value as a command may print it: secret values as placeholders.</param>
/// <param name="Folder">For a local-scope MCP server, this machine's checkout of its project, where <c>claude</c> runs.</param>
/// <param name="Previous">For an MCP server this machine has now, its definition, put back if the new one cannot be added.</param>
internal sealed record ConfigurationWrite(
    string Key, string Kind, JsonNode? Value, byte[]? Content = null, bool Executable = false, bool Remove = false,
    JsonNode? Shown = null, string? Folder = null, JsonObject? Previous = null);

/// <summary>What happened to one <see cref="ConfigurationWrite"/>.</summary>
/// <param name="Key">The entry key.</param>
/// <param name="Done">Whether it was written or removed.</param>
/// <param name="Commands">The commands run for it, or, when <paramref name="Done"/> is false and nothing ran, the commands to run; secret values as placeholders.</param>
/// <param name="Problem">Why it was not done; <c>null</c> when it was.</param>
internal sealed record ConfigurationWriteOutcome(string Key, bool Done, IReadOnlyList<string> Commands, string? Problem)
{
    /// <summary>Whether it was left only because this machine lacks an optional tool, such as Claude Code's <c>claude</c> command.</summary>
    /// <remarks>
    /// Not a failure: what else the pull wrote stands, and the same pull writes it once the tool is installed. Such an entry is
    /// shown as skipped (amber) and does not set exit code 1 on its own (council wave 5). Set only by the harness that found
    /// the tool missing, never read from <see cref="Problem"/>'s words.
    /// </remarks>
    public bool Optional { get; init; }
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

    /// <summary>The folders the harness has been used in on this machine, as it records them; candidates for a project's checkout.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];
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
