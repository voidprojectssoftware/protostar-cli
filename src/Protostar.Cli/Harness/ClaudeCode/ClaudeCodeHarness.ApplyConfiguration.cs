using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Harness.ClaudeCode;

/// <summary>Claude Code's half of <c>configs pull</c>: writing entries back into its files.</summary>
/// <remarks>
/// <para>
/// Settings and hooks: <c>settings.json</c> is read once, changed key by key, and written once through a temporary file,
/// so a reader never sees half of it. Every key no write names stays as it is, and so do protostar's own capture hooks:
/// a <c>hooks/EVENT/MATCHER</c> write replaces only the other handlers of that event and matcher, and never puts one into a
/// group that holds a capture hook, since <c>install-hooks</c> replaces those groups whole.
/// </para>
/// <para>
/// MCP servers go through Claude Code's own <c>claude mcp</c>, never by editing <c>~/.claude.json</c>, which a running
/// Claude Code rewrites. <c>add-json</c> refuses a name that is taken, so a changed server is removed and added again, and
/// put back as it was if the add fails. The JSON goes on standard input, so no secret value is ever in the process list;
/// <see cref="Mcp.ClaudeCommand"/> runs <c>claude</c> without the variables that make it refuse standard input inside a
/// Claude Code session. Without a <c>claude</c> command nothing runs and the commands are handed back.
/// </para>
/// <para>
/// Marketplaces and plugins are reinstalled the same way, never copied: <c>claude plugin marketplace add SOURCE --scope user</c>,
/// then <c>claude plugin install NAME@MARKETPLACE --scope user</c>, which installs the version the marketplace offers now.
/// Without a <c>claude</c> command the commands are handed back.
/// </para>
/// <para>
/// A settings <c>env</c> value is written only by <c>configs secrets</c>, with the value typed on this machine, into the
/// <c>env</c> block of <c>settings.json</c> by the same read-change-write as every other key.
/// </para>
/// <para>
/// Files are written through a temporary file, only under the config folder and never into a part of it a snapshot never
/// takes, with the executable bit set as the entry says.
/// </para>
/// </remarks>
internal sealed partial class ClaudeCodeHarness
{
    private static readonly JsonSerializerOptions CompactJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <inheritdoc />
    public IReadOnlyList<ConfigurationWriteOutcome> WriteConfiguration(HarnessLocation location, IReadOnlyList<ConfigurationWrite> writes, Configurations.SecretMatcher? secrets = null)
    {
        var outcomes = new List<ConfigurationWriteOutcome>();
        outcomes.AddRange(WriteSettings(location, writes.Where(w => w.Kind is "setting" or "hook" or "env").ToList()));
        foreach (var write in writes.Where(w => w.Kind == "file"))
            outcomes.Add(WriteFile(location, write));
        foreach (var write in writes.Where(w => w.Kind == "mcp-server"))
            outcomes.Add(WriteMcpServer(location, write, secrets ?? Configurations.SecretMatcher.BuiltIn));
        outcomes.AddRange(WritePlugins(location, writes));
        return outcomes;
    }

    // Marketplaces first, then the plugins, each through `claude plugin`, at user scope. A plugin whose marketplace was in this
    // pull and could not be added is not tried: its install would only fail the same way.
    private IEnumerable<ConfigurationWriteOutcome> WritePlugins(HarnessLocation location, IReadOnlyList<ConfigurationWrite> writes)
    {
        var configDir = UserStatePath(location) == Path.Combine(_home, ".claude.json") ? null : location.ConfigDir;
        var claude = _claude.Find();
        var notAdded = new HashSet<string>(StringComparer.Ordinal);

        foreach (var write in writes.Where(w => w.Kind == Configurations.PluginEntries.MarketplaceKind && !w.Remove))
        {
            var name = write.Key["marketplace/".Length..];
            var (arguments, problem) = Configurations.PluginEntries.MarketplaceAdd(write.Value);
            var outcome = arguments is null
                ? new ConfigurationWriteOutcome(write.Key, false, [], problem)
                : Run(write.Key, arguments);
            if (!outcome.Done)
                notAdded.Add(name);
            yield return outcome;
        }

        foreach (var write in writes.Where(w => w.Kind == Configurations.PluginEntries.PluginKind && !w.Remove))
        {
            var arguments = Configurations.PluginEntries.PluginInstall(write.Key);
            if (claude is not null && Configurations.PluginEntries.MarketplaceOf(write.Key) is { } marketplace && notAdded.Contains(marketplace))
                yield return new ConfigurationWriteOutcome(write.Key, false, [Printed([.. arguments], configDir, null)], $"its marketplace, {marketplace}, was not added");
            else
                yield return Run(write.Key, arguments);
        }

        ConfigurationWriteOutcome Run(string key, IReadOnlyList<string> arguments)
        {
            var command = Printed([.. arguments], configDir, null);
            if (claude is null)
                return NoClaude(key, [command]);
            var (exit, said) = _claude.Run(claude, arguments, configDir);
            return exit == 0
                ? new ConfigurationWriteOutcome(key, true, [command], null)
                : new ConfigurationWriteOutcome(key, false, [command], said.Trim() is { Length: > 0 } text ? text : $"claude exited with {exit}.");
        }
    }

