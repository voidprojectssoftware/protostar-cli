using System;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Protostar.Cli.Commands;
using Protostar.Cli.Configurations;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="ConfigurationDocument.FromSent"/>: a document a person or an agent wrote is sent only as a push would send it (registry ADR 0004).</summary>
public sealed class WrittenConfigurationDocumentTests
{
    private static (ConfigurationDocument? Document, string? Problem) Read(string json) =>
        ConfigurationDocument.FromSent(JsonNode.Parse(json), "/home/me", ignoreCase: false);

    private static JsonObject Entry(ConfigurationDocument document, string key) =>
        document.ToPush()["entries"]!.AsArray().OfType<JsonObject>().Single(e => e["key"]!.GetValue<string>() == key);

    [Fact]
    public void A_document_as_config_show_prints_it_is_sent_with_its_files_bytes()
    {
        var script = Convert.ToBase64String(Encoding.UTF8.GetBytes("#!/bin/sh\necho hi\n"));
        var (document, problem) = Read($$"""
            {"format": 1, "harness": "claude-code", "entries": [
              {"key": "settings/model", "kind": "setting", "value": "opus"},
              {"key": "settings/env/API_KEY", "kind": "env", "heldBack": true},
              {"key": "mcp/github", "kind": "mcp-server", "value": {"command": "gh-mcp", "env": {"GITHUB_TOKEN": {"heldBack": true} } } },
              {"key": "file/hooks/hi.sh", "kind": "file", "content": "{{script}}", "executable": true}
            ]}
            """);

        Assert.Null(problem);
        Assert.Equal("opus", Entry(document!, "settings/model")["value"]!.GetValue<string>());
        Assert.True(Entry(document!, "settings/env/API_KEY")["heldBack"]!.GetValue<bool>());
        Assert.True(Entry(document!, "mcp/github")["value"]!["env"]!["GITHUB_TOKEN"]!["heldBack"]!.GetValue<bool>());
        Assert.Equal(script, Entry(document!, "file/hooks/hi.sh")["content"]!.GetValue<string>());
        Assert.Equal(2, document!.HeldBack.Count);
    }

    [Fact]
    public void An_env_value_is_refused_without_repeating_it()
    {
        var (document, problem) = Read("""{"format": 1, "harness": "claude-code", "entries": [{"key": "settings/env/API_KEY", "kind": "env", "value": "planted"}]}""");

        Assert.Null(document);
        Assert.Contains("settings/env/API_KEY", problem);
        Assert.Contains("never sent", problem);
        Assert.DoesNotContain("planted", problem);
    }

    [Theory]
    [InlineData("env", "GITHUB_TOKEN")]
    [InlineData("headers", "Authorization")]
    public void An_mcp_servers_env_or_header_value_is_refused_by_name(string place, string name)
    {
        var (document, problem) = Read($$"""
            {"format": 1, "harness": "claude-code", "entries": [
              {"key": "mcp/api", "kind": "mcp-server", "value": {"url": "https://api.example", "{{place}}": {"{{name}}": "planted"} } }
            ]}
            """);

        Assert.Null(document);
        Assert.Contains($"{place}/{name}", problem);
        Assert.DoesNotContain("planted", problem);
    }

    [Fact]
    public void A_token_in_a_setting_is_held_back_in_place_as_a_push_would()
    {
        var (document, _) = Read($$"""
            {"format": 1, "harness": "claude-code", "entries": [
              {"key": "settings/apiKeyHelper", "kind": "setting", "value": "echo {{ConfigurationDocumentTests.GitHubToken}}"}
            ]}
            """);

        Assert.DoesNotContain(ConfigurationDocumentTests.GitHubToken, document!.ToPush().ToJsonString());
        Assert.Equal("github-token", Entry(document, "settings/apiKeyHelper")["value"]!["secretType"]!.GetValue<string>());
    }

    [Fact]
    public void This_machines_home_folder_is_written_as_tilde()
    {
        var (document, _) = Read("""{"format": 1, "harness": "claude-code", "entries": [{"key": "settings/statusLine", "kind": "setting", "value": "/home/me/bin/status"}]}""");

        Assert.Equal("~/bin/status", Entry(document!, "settings/statusLine")["value"]!.GetValue<string>());
    }

    [Fact]
    public void A_held_back_file_stays_held_back_and_carries_no_bytes()
    {
        var (document, _) = Read("""{"format": 1, "harness": "claude-code", "entries": [{"key": "file/hooks/deploy.sh", "kind": "file", "heldBack": true, "secretType": "github-token"}]}""");

        var entry = Entry(document!, "file/hooks/deploy.sh");
        Assert.True(entry["heldBack"]!.GetValue<bool>());
        Assert.Equal("github-token", entry["secretType"]!.GetValue<string>());
        Assert.Null(entry["content"]);
    }

    [Theory]
    [InlineData("""[]""", "not a JSON object")]
    [InlineData("""{"format": 2, "harness": "claude-code", "entries": []}""", "format must be 1")]
    [InlineData("""{"format": 1, "entries": []}""", "names no harness")]
    [InlineData("""{"format": 1, "harness": "claude-code"}""", "no entries list")]
    [InlineData("""{"format": 1, "harness": "claude-code", "entries": [{"key": "file/a", "kind": "file"}]}""", "has no content")]
    [InlineData("""{"format": 1, "harness": "claude-code", "entries": [{"key": "file/a", "kind": "file", "content": "@@"}]}""", "not base64")]
    [InlineData("""{"format": 1, "harness": "claude-code", "entries": [{"key": "a", "kind": "setting", "value": 1}, {"key": "a", "kind": "setting", "value": 2}]}""", "same key")]
    public void A_malformed_document_is_refused_with_why(string json, string why) =>
        Assert.Contains(why, Read(json).Problem);

    [Theory]
    [InlineData(new[] { "config", "diff", "--machine", "desktop", "global" }, "machine:desktop", "name:global")]
    [InlineData(new[] { "config", "diff", "global", "--machine", "desktop" }, "name:global", "machine:desktop")]
    [InlineData(new[] { "config", "diff", "--registry", "global", "--machine=desktop", "base" }, "machine:desktop", "name:base")]
    public void Diff_sides_keep_the_order_they_were_typed(string[] args, string first, string second)
    {
        var settings = new ConfigDiffCommand.Settings
        {
            Names = args.Contains("base") ? ["base"] : ["global"],
            Machines = ["desktop"],
        };

        var sides = settings.Sides(args).Select(s => s.Machine is { } m ? $"machine:{m}" : $"name:{s.Name}").ToArray();

        Assert.Equal([first, second], sides);
    }
}
