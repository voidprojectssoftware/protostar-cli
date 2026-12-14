using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Protostar.Cli.Harness.ClaudeCode;

/// <summary>Claude Code's configuration capability: its setup read as entries (registry ADR 0004).</summary>
/// <remarks>
/// <para>
/// From <c>settings.json</c>: one <c>settings/KEY</c> entry per top-level key, the <c>env</c> block as names only
/// (<c>settings/env/NAME</c>; the values are never read into an entry), and the <c>hooks</c> block as one
/// <c>hooks/EVENT/MATCHER</c> entry per event and matcher, without protostar's own capture hooks (recognised by the same
/// test <c>install-hooks</c> uses). From the <c>mcpServers</c> object of <c>~/.claude.json</c>: one <c>mcp/NAME</c> entry
/// per server, without the one that runs <c>protostar mcp</c>; nothing else in that file is read. Files under the folder:
/// <c>CLAUDE.md</c>, <c>keybindings.json</c>, <c>commands/**/*.md</c>, <c>output-styles/**/*.md</c>, and any file under it a
/// hook or the status line names. From <c>plugins/</c>: one <c>marketplace/NAME</c> entry per known marketplace, its source
/// only, and one <c>plugin/NAME@MARKETPLACE</c> entry per user-scope install, its version only (protostar-cli#217).
/// </para>
/// <para>
/// Never read: <c>settings.local.json</c>, <c>.credentials.json</c>, <c>skills/</c>, <c>agents/</c>, <c>projects/</c>,
/// the rest of <c>plugins/</c> (its caches, clones and install paths), history, sessions and caches. <c>~/.claude.json</c> is rewritten by a running Claude Code, so it
/// is read shared and tolerantly: a file caught mid-write gives no MCP entries and a note, and is never written.
/// </para>
/// </remarks>
internal sealed partial class ClaudeCodeHarness : IConfigurationCapability
{
    /// <summary>The largest file a snapshot takes, as the registry's limit; a larger one is left out with a note.</summary>
    internal const long MaxConfigurationFileBytes = 1024 * 1024;

    // Folders and files under the config folder a hook may name but a snapshot never takes: their own modules, or secrets.
    private static readonly string[] NeverTaken = ["skills/", "agents/", "projects/", "plugins/", ".credentials.json", "settings.local.json"];

