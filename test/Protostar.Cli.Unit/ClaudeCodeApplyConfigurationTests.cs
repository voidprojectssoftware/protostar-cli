using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Mcp;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Tests for Claude Code's half of <c>configs pull</c>: <c>settings.json</c> changed key by key with protostar's hooks kept,
/// files written only under the config folder with their executable bit, and MCP servers through <c>claude mcp</c>.
/// </summary>
public sealed class ClaudeCodeApplyConfigurationTests : IDisposable
{
    private const string CaptureHook = "\"/opt/protostar/protostar\" capture --hook Stop";

    private readonly string _home = Path.Combine(Path.GetTempPath(), "protostar-applytest-" + Guid.NewGuid().ToString("N"));
    private readonly RecordingClaude _claude = new();

    public ClaudeCodeApplyConfigurationTests() => Directory.CreateDirectory(Path.Combine(_home, ".claude"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_home, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private HarnessLocation Location => new(Path.Combine(_home, ".claude"), Path.Combine(_home, ".claude", "settings.json"));

    private IReadOnlyList<ConfigurationWriteOutcome> Write(params ConfigurationWrite[] writes) =>
        new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), _claude, _home).WriteConfiguration(Location, writes);

    private void Settings(string json) => File.WriteAllText(Location.SettingsPath, json);

    private JsonObject ReadSettings() => JsonNode.Parse(File.ReadAllText(Location.SettingsPath))!.AsObject();

    [Fact]
    public void Settings_change_key_by_key_and_keep_every_other_key_and_protostars_hooks()
    {
        Settings($$$"""
            {"model":"haiku","theme":"dark","permissions":{"allow":["Bash"]},
             "hooks":{"Stop":[{"hooks":[{"type":"command","command":{{{System.Text.Json.JsonSerializer.Serialize(CaptureHook)}}}}]},{"hooks":[{"type":"command","command":"old.sh"}]}]}}
            """);

        var outcomes = Write(
            new ConfigurationWrite("settings/model", "setting", JsonValue.Create("opus")),
            new ConfigurationWrite("settings/theme", "setting", null, Remove: true),
            new ConfigurationWrite("hooks/Stop/", "hook", new JsonArray(new JsonObject { ["type"] = "command", ["command"] = "/home/bob/notify.sh" })),
            new ConfigurationWrite("hooks/PostToolUse/Edit", "hook", new JsonArray(new JsonObject { ["type"] = "command", ["command"] = "fmt.sh" })));

        Assert.All(outcomes, o => Assert.True(o.Done));
        var settings = ReadSettings();
        Assert.Equal("opus", settings["model"]!.GetValue<string>());
        Assert.False(settings.ContainsKey("theme"));
        Assert.Equal("Bash", settings["permissions"]!["allow"]![0]!.GetValue<string>());

        var stop = settings["hooks"]!["Stop"]!.AsArray();
        Assert.Equal(2, stop.Count);
        Assert.Equal(CaptureHook, Assert.Single(stop[0]!["hooks"]!.AsArray())!["command"]!.GetValue<string>());
        Assert.Equal("/home/bob/notify.sh", Assert.Single(stop[1]!["hooks"]!.AsArray())!["command"]!.GetValue<string>());
        Assert.Equal("Edit", settings["hooks"]!["PostToolUse"]![0]!["matcher"]!.GetValue<string>());
        Assert.False(File.Exists(Location.SettingsPath + ".protostar-tmp"));
    }

    [Fact]
    public void A_new_hook_never_joins_a_group_that_holds_a_capture_hook_and_removing_one_leaves_the_capture_hook()
    {
        Settings($$$"""{"hooks":{"Stop":[{"hooks":[{"type":"command","command":{{{System.Text.Json.JsonSerializer.Serialize(CaptureHook)}}}},{"type":"command","command":"mine.sh"}]}]}}""");

        Write(new ConfigurationWrite("hooks/Stop/", "hook", null, Remove: true));

        var group = Assert.Single(ReadSettings()["hooks"]!["Stop"]!.AsArray());
        Assert.Equal(CaptureHook, Assert.Single(group!["hooks"]!.AsArray())!["command"]!.GetValue<string>());

        Write(new ConfigurationWrite("hooks/Stop/", "hook", new JsonArray(new JsonObject { ["type"] = "command", ["command"] = "new.sh" })));

        var groups = ReadSettings()["hooks"]!["Stop"]!.AsArray();
        Assert.Equal(2, groups.Count);
        Assert.Equal(CaptureHook, Assert.Single(groups[0]!["hooks"]!.AsArray())!["command"]!.GetValue<string>());
        Assert.Equal("new.sh", Assert.Single(groups[1]!["hooks"]!.AsArray())!["command"]!.GetValue<string>());
    }

