using System;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="ConfigurationDocument"/>: what may leave the machine, in the registry's canonical form (registry ADR 0004).</summary>
public sealed class ConfigurationDocumentTests
{
    // Split so the source holds no token-shaped literal for secret scanners to stop a push over.
    internal static readonly string GitHubToken = "gh" + "p_" + "abcdefghijklmnopqrstuvwxyz0123456789";

    private static ConfigurationDocument Build(string home, bool ignoreCase, params HarnessConfigurationEntry[] entries) =>
        ConfigurationDocument.Build("claude-code", new HarnessConfiguration(home, entries, []), ignoreCase);

    private static JsonObject Entry(ConfigurationDocument document, string key) =>
        JsonNode.Parse(document.Json)!["entries"]!.AsArray().OfType<JsonObject>().Single(e => e["key"]!.GetValue<string>() == key);

    private static HarnessConfigurationEntry File(string key, string text, bool executable = false) =>
        new(key, "file", null, Encoding.UTF8.GetBytes(text), executable);

    /// <summary>The document both repos pin the hash of, so the CLI and the registry are shown to write the same canonical form.</summary>
    internal static HarnessConfigurationEntry[] Shared() =>
    [
        new("settings/model", "setting", JsonValue.Create("opus")),
        new("settings/permissions", "setting", JsonNode.Parse("""{"deny": [], "allow": ["Bash(git status:*)"]}""")),
        new("settings/env/EDITOR", "env", null),
        new("hooks/PostToolUse/Edit|Write", "hook", JsonNode.Parse("""[{"type": "command", "timeout": 30, "command": "/home/me/.claude/hooks/format.sh"}]""")),
        new("mcp/github", "mcp-server", JsonNode.Parse("""{"command": "npx", "args": ["-y", "pkg"], "env": {"GITHUB_TOKEN": "plain"}}""")),
        File("file/hooks/format.sh", "#!/bin/sh\necho ü\n", executable: true),
        File("file/hooks/deploy.sh", $"#!/bin/sh\nexport GH={GitHubToken}\n", executable: true),
    ];

    [Fact]
    public void The_shared_document_hashes_as_the_registry_hashes_it()
    {
        var document = Build("/home/me", false, Shared());

        // The registry's ConfigurationDocumentTests pins the same hash for the same document as it arrives there.
        Assert.Equal(SharedHash, document.Hash);
    }

    internal const string SharedHash = "BFEED4E8D8743759B830D70293845DA4D6041DC70930B7912A8E86CFA262ED94";

    [Fact]
    public void An_env_value_is_never_in_the_document_only_its_name()
    {
        var document = Build("/home/me", false, new HarnessConfigurationEntry("settings/env/GITHUB_TOKEN", "env", null));

        Assert.Equal("""{"heldBack":true,"key":"settings/env/GITHUB_TOKEN","kind":"env"}""", Entry(document, "settings/env/GITHUB_TOKEN").ToJsonString());
        Assert.Contains(new HeldBackValue("settings/env/GITHUB_TOKEN", "env"), document.HeldBack);
    }

    [Fact]
    public void An_mcp_servers_env_and_header_values_are_held_back_by_name()
    {
        var document = Build("/home/me", false, new HarnessConfigurationEntry("mcp/api", "mcp-server", JsonNode.Parse(
            """{"type": "http", "url": "https://api.example/mcp", "env": {"MODE": "fast"}, "headers": {"Authorization": "Basic abc123", "X-Team": "core"}}""")));

        var json = document.ToPush().ToJsonString();
        Assert.DoesNotContain("fast", json);
        Assert.DoesNotContain("abc123", json);
        Assert.DoesNotContain("core", json);
        var value = Entry(document, "mcp/api")["value"]!;
        Assert.True(value["env"]!["MODE"]!["heldBack"]!.GetValue<bool>());
        Assert.True(value["headers"]!["X-Team"]!["heldBack"]!.GetValue<bool>());
        Assert.Equal("https://api.example/mcp", value["url"]!.GetValue<string>());
    }