    /// <inheritdoc />
    public HarnessConfiguration ReadConfiguration(HarnessLocation location)
    {
        var entries = new List<HarnessConfigurationEntry>();
        var notes = new List<string>();
        var commands = new List<string>();

        if (ReadJson(location.SettingsPath, notes) is { } settings)
            entries.AddRange(SettingsEntries(settings, commands));

        var local = new List<HarnessLocalMcpServer>();
        var folders = new List<string>();
        if (ReadJson(UserStatePath(location), notes) is { } state)
        {
            if (state["mcpServers"] is JsonObject servers)
            {
                foreach (var (name, server) in servers)
                {
                    if (server is JsonObject definition && !IsProtostarServer(definition))
                        entries.Add(new HarnessConfigurationEntry($"mcp/{name}", "mcp-server", definition.DeepClone()));
                }
            }

            // Local scope: projects.<absolute folder>.mcpServers. Nothing else under projects is read.
            if (state["projects"] is JsonObject projects)
            {
                foreach (var (folder, project) in projects)
                {
                    folders.Add(folder);
                    if (project?["mcpServers"] is not JsonObject folderServers)
                        continue;
                    foreach (var (name, server) in folderServers)
                    {
                        if (server is JsonObject definition && !IsProtostarServer(definition))
                            local.Add(new HarnessLocalMcpServer(folder, name, definition.DeepClone().AsObject()));
                    }
                }
            }
        }

        entries.AddRange(ReadPlugins(location.ConfigDir, notes));

        var files = new SortedSet<string>(StringComparer.Ordinal) { "CLAUDE.md", "keybindings.json" };
        foreach (var folder in new[] { "commands", "output-styles" })
        {
            var root = Path.Combine(location.ConfigDir, folder);
            if (Directory.Exists(root))
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories))
                    files.Add(Path.GetRelativePath(location.ConfigDir, file).Replace('\\', '/'));
            }
        }

        foreach (var command in commands)
            files.UnionWith(NamedFiles(command, location.ConfigDir));

        foreach (var relative in files)
        {
            var path = Path.Combine(location.ConfigDir, relative);
            if (!File.Exists(path))
                continue;
            var info = new FileInfo(path);
            if (info.Length > MaxConfigurationFileBytes)
            {
                notes.Add($"Left out {relative}: {info.Length} bytes is over the {MaxConfigurationFileBytes / 1024} KiB a file may be.");
                continue;
            }

            try
            {
                entries.Add(new HarnessConfigurationEntry($"file/{relative}", "file", null, File.ReadAllBytes(path), IsExecutable(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notes.Add($"Left out {relative}: {ex.Message}");
            }
        }

        return new HarnessConfiguration(_home, entries, notes) { LocalMcpServers = local, Folders = folders };
    }

    // marketplace/NAME from plugins/known_marketplaces.json, its source only; plugin/NAME@MARKETPLACE from
    // plugins/installed_plugins.json, user-scope installs only, with the version. Install paths, clone folders and dates are
    // this machine's and never read into an entry. installed_plugins.json has held one install per plugin (an object with no
    // scope, all of them user scope) and, since its version 2, a list of installs each with its scope.
    private static IEnumerable<HarnessConfigurationEntry> ReadPlugins(string configDir, List<string> notes)
    {
        var plugins = Path.Combine(configDir, "plugins");
        if (ReadJson(Path.Combine(plugins, "known_marketplaces.json"), notes) is { } marketplaces)
        {
            foreach (var (name, marketplace) in marketplaces)
            {
                if (marketplace?["source"] is JsonObject source)
                    yield return new HarnessConfigurationEntry($"marketplace/{name}", Configurations.PluginEntries.MarketplaceKind, source.DeepClone());
            }
        }

        if (ReadJson(Path.Combine(plugins, "installed_plugins.json"), notes)?["plugins"] is not JsonObject installed)
            yield break;
        foreach (var (id, installs) in installed)
        {
            var user = installs switch
            {
                JsonArray list => list.OfType<JsonObject>().FirstOrDefault(i => i["scope"] is JsonValue s && s.TryGetValue<string>(out var scope) && scope == "user"),
                JsonObject one when one["scope"] is null || (one["scope"] is JsonValue s && s.TryGetValue<string>(out var scope) && scope == "user") => one,
                _ => null,
            };
            if (user is null || Configurations.PluginEntries.MarketplaceOf(id) is null)
                continue;

            var value = new JsonObject();
            if (user["version"] is JsonValue v && v.TryGetValue<string>(out var version) && version.Length > 0)
                value["version"] = version;
            yield return new HarnessConfigurationEntry($"plugin/{id}", Configurations.PluginEntries.PluginKind, value);
        }
    }

    /// <summary>The file holding Claude Code's user state, <c>mcpServers</c> among it.</summary>
    /// <remarks>
    /// <c>~/.claude.json</c> beside the default folder; inside the folder when it was moved (<c>CLAUDE_CONFIG_DIR</c>, or a
    /// root protostar was pointed at), which is where Claude Code keeps it then.
    /// </remarks>
    internal string UserStatePath(HarnessLocation location)
    {
        var standard = Path.Combine(_home, ".claude");
        var moved = !string.Equals(Path.GetFullPath(location.ConfigDir).TrimEnd('/', '\\'), Path.GetFullPath(standard).TrimEnd('/', '\\'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        return moved ? Path.Combine(location.ConfigDir, ".claude.json") : Path.Combine(_home, ".claude.json");
    }

    private static IEnumerable<HarnessConfigurationEntry> SettingsEntries(JsonObject settings, List<string> commands)
    {
        foreach (var (key, value) in settings)
        {
            switch (key)
            {
                case "env" when value is JsonObject env:
                    // Names only: the value is not even copied into the entry.
                    foreach (var name in env.Select(p => p.Key))
                        yield return new HarnessConfigurationEntry($"settings/env/{name}", "env", null);
                    break;

                case "hooks" when value is JsonObject hooks:
                    foreach (var entry in HookEntries(hooks, commands))
                        yield return entry;
                    break;

                default:
                    if (key == "statusLine" && value?["command"] is JsonValue command && command.TryGetValue<string>(out var line))
                        commands.Add(line);
                    yield return new HarnessConfigurationEntry($"settings/{key}", "setting", value?.DeepClone());
                    break;
            }
        }
    }

    // One entry per event and matcher; two groups with one matcher are one entry with both groups' hooks.
    private static IEnumerable<HarnessConfigurationEntry> HookEntries(JsonObject hooks, List<string> commands)
    {
        var byKey = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
        foreach (var (eventName, groups) in hooks)
        {
            if (groups is not JsonArray list)
                continue;
            foreach (var group in list.OfType<JsonObject>())
            {
                if (group["hooks"] is not JsonArray handlers)
                    continue;
                var kept = handlers.Where(h => h is not JsonObject handler || !IsManaged(handler)).Select(h => h?.DeepClone()).ToList();
                if (kept.Count == 0)
                    continue;

                var matcher = group["matcher"] is JsonValue m && m.TryGetValue<string>(out var text) ? text : "";
                var key = $"hooks/{eventName}/{matcher}";
                if (!byKey.TryGetValue(key, out var collected))
                    byKey[key] = collected = [];
                foreach (var handler in kept)
                {
                    if (handler?["command"] is JsonValue c && c.TryGetValue<string>(out var command))
                        commands.Add(command);
                    collected.Add(handler);
                }
            }
        }

        return byKey.Select(p => new HarnessConfigurationEntry(p.Key, "hook", p.Value));
    }

    // The server setup registers (McpRegistrar): this binary, or any protostar, with the one argument "mcp".
    private static bool IsProtostarServer(JsonObject server) =>
        server["command"] is JsonValue command && command.TryGetValue<string>(out var path)
        && Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/')[^1]).Equals("protostar", StringComparison.OrdinalIgnoreCase)
        && server["args"] is JsonArray { Count: 1 } args && args[0] is JsonValue arg && arg.TryGetValue<string>(out var first) && first == "mcp";

    /// <summary>The files under <paramref name="configDir"/> that <paramref name="command"/> names, relative to it with <c>/</c> separators.</summary>
    /// <remarks>
    /// A path is recognised by how it starts: the folder itself with either separator (ignoring case on Windows), or, for the
    /// default folder, <c>~/.claude</c>, <c>$HOME/.claude</c>, <c>${HOME}/.claude</c> or <c>%USERPROFILE%\.claude</c>. A path
    /// that leaves the folder, or reaches a part a snapshot never takes, is not a file of the snapshot; the command is kept as
    /// it is either way.
    /// </remarks>
    internal IEnumerable<string> NamedFiles(string command, string configDir)
    {
        var prefixes = new List<string> { AnySeparator(configDir.TrimEnd('/', '\\')) };
        if (PathsEqual(configDir, Path.Combine(_home, ".claude")))
            prefixes.Add(@"(?:~|\$HOME|\$\{HOME\}|%USERPROFILE%)[\\/]\.claude");

        var options = OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None;
        var pattern = $@"(?:{string.Join('|', prefixes)})[\\/](?<rest>[^\s""'`;|&<>()]+)";
        foreach (Match match in Regex.Matches(command, pattern, options | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            var relative = match.Groups["rest"].Value.Replace('\\', '/');
            if (relative.Split('/').Any(s => s is "" or "." or "..") || NeverTaken.Any(n => relative.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
                continue;
            yield return relative;
        }
    }

    /// <summary>A regex for <paramref name="path"/> that takes either separator between its segments.</summary>
    internal static string AnySeparator(string path) => string.Join(@"[\\/]", path.Split('/', '\\').Select(Regex.Escape));

    private static bool PathsEqual(string a, string b) => string.Equals(
        Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool IsExecutable(string path) =>
        !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0;

    // Read shared, since Claude Code may be writing it; anything but a JSON object is a note, never an exception.
    private static JsonObject? ReadJson(string path, List<string> notes)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (JsonNode.Parse(reader.ReadToEnd(), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) is JsonObject root)
                return root;
            notes.Add($"Left out {path}: it is not a JSON object.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            notes.Add($"Left out {path}: it could not be read as JSON ({ex.GetType().Name}).");
        }

        return null;
    }
}