    [Fact]
    public void An_unreadable_settings_file_is_left_untouched_and_said()
    {
        Settings("{ not json");

        var outcome = Assert.Single(Write(new ConfigurationWrite("settings/model", "setting", JsonValue.Create("opus"))));

        Assert.False(outcome.Done);
        Assert.Equal("{ not json", File.ReadAllText(Location.SettingsPath));
    }

    [Fact]
    public void Files_are_written_under_the_config_folder_only_with_their_executable_bit()
    {
        var outcomes = Write(
            new ConfigurationWrite("file/hooks/format.sh", "file", null, Encoding.UTF8.GetBytes("#!/bin/sh\n"), Executable: true),
            new ConfigurationWrite("file/../outside.sh", "file", null, [1]),
            new ConfigurationWrite("file/.credentials.json", "file", null, [1]));

        Assert.True(outcomes[0].Done);
        Assert.False(outcomes[1].Done);
        Assert.False(outcomes[2].Done);
        var script = Path.Combine(_home, ".claude", "hooks", "format.sh");
        Assert.Equal("#!/bin/sh\n", File.ReadAllText(script));
        Assert.False(File.Exists(Path.Combine(_home, "outside.sh")));
        if (!OperatingSystem.IsWindows())
            Assert.True((File.GetUnixFileMode(script) & UnixFileMode.UserExecute) != 0);

        Assert.True(Assert.Single(Write(new ConfigurationWrite("file/hooks/format.sh", "file", null, Remove: true))).Done);
        Assert.False(File.Exists(script));
    }

    [Fact]
    public void A_changed_mcp_server_is_removed_and_added_with_its_json_on_standard_input()
    {
        var value = new JsonObject { ["command"] = "npx", ["env"] = new JsonObject { ["TOKEN"] = "real-value" } };
        var shown = new JsonObject { ["command"] = "npx", ["env"] = new JsonObject { ["TOKEN"] = "<value on this machine>" } };

        var outcome = Assert.Single(Write(new ConfigurationWrite("mcp/github", "mcp-server", value, Shown: shown, Previous: new JsonObject { ["command"] = "old" })));

        Assert.True(outcome.Done);
        Assert.Equal(["mcp remove --scope user github", "mcp add-json --scope user github -"], _claude.Calls.Select(c => c.Arguments));
        Assert.Equal("{\"command\":\"npx\",\"env\":{\"TOKEN\":\"real-value\"}}", _claude.Calls[1].Input);
        Assert.All(_claude.Calls, c => Assert.Null(c.ConfigDir));
        Assert.DoesNotContain(outcome.Commands, c => c.Contains("real-value", StringComparison.Ordinal));
    }

    [Fact]
    public void No_secret_value_is_ever_an_argument_even_when_claude_will_not_read_standard_input()
    {
        _claude.RefuseStdin = true;
        var secret = new JsonObject { ["command"] = "npx", ["env"] = new JsonObject { ["TOKEN"] = "real-value" } };
        var header = new JsonObject { ["type"] = "http", ["url"] = "https://x.invalid", ["headers"] = new JsonObject { ["Authorization"] = "Bearer real-header" } };
        var previous = new JsonObject { ["command"] = "old", ["env"] = new JsonObject { ["TOKEN"] = "old-value" } };

        var outcomes = Write(
            new ConfigurationWrite("mcp/github", "mcp-server", secret, Shown: new JsonObject { ["command"] = "npx", ["env"] = new JsonObject { ["TOKEN"] = "<value on this machine>" } }, Previous: previous),
            new ConfigurationWrite("mcp/search", "mcp-server", header, Shown: new JsonObject { ["type"] = "http", ["url"] = "https://x.invalid", ["headers"] = new JsonObject { ["Authorization"] = "<value on this machine>" } }));

        Assert.All(outcomes, o => Assert.False(o.Done));
        foreach (var argument in _claude.Calls.SelectMany(c => c.Arguments.Split(' ')))
        {
            Assert.DoesNotContain("real-value", argument, StringComparison.Ordinal);
            Assert.DoesNotContain("real-header", argument, StringComparison.Ordinal);
            Assert.DoesNotContain("old-value", argument, StringComparison.Ordinal);
        }

        Assert.Contains("could not be put back", outcomes[0].Problem, StringComparison.Ordinal);
        Assert.DoesNotContain(outcomes.SelectMany(o => o.Commands), c => c.Contains("real-", StringComparison.Ordinal));
    }

    [Fact]
    public void A_server_with_no_secret_falls_back_to_an_argument_when_claude_will_not_read_standard_input()
    {
        _claude.RefuseStdin = true;

        var outcome = Assert.Single(Write(new ConfigurationWrite("mcp/db", "mcp-server", new JsonObject { ["command"] = "db" })));

        Assert.True(outcome.Done);
        Assert.Equal(["mcp add-json --scope user db -", "mcp add-json --scope user db {\"command\":\"db\"}"], _claude.Calls.Select(c => c.Arguments));
    }

