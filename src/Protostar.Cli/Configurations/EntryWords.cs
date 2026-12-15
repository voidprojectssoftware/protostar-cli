using System.Text.Json.Nodes;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Configurations;

/// <summary>A setup entry in a few words: the name a plan's line gives it, its value summarised, and what a backup changed.</summary>
/// <remarks>
/// Council wave 6: the settings preview printed raw JSON (<c>settings/permissions {"deny":[...],"allow":[...]}</c>), and
/// testers asked for fewer words. Every entry still gets its own line, so nothing is hidden; only how it is named and what
/// its value says are shorter. <c>--verbose</c> shows the keys and values in full. Plain text: the caller escapes it.
/// </remarks>
internal static class EntryWords
{
    // A value longer than this is cut at its end: a plan's line is read in one glance.
    private const int MaxValue = 60;

    // Settings whose key reads poorly as a name.
    private static readonly Dictionary<string, string> SettingNames = new(StringComparer.Ordinal)
    {
        ["statusLine"] = "status line",
        ["outputStyle"] = "output style",
        ["apiKeyHelper"] = "API key helper",
        ["enabledPlugins"] = "enabled plugins",
    };

    /// <summary>The entry's name for people: <c>model</c>, <c>status line</c>, <c>MCP server linear</c>, <c>CLAUDE.md</c>.</summary>
    /// <param name="key">The entry key, such as <c>settings/model</c>.</param>
    public static string Name(string key)
    {
        var parts = key.Split('/');
        return parts switch
        {
            ["settings", "env", var name] => $"env {name}",
            ["settings", var setting] => SettingNames.GetValueOrDefault(setting, setting),
            ["hooks", var hookEvent, ""] => $"hook {hookEvent}",
            ["hooks", var hookEvent, ..] => $"hook {hookEvent} ({string.Join('/', parts[2..])})",
            ["mcp", var name] => $"MCP server {name}",
            // Local scope: the project is an id, so a short one tells two servers of one name apart.
            ["mcp", var project, var name] => $"MCP server {name} (project {(project.Length > 8 ? project[..8] : project)})",
            ["file", ..] => string.Join('/', parts[1..]),
            ["marketplace", var name] => $"marketplace {name}",
            ["plugin", ..] => $"plugin {string.Join('/', parts[1..])}",
            _ => key,
        };
    }

    /// <summary>An entry's value in a few words: <c>opus</c>, <c>7 allow, 3 deny</c>, <c>http, https://mcp.linear.app/mcp</c>, <c>494 bytes</c>.</summary>
    /// <param name="entry">The entry as the registry sends it: <c>key</c>, <c>kind</c>, and <c>value</c>, a file's <c>size</c>, or <c>heldBack</c>.</param>
    /// <returns><c>null</c> when there is nothing to say beyond its name, as for an <c>env</c> name.</returns>
    public static string? Value(JsonObject entry)
    {
        if (IsHeldBack(entry))
            return entry["secretType"] is JsonValue type ? $"held back ({type})" : "held back";

        var key = entry["key"]?.GetValue<string>() ?? "";
        var value = entry["value"];
        var words = entry["kind"]?.GetValue<string>() switch
        {
            "env" => null,
            "file" => $"{entry["size"]} bytes{(entry["executable"] is not null ? ", executable" : "")}",
            "hook" => Hook(value),
            LocalMcpServers.Kind => Server(value),
            PluginEntries.MarketplaceKind => Marketplace(value),
            PluginEntries.PluginKind => value?["version"] is JsonValue v ? $"version {v}" : null,
            _ when key == "settings/permissions" && value is JsonObject permissions => Permissions(permissions),
            _ when key == "settings/statusLine" && value?["command"] is JsonValue command => Text(command),
            _ => Any(value),
        };
        return words is null ? null : Cut(words);
    }

    /// <summary>A held-back value this machine lacks, as <c>configs secrets</c> keys it, for people: its name, then where it goes.</summary>
    /// <param name="key">Such as <c>settings/env/PNPM_HOME</c> or <c>mcp/postgres/env/DATABASE_URL</c>.</param>
    public static (string Name, string? Where) Secret(string key) => key.Split('/') switch
    {
        ["settings", "env", var name] => (name, "env"),
        ["mcp", var server, "env", var name] => (name, $"MCP server {server}"),
        ["mcp", var server, "headers", var name] => (name, $"header of MCP server {server}"),
        ["mcp", var project, var server, "env", var name] => (name, $"MCP server {server} (project {(project.Length > 8 ? project[..8] : project)})"),
        ["mcp", var project, var server, "headers", var name] => (name, $"header of MCP server {server} (project {(project.Length > 8 ? project[..8] : project)})"),
        _ => (key, null),
    };