    private static IEnumerable<ConfigurationWriteOutcome> WriteSettings(HarnessLocation location, IReadOnlyList<ConfigurationWrite> writes)
    {
        if (writes.Count == 0)
            return [];

        JsonObject root;
        try
        {
            root = LoadSettings(location.SettingsPath);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return writes.Select(w => new ConfigurationWriteOutcome(w.Key, false, [], ex.Message)).ToList();
        }

        foreach (var write in writes)
        {
            if (write.Kind == "setting")
            {
                var name = write.Key["settings/".Length..];
                if (write.Remove)
                    root.Remove(name);
                else
                    root[name] = write.Value?.DeepClone();
            }
            else if (write.Kind == "env")
            {
                // Only configs secrets writes one, with the value typed on this machine; a pull never writes an env value.
                var name = write.Key["settings/env/".Length..];
                if (root["env"] is not JsonObject env)
                    root["env"] = env = new JsonObject();
                env[name] = write.Value?.DeepClone();
            }
            else
            {
                SetHook(root, write);
            }
        }

        try
        {
            Directory.CreateDirectory(location.ConfigDir);
            var temp = location.SettingsPath + ".protostar-tmp";
            File.WriteAllText(temp, root.ToJsonString(WriteOptions));
            FileRetry.Replace(temp, location.SettingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return writes.Select(w => new ConfigurationWriteOutcome(w.Key, false, [], $"Could not write {location.SettingsPath}: {ex.Message}")).ToList();
        }

        return writes.Select(w => new ConfigurationWriteOutcome(w.Key, true, [], null)).ToList();
    }

    // hooks/EVENT/MATCHER: the other handlers of that event and matcher are replaced by the entry's, in the first group of
    // that matcher with no capture hook in it, or in a new group at the end.
    private static void SetHook(JsonObject root, ConfigurationWrite write)
    {
        var rest = write.Key["hooks/".Length..];
        var slash = rest.IndexOf('/');
        var eventName = rest[..slash];
        var matcher = rest[(slash + 1)..];

        if (root["hooks"] is not JsonObject hooks)
        {
            if (write.Remove)
                return;
            root["hooks"] = hooks = new JsonObject();
        }

        if (hooks[eventName] is not JsonArray groups)
        {
            if (write.Remove)
                return;
            hooks[eventName] = groups = new JsonArray();
        }

        JsonObject? target = null;
        foreach (var group in groups.OfType<JsonObject>().ToList())
        {
            var groupMatcher = group["matcher"] is JsonValue m && m.TryGetValue<string>(out var text) ? text : "";
            if (groupMatcher != matcher || group["hooks"] is not JsonArray handlers)
                continue;

            var managed = handlers.OfType<JsonObject>().Where(IsManaged).Select(h => h.DeepClone()).ToArray();
            if (managed.Length > 0)
            {
                group["hooks"] = new JsonArray(managed);
                continue;
            }

            if (target is null && !write.Remove)
            {
                target = group;
                continue;
            }

            groups.Remove(group);
        }

        if (!write.Remove)
        {
            var handlersToWrite = write.Value is JsonArray array ? array.DeepClone().AsArray() : new JsonArray();
            if (target is null)
            {
                target = new JsonObject();
                if (matcher.Length > 0)
                    target["matcher"] = matcher;
                groups.Add(target);
            }

            target["hooks"] = handlersToWrite;
        }

        if (groups.Count == 0)
            hooks.Remove(eventName);
        if (hooks.Count == 0)
            root.Remove("hooks");
    }

    private static ConfigurationWriteOutcome WriteFile(HarnessLocation location, ConfigurationWrite write)
    {
        var relative = write.Key["file/".Length..];
        var root = Path.GetFullPath(location.ConfigDir);
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (relative.Split('/', '\\').Any(s => s is "" or "." or "..") || !path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || NeverTaken.Any(n => relative.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
            return new ConfigurationWriteOutcome(write.Key, false, [], $"{relative} is not a file a setup may write in {location.ConfigDir}.");

        try
        {
            if (write.Remove)
            {
                if (File.Exists(path))
                    FileRetry.Run(path, () => File.Delete(path));
                return new ConfigurationWriteOutcome(write.Key, true, [], null);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".protostar-tmp";
            File.WriteAllBytes(temp, write.Content ?? []);
            if (!OperatingSystem.IsWindows())
            {
                const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                var mode = File.GetUnixFileMode(temp);
                File.SetUnixFileMode(temp, write.Executable ? mode | execute : mode & ~execute);
            }

            FileRetry.Replace(temp, path);
            return new ConfigurationWriteOutcome(write.Key, true, [], null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ConfigurationWriteOutcome(write.Key, false, [], ex.Message);
        }
    }

    private ConfigurationWriteOutcome WriteMcpServer(HarnessLocation location, ConfigurationWrite write, Configurations.SecretMatcher secrets)
    {
        var name = write.Key.Split('/')[^1];
        var scope = write.Folder is null ? "user" : "local";
        var configDir = UserStatePath(location) == Path.Combine(_home, ".claude.json") ? null : location.ConfigDir;

        var remove = new[] { "mcp", "remove", "--scope", scope, name };
        string[] Add(string json) => ["mcp", "add-json", "--scope", scope, name, json];
        var removes = write.Previous is not null || write.Remove;

        // What a person runs by hand: the JSON as an argument, secret values as placeholders.
        var byHand = new List<string>();
        if (removes)
            byHand.Add(Printed(remove, configDir, write.Folder));
        if (!write.Remove)
            byHand.Add(Printed(Add((write.Shown ?? write.Value)?.ToJsonString(CompactJson) ?? "{}"), configDir, write.Folder));

        if (_claude.Find() is not { } claude)
            return NoClaude(write.Key, byHand);

        var ran = new List<string>();
        if (removes)
        {
            var (removed, said) = _claude.Run(claude, remove, configDir, write.Folder);
            if (removed != 0)
                return new ConfigurationWriteOutcome(write.Key, false, byHand[..1], Said(said, removed));
            ran.Add(byHand[0]);
            if (write.Remove)
                return new ConfigurationWriteOutcome(write.Key, true, ran, null);
        }

        var (added, output, how) = AddServer(write.Value!.AsObject());
        if (added == 0)
            return new ConfigurationWriteOutcome(write.Key, true, [.. ran, how], null);

        // The old definition is gone by now; put it back so a failed change leaves the server as it was.
        var restored = write.Previous is null || AddServer(write.Previous).ExitCode == 0;
        var problem = Said(output, added) + (restored ? "" : " It was removed and could not be put back.");
        return new ConfigurationWriteOutcome(write.Key, false, restored ? byHand.Skip(removes ? 1 : 0).ToList() : byHand, problem);

        // The JSON goes on standard input, so no secret value is ever in the process list. Only a server with no secret value
        // in it falls back to an argument, for a claude that will not read standard input.
        (int ExitCode, string Output, string Ran) AddServer(JsonObject server)
        {
            var json = server.ToJsonString(CompactJson);
            var (exit, said) = _claude.Run(claude, Add("-"), configDir, write.Folder, input: json);
            if (exit == 0 || HoldsSecret(server, secrets))
                return (exit, said, Printed(Add("-"), configDir, write.Folder) + "  (the JSON on standard input)");
            var (retried, again) = _claude.Run(claude, Add(json), configDir, write.Folder);
            return (retried, retried == 0 ? again : said, Printed(Add(json), configDir, write.Folder));
        }

        static string Said(string output, int exit) => output.Trim() is { Length: > 0 } text ? text : $"claude exited with {exit}.";
    }

    // Without a claude command, the servers, marketplaces and plugins wait for Claude Code to be installed: optional, not failed.
    private static ConfigurationWriteOutcome NoClaude(string key, IReadOnlyList<string> commands) =>
        new(key, false, commands, "no claude command was found") { Optional = true };

    /// <summary>Whether an MCP server's definition holds a secret value: any <c>env</c> or <c>headers</c> value, or a string the secret patterns match.</summary>
    /// <param name="server">The server's definition, with this machine's values in it.</param>
    /// <param name="secrets">
    /// The patterns a push to the registry the server came from holds values back with (protostar-cli#363), never fewer than the
    /// built-in ones; <see cref="Configurations.SecretMatcher.BuiltIn"/> when <c>null</c>.
    /// </param>
    internal static bool HoldsSecret(JsonObject server, Configurations.SecretMatcher? secrets = null) =>
        server["env"] is JsonObject { Count: > 0 } || server["headers"] is JsonObject { Count: > 0 }
        || (secrets ?? Configurations.SecretMatcher.BuiltIn).Find(server.ToJsonString(CompactJson)).Count > 0;

    // A command as the person would run it: in the checkout for a local-scope server, with the config folder when it moved.
    private static string Printed(string[] arguments, string? configDir, string? folder)
    {
        var line = configDir is null ? (FormattableString)$"claude {arguments}" : $"CLAUDE_CONFIG_DIR={configDir} claude {arguments}";
        var command = ShellWord.Line(line) ?? ShellWord.Words(line);
        return folder is null ? command : $"(in {folder}) {command}";
    }
}