    [Fact]
    public void A_value_only_the_registrys_patterns_flag_is_never_an_argument_when_the_pull_came_from_a_registry_that_serves_them()
    {
        // protostar-cli#363: the registry lists secret-patterns and serves one the built-in set lacks.
        var served = Protostar.Cli.Configurations.SecretMatcher.FromServed(new Protostar.Cli.Registry.ServedSecretPatterns
        {
            Version = "v1",
            Patterns = [new Protostar.Cli.Registry.ServedSecretPattern { Type = "acme-key", Regex = "acme_[0-9]{6,}", Options = ["CultureInvariant"] }],
        });
        var server = new JsonObject { ["command"] = "db", ["args"] = new JsonArray("--key", "acme_1234567") };
        _claude.RefuseStdin = true;

        var outcome = Assert.Single(new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), _claude, _home)
            .WriteConfiguration(Location, [new ConfigurationWrite("mcp/db", "mcp-server", server)], served));

        Assert.True(ClaudeCodeHarness.HoldsSecret(server, served));
        Assert.False(outcome.Done);
        Assert.Equal(["mcp add-json --scope user db -"], _claude.Calls.Select(c => c.Arguments));
    }

    [Fact]
    public void Without_the_registrys_patterns_a_value_only_they_flag_is_no_secret_as_before()
    {
        // A registry without secret-patterns, or configs secrets, which asks none: the built-in set alone, as before cli#363.
        var server = new JsonObject { ["command"] = "db", ["args"] = new JsonArray("--key", "acme_1234567") };
        _claude.RefuseStdin = true;

        var outcome = Assert.Single(Write(new ConfigurationWrite("mcp/db", "mcp-server", server)));

        Assert.False(ClaudeCodeHarness.HoldsSecret(server));
        Assert.False(ClaudeCodeHarness.HoldsSecret(server, Protostar.Cli.Configurations.SecretMatcher.BuiltIn));
        Assert.True(outcome.Done);
        Assert.Equal(2, _claude.Calls.Count);
    }

    [Fact]
    public void A_local_scope_server_runs_claude_in_the_projects_checkout()
    {
        Write(new ConfigurationWrite("mcp/0b6f0c54-6a59-4c3e-9b0e-4c43cb6b9a43/db", "mcp-server", new JsonObject { ["command"] = "db" }, Folder: "/src/app"));

        var call = Assert.Single(_claude.Calls);
        Assert.Equal("mcp add-json --scope local db -", call.Arguments);
        Assert.Equal("{\"command\":\"db\"}", call.Input);
        Assert.Equal("/src/app", call.WorkingDirectory);
    }

    [Fact]
    public void A_failed_add_puts_the_old_server_back()
    {
        _claude.FailAddOf = "\"new\"";

        var outcome = Assert.Single(Write(new ConfigurationWrite("mcp/x", "mcp-server", new JsonObject { ["command"] = "new" }, Previous: new JsonObject { ["command"] = "old" })));

        Assert.False(outcome.Done);
        Assert.Equal("{\"command\":\"old\"}", _claude.Calls.Last(c => c.Input is not null).Input);
        Assert.DoesNotContain("could not be put back", outcome.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_claude_nothing_runs_and_the_commands_are_handed_back()
    {
        _claude.Path = null;

        var outcome = Assert.Single(Write(new ConfigurationWrite("mcp/x", "mcp-server", new JsonObject { ["command"] = "x" })));

        Assert.False(outcome.Done);
        Assert.Empty(_claude.Calls);
        Assert.Equal(["claude mcp add-json --scope user x '{\"command\":\"x\"}'"], outcome.Commands);
    }

    private sealed class RecordingClaude : IClaudeCommand
    {
        public string? Path { get; set; } = "/usr/bin/claude";

        public string? FailAddOf { get; set; }

        public bool RefuseStdin { get; set; }

        public List<(string Arguments, string? ConfigDir, string? WorkingDirectory, string? Input)> Calls { get; } = [];

        public string? Find() => Path;

        public (int ExitCode, string Output) Run(string executable, IReadOnlyList<string> arguments, string? configDir, string? workingDirectory = null, string? input = null)
        {
            Calls.Add((string.Join(' ', arguments), configDir, workingDirectory, input));
            if (arguments[1] != "add-json")
                return (0, "ok");
            if (RefuseStdin && arguments[^1] == "-")
                return (1, "Reading the JSON from stdin is refused inside a Claude Code session");
            return FailAddOf is { } bad && (input ?? arguments[^1]).Contains(bad, StringComparison.Ordinal) ? (1, "boom") : (0, "ok");
        }
    }
}
