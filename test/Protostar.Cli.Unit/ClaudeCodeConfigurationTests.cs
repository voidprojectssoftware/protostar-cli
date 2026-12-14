using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Tests for Claude Code's <see cref="IConfigurationCapability"/> over fixture homes: what a snapshot takes from
/// <c>~/.claude</c> and <c>~/.claude.json</c>, what it leaves out, and that a Linux-shaped and a Windows-shaped home give the
/// same document apart from their real differences.
/// </summary>
public sealed class ClaudeCodeConfigurationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "protostar-configtest-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static ClaudeCodeHarness Harness(string home) =>
        new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand(), home);

    private static (HarnessConfiguration Read, ConfigurationDocument Document) Read(string home)
    {
        var harness = Harness(home);
        var location = new HarnessLocation(Path.Combine(home, ".claude"), Path.Combine(home, ".claude", "settings.json"), false);
        var read = harness.ReadConfiguration(location);
        return (read, ConfigurationDocument.Build("claude-code", read, OperatingSystem.IsWindows()));
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // A home shaped as Linux writes it (forward slashes, .sh hooks) or as Windows does (backslashes, .ps1 hooks run by
    // powershell). Everything else is the same, so the documents differ only where the machines really do.
    private string Home(string name, bool windows)
    {
        var home = Path.Combine(_root, name);
        var claude = Path.Combine(home, ".claude");
        string P(string relative) => windows ? (home + "/" + relative).Replace('/', '\\') : home + "/" + relative;
        var script = windows ? "format.ps1" : "format.sh";
        var run = windows ? $"powershell -File {P(".claude/hooks/" + script)}" : P(".claude/hooks/" + script);
        string J(string s) => s.Replace("\\", "\\\\");

        Write(Path.Combine(claude, "settings.json"), $$"""
            {
              "model": "opus",
              "env": { "GITHUB_TOKEN": "{{ConfigurationDocumentTests.GitHubToken}}", "EDITOR": "vim" },
              "permissions": { "allow": ["Read"], "deny": [] },
              "statusLine": { "type": "command", "command": "python3 {{J(P(".claude/statusline.py"))}}" },
              "hooks": {
                "PostToolUse": [
                  { "matcher": "Edit|Write", "hooks": [ { "type": "command", "command": "{{J(run)}}", "timeout": 30 } ] },
                  { "matcher": "Skill", "hooks": [ { "type": "command", "command": "\"/usr/local/bin/protostar\" capture --hook PostToolUse" } ] }
                ],
                "Stop": [
                  { "hooks": [ { "type": "command", "command": "\"/usr/local/bin/protostar\" capture --hook Stop" } ] },
                  { "hooks": [ { "type": "command", "command": "~/.claude/hooks/deploy.sh" } ] }
                ],
                "SessionStart": [ { "hooks": [ { "type": "command", "command": "/opt/tools/outside.sh" } ] } ]
              }
            }
            """);
        Write(Path.Combine(claude, "hooks", script), "prettier --write \"$1\"\n");
        Write(Path.Combine(claude, "hooks", "deploy.sh"), $"#!/bin/sh\nexport GH={ConfigurationDocumentTests.GitHubToken}\n");
        Write(Path.Combine(claude, "statusline.py"), "print('ok')\n");
        Write(Path.Combine(claude, "CLAUDE.md"), $"Notes live in {home}/notes.\n");
        Write(Path.Combine(claude, "keybindings.json"), "[]\n");
        Write(Path.Combine(claude, "commands", "review", "deep.md"), "Review deeply.\n");
        Write(Path.Combine(claude, "output-styles", "terse.md"), "Be terse.\n");
        Write(Path.Combine(claude, "commands", "notes.txt"), "not a command\n");
        Write(Path.Combine(claude, "settings.local.json"), """{ "model": "local-only" }""");
        Write(Path.Combine(claude, ".credentials.json"), """{ "token": "never" }""");
        Write(Path.Combine(claude, "skills", "x", "SKILL.md"), "---\nname: x\n---\n");
        Write(Path.Combine(home, ".claude.json"), $$"""
            {
              "numStartups": 3,
              "oauthAccount": { "emailAddress": "never@example.com" },
              "projects": {
                "/somewhere": { "allowedTools": [], "mcpServers": { "local": { "command": "never", "env": { "LOCAL_KEY": "never" } } } },
                "/elsewhere": { "lastCost": 1.5, "mcpServers": {} },
                "/third": { "mcpServers": { "mine": { "command": "protostar", "args": ["mcp"] } } }
              },
              "mcpServers": {
                "github": { "type": "stdio", "command": "npx", "args": ["-y", "@modelcontextprotocol/server-github"], "env": { "GITHUB_TOKEN": "plain-value" } },
                "api": { "type": "http", "url": "https://api.example/mcp", "headers": { "Authorization": "Basic abc123" } },
                "protostar": { "type": "stdio", "command": "{{J(windows ? @"C:\Tools\protostar.exe" : "/usr/local/bin/protostar")}}", "args": ["mcp"] }
              }
            }
            """);
        return home;
    }

    [Fact]
    public void A_snapshot_takes_settings_hooks_mcp_servers_and_the_files_it_should()
    {
        var (read, document) = Read(Home("linux", windows: false));

        Assert.Empty(read.Notes);
        Assert.Equal(
            [
                "file/CLAUDE.md", "file/commands/review/deep.md", "file/hooks/deploy.sh", "file/hooks/format.sh", "file/keybindings.json",
                "file/output-styles/terse.md", "file/statusline.py",
                "hooks/PostToolUse/Edit|Write", "hooks/SessionStart/", "hooks/Stop/",
                "mcp/api", "mcp/github",
                "settings/env/EDITOR", "settings/env/GITHUB_TOKEN", "settings/model", "settings/permissions", "settings/statusLine",
            ],
            Keys(document));
    }

    [Fact]
    public void No_env_or_header_value_and_no_token_leaves_the_machine()
    {
        var (_, document) = Read(Home("linux", windows: false));
        var sent = document.ToPush().ToJsonString();
        var bytes = string.Concat(document.ToPush()["entries"]!.AsArray().Select(e => e!["content"]?.GetValue<string>()).OfType<string>()
            .Select(c => Encoding.UTF8.GetString(Convert.FromBase64String(c))));

        foreach (var never in new[] { ConfigurationDocumentTests.GitHubToken, "vim", "plain-value", "abc123", "local-only", "never" })
        {
            Assert.DoesNotContain(never, sent);
            Assert.DoesNotContain(never, bytes);
        }

        Assert.Contains(new HeldBackValue("file/hooks/deploy.sh", "github-token"), document.HeldBack);
    }

    [Fact]
    public void Local_scope_mcp_servers_are_read_with_their_folder_and_are_not_entries_until_placed()
    {
        var (read, document) = Read(Home("linux", windows: false));

        var local = Assert.Single(read.LocalMcpServers);
        Assert.Equal(("/somewhere", "local"), (local.Folder, local.Name));
        Assert.Equal("never", local.Definition["command"]!.GetValue<string>());
        Assert.DoesNotContain("/somewhere", document.Json);
    }

    [Fact]
    public void Protostars_own_hooks_and_mcp_server_are_left_out()
    {
        var (_, document) = Read(Home("linux", windows: false));

        Assert.DoesNotContain("capture --hook", document.Json);
        Assert.DoesNotContain("mcp/protostar", document.Json);
        Assert.DoesNotContain("hooks/PostToolUse/Skill", document.Json);
    }

    [Fact]
    public void A_command_naming_a_file_outside_the_folder_keeps_the_command_only()
    {
        var (_, document) = Read(Home("linux", windows: false));

        Assert.Contains("/opt/tools/outside.sh", document.Json);
        Assert.DoesNotContain("file/opt", document.Json);
    }

    [Fact]
    public void The_home_folder_is_stored_as_tilde()
    {
        var home = Home("linux", windows: false);
        var (_, document) = Read(home);

        Assert.DoesNotContain(home, document.ToPush().ToJsonString());
        Assert.Contains("python3 ~/.claude/statusline.py", document.Json);
        Assert.Contains("\"command\":\"~/.claude/hooks/format.sh\"", document.Json);
    }

    [Fact]
    public void A_linux_shaped_and_a_windows_shaped_home_differ_only_where_the_machines_do()
    {
        var (_, linux) = Read(Home("linux", windows: false));
        var (_, windows) = Read(Home("windows", windows: true));

        var l = Entries(linux);
        var w = Entries(windows);
        // The hook script's name and how it runs, and the separators in commands, are real differences; nothing else is.
        Assert.Equal(["file/hooks/format.sh"], l.Keys.Except(w.Keys));
        Assert.Equal(["file/hooks/format.ps1"], w.Keys.Except(l.Keys));
        var differing = l.Keys.Intersect(w.Keys).Where(k => l[k] != w[k]).ToList();
        Assert.Equal(["hooks/PostToolUse/Edit|Write", "settings/statusLine"], differing);
        Assert.Contains(@"powershell -File ~\\.claude\\hooks\\format.ps1", w["hooks/PostToolUse/Edit|Write"]);
        Assert.Contains(@"python3 ~\\.claude\\statusline.py", w["settings/statusLine"]);
    }

    [Fact]
    public void An_unreadable_claude_json_gives_no_mcp_entries_and_a_note_and_is_not_written()
    {
        var home = Home("linux", windows: false);
        var state = Path.Combine(home, ".claude.json");
        File.WriteAllText(state, "{ \"mcpServers\": { \"half");
        var before = File.ReadAllBytes(state);

        var (read, document) = Read(home);

        Assert.DoesNotContain(Keys(document), k => k.StartsWith("mcp/", StringComparison.Ordinal));
        Assert.Contains(read.Notes, n => n.Contains(".claude.json", StringComparison.Ordinal));
        Assert.Equal(before, File.ReadAllBytes(state));
    }

    [Fact]
    public void A_file_over_one_mebibyte_is_left_out_with_a_note()
    {
        var home = Home("linux", windows: false);
        File.WriteAllText(Path.Combine(home, ".claude", "CLAUDE.md"), new string('a', (int)ClaudeCodeHarness.MaxConfigurationFileBytes + 1));

        var (read, document) = Read(home);

        Assert.DoesNotContain("file/CLAUDE.md", Keys(document));
        Assert.Contains(read.Notes, n => n.Contains("CLAUDE.md", StringComparison.Ordinal));
    }

    // The layout recorded from a real ~/.claude on 2026-12-13: names and value types only, every value made up here.
    // What it showed against ADR 0004's assumptions: hook groups without a matcher, hook entries with timeout and async,
    // a status line script in the folder, settings.local.json present, no top-level mcpServers in ~/.claude.json, and
    // installed_plugins.json holding an array of installs per plugin.
    [Fact]
    public void The_recorded_real_layout_reads_as_the_adr_expects()
    {
        var home = Path.Combine(_root, "recorded");
        var claude = Path.Combine(home, ".claude");
        Write(Path.Combine(claude, "settings.json"), """
            {
              "agentPushNotifEnabled": true,
              "attribution": { "commit": "c", "pr": "p" },
              "autoMode": { "allow": ["a", "b"], "environment": ["e"] },
              "cleanupPeriodDays": 30,
              "enabledPlugins": { "one@market": true, "two@market": false },
              "env": { "SOME_NAME": "some value" },
              "extraKnownMarketplaces": { "market": { "source": { "repo": "o/r", "source": "github" } } },
              "hooks": {
                "PreToolUse": [ { "matcher": "Bash", "hooks": [ { "type": "command", "command": "~/.claude/guard.py", "timeout": 5 } ] } ],
                "SessionEnd": [ { "hooks": [ { "type": "command", "command": "\"/x/protostar\" capture --hook SessionEnd", "timeout": 60 } ] } ],
                "UserPromptSubmit": [ { "hooks": [ { "type": "command", "command": "echo hi", "timeout": 5, "async": true } ] } ]
              },
              "model": "m",
              "modelSettings": { "some-model": { "effortLevel": "high" } },
              "permissions": { "allow": ["Read"] },
              "skipDangerousModePermissionPrompt": false,
              "statusLine": { "command": "python3 ~/.claude/statusline.py", "type": "command" },
              "theme": "dark",
              "voice": { "enabled": false, "mode": "m" },
              "voiceEnabled": false
            }
            """);
        Write(Path.Combine(claude, "statusline.py"), "print(1)\n");
        Write(Path.Combine(claude, "guard.py"), "pass\n");
        Write(Path.Combine(claude, "CLAUDE.md"), "x\n");
        Write(Path.Combine(claude, "keybindings.json"), "[]\n");
        Write(Path.Combine(claude, "mcp.json"), "{}\n");
        Write(Path.Combine(claude, "settings.local.json"), "{}\n");
        Write(Path.Combine(claude, "plugins", "installed_plugins.json"), """{ "version": 2, "plugins": { "one@market": [ { "scope": "user", "installPath": "p", "version": "1" } ] } }""");
        Write(Path.Combine(home, ".claude.json"), """{ "numStartups": 1, "projects": {}, "mcpServers": null }""");

        var (read, document) = Read(home);

        Assert.Empty(read.Notes);
        var keys = Keys(document);
        Assert.Contains("hooks/PreToolUse/Bash", keys);
        Assert.Contains("hooks/UserPromptSubmit/", keys);
        Assert.DoesNotContain("hooks/SessionEnd/", keys);
        Assert.Contains("file/statusline.py", keys);
        Assert.Contains("file/guard.py", keys);
        Assert.DoesNotContain("file/mcp.json", keys);
        Assert.DoesNotContain(keys, k => k.StartsWith("mcp/", StringComparison.Ordinal));
        Assert.Equal("""{"version":"1"}""", JsonNode.Parse(Entries(document)["plugin/one@market"])!["value"]!.ToJsonString());
        Assert.Equal(
            ["agentPushNotifEnabled", "attribution", "autoMode", "cleanupPeriodDays", "enabledPlugins", "extraKnownMarketplaces", "model", "modelSettings",
             "permissions", "skipDangerousModePermissionPrompt", "statusLine", "theme", "voice", "voiceEnabled"],
            keys.Where(k => k.StartsWith("settings/", StringComparison.Ordinal) && !k.StartsWith("settings/env/", StringComparison.Ordinal)).Select(k => k["settings/".Length..]));
        Assert.Contains("\"async\":true", Entries(document)["hooks/UserPromptSubmit/"]);
    }

    private static List<string> Keys(ConfigurationDocument document) =>
        JsonNode.Parse(document.Json)!["entries"]!.AsArray().Select(e => e!["key"]!.GetValue<string>()).ToList();

    private static Dictionary<string, string> Entries(ConfigurationDocument document) =>
        JsonNode.Parse(document.Json)!["entries"]!.AsArray().ToDictionary(e => e!["key"]!.GetValue<string>(), e => e!.ToJsonString());
}