    /// <summary>What changed between two versions of a setup, in a few words: <c>model and 2 permission rules</c>, or by kind when there are many: <c>6 settings and 3 files</c>.</summary>
    /// <param name="entries">The registry's diff, the earlier version on the left.</param>
    /// <returns><c>null</c> when the diff names nothing.</returns>
    public static string? Changes(IReadOnlyList<ConfigDiffEntry> entries)
    {
        const int Named = 4;
        var parts = entries.OrderBy(e => e.Key, StringComparer.Ordinal).Select(Change).Distinct(StringComparer.Ordinal).ToList();
        if (parts.Count > Named)
        {
            // Past a few names a list is noise: count them by kind instead.
            parts = [.. entries.GroupBy(e => Kind(e.Key)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Count() == 1 ? $"1 {g.Key}" : $"{g.Count()} {g.Key}s")];
        }

        return parts.Count switch
        {
            0 => null,
            1 => parts[0],
            _ => $"{string.Join(", ", parts[..^1])} and {parts[^1]}",
        };
    }

    private static string Kind(string key) => key.Split('/')[0] switch
    {
        "settings" => "setting",
        "mcp" => "MCP server",
        "hooks" => "hook",
        var kind => kind,
    };

    // Permission rules are counted one by one, since a rule is what a person adds; any other entry is named.
    private static string Change(ConfigDiffEntry entry)
    {
        if (entry.Key == "settings/permissions" && entry.Left?["value"] is JsonObject before && entry.Right?["value"] is JsonObject after)
        {
            var rules = new[] { "allow", "deny", "ask" }.Sum(list =>
            {
                var differing = Rules(before, list);
                differing.SymmetricExceptWith(Rules(after, list));
                return differing.Count;
            });
            if (rules > 0)
                return rules == 1 ? "1 permission rule" : $"{rules} permission rules";
        }

        return Name(entry.Key);
    }

    private static HashSet<string> Rules(JsonObject permissions, string list) =>
        permissions[list] is JsonArray rules ? [.. rules.Select(r => r?.ToJsonString() ?? "null")] : [];

    private static string Permissions(JsonObject permissions)
    {
        var parts = new List<string>();
        foreach (var list in new[] { "allow", "deny", "ask" })
        {
            if (permissions[list] is JsonArray rules)
                parts.Add($"{rules.Count} {list}");
        }

        if (permissions["additionalDirectories"] is JsonArray { Count: > 0 } folders)
            parts.Add(folders.Count == 1 ? "1 more folder" : $"{folders.Count} more folders");
        if (permissions["defaultMode"] is JsonValue mode && mode.ToString() != "default")
            parts.Add($"mode {mode}");
        return parts.Count > 0 ? string.Join(", ", parts) : Any(permissions)!;
    }

    // An MCP server by how it is reached: its type, then its URL or command line.
    private static string? Server(JsonNode? value)
    {
        if (value is not JsonObject server)
            return Any(value);
        var type = server["type"] is JsonValue t ? t.ToString() : server["command"] is not null ? "stdio" : null;
        var where = server["url"] is JsonValue url ? Text(url)
            : server["command"] is JsonValue command ? string.Join(' ', new[] { Text(command) }.Concat(server["args"] is JsonArray args ? args.Select(Text) : []))
            : null;
        return (type, where) switch
        {
            (null, null) => Any(value),
            (null, _) => where,
            (_, null) => type,
            _ => $"{type}, {where}",
        };
    }

    private static string? Hook(JsonNode? value)
    {
        if (value is not JsonArray handlers)
            return Any(value);
        return handlers is [JsonObject { } only] && only["command"] is JsonValue command ? Text(command)
            : handlers.Count == 1 ? "1 hook" : $"{handlers.Count} hooks";
    }

    private static string? Marketplace(JsonNode? value) =>
        value is JsonObject source && source["source"] is JsonValue type && (source["repo"] ?? source["url"] ?? source["path"]) is JsonValue where
            ? $"{type} {Text(where)}"
            : Any(value);

    // Anything else: a string or number as it is, a list by its length, an object by its first few names.
    private static string? Any(JsonNode? value) => value switch
    {
        null => null,
        JsonObject { Count: 0 } => "empty",
        JsonObject o when IsHeldBack(o) => "held back",
        JsonObject o => o.Count <= 3 ? string.Join(", ", o.Select(p => p.Key)) : $"{string.Join(", ", o.Take(2).Select(p => p.Key))} and {o.Count - 2} more",
        JsonArray { Count: 1 } a => a[0] is JsonValue one ? Text(one) : "1 item",
        JsonArray a => $"{a.Count} items",
        _ => Text(value),
    };

    private static string Text(JsonNode? node) => node switch
    {
        JsonObject o when IsHeldBack(o) => "(held back)",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        null => "null",
        _ => node.ToJsonString(),
    };

    private static bool IsHeldBack(JsonObject node) => node["heldBack"] is JsonValue held && held.TryGetValue<bool>(out var isHeld) && isHeld;

    private static string Cut(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length <= MaxValue ? line : line[..(MaxValue - 1)] + "…";
    }
}