    [Fact]
    public void A_flagged_string_in_a_setting_or_an_mcp_arg_is_held_back_in_place_with_its_type()
    {
        var document = Build("/home/me", false,
            new HarnessConfigurationEntry("mcp/github", "mcp-server", JsonNode.Parse($$"""{"command": "gh-mcp", "args": ["--token", "{{GitHubToken}}"]}""")),
            new HarnessConfigurationEntry("settings/apiKeyHelper", "setting", JsonValue.Create("echo sk-ant-api03-abcdefghijklmnopqrstuvwxyz")));

        Assert.DoesNotContain(GitHubToken, document.ToPush().ToJsonString());
        Assert.Equal("--token", Entry(document, "mcp/github")["value"]!["args"]![0]!.GetValue<string>());
        Assert.Equal("github-token", Entry(document, "mcp/github")["value"]!["args"]![1]!["secretType"]!.GetValue<string>());
        Assert.Equal("anthropic-key", Entry(document, "settings/apiKeyHelper")["value"]!["secretType"]!.GetValue<string>());
    }

    [Fact]
    public void A_script_holding_a_token_is_held_back_whole_and_sent_by_name()
    {
        var document = Build("/home/me", false, File("file/hooks/deploy.sh", $"#!/bin/sh\ncurl -H 'x' -d token={GitHubToken}\n", executable: true));

        var entry = Entry(document, "file/hooks/deploy.sh");
        Assert.True(entry["heldBack"]!.GetValue<bool>());
        Assert.Equal("github-token", entry["secretType"]!.GetValue<string>());
        Assert.Null(entry["sha256"]);
        Assert.Null(document.ToPush()["entries"]![0]!["content"]);
        Assert.DoesNotContain("curl", document.ToPush().ToJsonString());
    }

    [Fact]
    public void The_home_folder_becomes_tilde_in_strings_and_text_files_with_either_separator()
    {
        var document = Build("/home/me", false,
            new HarnessConfigurationEntry("settings/statusLine", "setting", JsonNode.Parse("""{"type": "command", "command": "python3 /home/me/.claude/statusline.py"}""")),
            new HarnessConfigurationEntry("settings/other", "setting", JsonNode.Parse("""["\\home\\me\\x", "/home/meg/x", "/srv/home/me/x"]""")),
            File("file/CLAUDE.md", "See /home/me/notes and /home/me.\n"));

        Assert.Equal("python3 ~/.claude/statusline.py", Entry(document, "settings/statusLine")["value"]!["command"]!.GetValue<string>());
        Assert.Equal("""["~\\x","/home/meg/x","/srv/home/me/x"]""", Entry(document, "settings/other")["value"]!.ToJsonString());
        var claudeMd = document.ToPush()["entries"]!.AsArray().Single(e => e!["key"]!.GetValue<string>() == "file/CLAUDE.md")!;
        Assert.Equal("See ~/notes and ~.\n", Encoding.UTF8.GetString(Convert.FromBase64String(claudeMd["content"]!.GetValue<string>())));
    }

    [Fact]
    public void A_windows_home_is_matched_ignoring_case_and_keeps_its_separators()
    {
        var document = Build(@"C:\Users\Me", true,
            new HarnessConfigurationEntry("hooks/Stop/", "hook", JsonNode.Parse("""[{"type": "command", "command": "powershell -File c:\\users\\me\\.claude\\hooks\\stop.ps1"}]""")));

        Assert.Equal(@"powershell -File ~\.claude\hooks\stop.ps1", Entry(document, "hooks/Stop/")["value"]![0]!["command"]!.GetValue<string>());
    }

    [Fact]
    public void The_same_entries_in_any_order_hash_the_same_and_a_change_does_not()
    {
        var a = Build("/home/me", false, Shared());
        var b = Build("/home/me", false, [.. Shared().Reverse()]);
        var c = Build("/home/me", false, [.. Shared().Skip(1), new("settings/model", "setting", JsonValue.Create("sonnet"))]);

        Assert.Equal(a.Hash, b.Hash);
        Assert.NotEqual(a.Hash, c.Hash);
    }

    [Fact]
    public void The_cli_copies_exactly_the_registrys_secret_pattern_types() =>
        // The registry's SecretPatternTypesTests pins the same list. A pattern added on one side fails a build until both change.
        Assert.Equal(
            [
                "private-key", "jwt", "bearer-token", "url-password", "connection-string-password", "azure-storage-key", "azure-sas-signature",
                "azure-client-secret", "aws-access-key", "aws-secret-key", "protostar-token", "github-token", "anthropic-key", "openai-key",
                "google-api-key", "slack-token", "stripe-key", "secret",
            ],
            SecretPatterns.Types);
}
