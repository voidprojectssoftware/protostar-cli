using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="LocalMcpServers"/>: local-scope MCP servers keyed by registry project, never by folder.</summary>
public sealed class LocalMcpServersTests
{
    private static readonly Guid Site = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Tools = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    private static HarnessLocalMcpServer Server(string folder, string name, string json) => new(folder, name, JsonNode.Parse(json)!.AsObject());

    private static FolderPlace In(string folder, Guid project, bool main = true) => new(folder, project, project == Site ? "github.com/me/site" : "tools", main, null);

    private static Dictionary<string, FolderPlace> Places(params FolderPlace[] places) => places.ToDictionary(p => p.Folder, StringComparer.Ordinal);

    [Fact]
    public void A_server_in_a_registry_project_is_keyed_by_the_project_id_and_its_name()
    {
        var (entries, skipped, notes) = LocalMcpServers.Place(
            [Server("/home/me/src/site", "db", """{"command": "db-mcp"}"""), Server("/home/me/src/tools", "db", """{"command": "db-mcp"}""")],
            Places(In("/home/me/src/site", Site), In("/home/me/src/tools", Tools)));

        Assert.Equal(["mcp/11111111-2222-3333-4444-555555555555/db", "mcp/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee/db"], entries.Select(e => e.Key));
        Assert.All(entries, e => Assert.Equal("mcp-server", e.Kind));
        Assert.Empty(skipped);
        Assert.Empty(notes);
    }

    [Fact]
    public void A_folder_with_no_project_is_skipped_and_listed_with_its_servers_and_reason()
    {
        var (entries, skipped, _) = LocalMcpServers.Place(
            [Server("/tmp/scratch", "zeta", "{}"), Server("/tmp/scratch", "alpha", "{}")],
            Places(new FolderPlace("/tmp/scratch", null, null, false, "the registry has no project for it yet")));

        Assert.Empty(entries);
        var folder = Assert.Single(skipped);
        Assert.Equal("/tmp/scratch", folder.Folder);
        Assert.Equal(["alpha", "zeta"], folder.Servers);
        Assert.Equal("the registry has no project for it yet", folder.Reason);
    }

    [Fact]
    public void Two_folders_of_one_project_with_the_same_server_give_one_entry()
    {
        var (entries, _, notes) = LocalMcpServers.Place(
            [Server("/src/site", "db", """{"command": "db-mcp"}"""), Server("/src/site-wt", "db", """{"command": "db-mcp"}""")],
            Places(In("/src/site", Site), In("/src/site-wt", Site, main: false)));

        Assert.Single(entries);
        Assert.Empty(notes);
    }

    [Fact]
    public void When_two_folders_of_one_project_disagree_the_main_worktree_wins_and_a_note_says_so()
    {
        var (entries, _, notes) = LocalMcpServers.Place(
            [Server("/src/a-worktree", "db", """{"command": "old"}"""), Server("/src/z-main", "db", """{"command": "new"}""")],
            Places(In("/src/a-worktree", Site, main: false), In("/src/z-main", Site)));

        Assert.Equal("new", Assert.Single(entries).Value!["command"]!.GetValue<string>());
        Assert.Contains("/src/a-worktree", Assert.Single(notes));
    }

    [Fact]
    public void Placed_servers_hold_back_env_and_headers_and_send_no_folder_path()
    {
        var (entries, _, _) = LocalMcpServers.Place(
            [Server("/home/me/src/site", "api", """{"type": "http", "url": "https://x.example/mcp", "headers": {"Authorization": "Bearer abc"}, "env": {"KEY": "v1"}}""")],
            Places(In("/home/me/src/site", Site)));
        var document = ConfigurationDocument.Build("claude-code", new HarnessConfiguration("/home/me", entries, []), ignoreCase: false);

        Assert.DoesNotContain("/home/me/src/site", document.Json);
        Assert.DoesNotContain("Bearer abc", document.Json);
        Assert.DoesNotContain("v1", document.Json);
        Assert.Contains(new HeldBackValue("mcp/11111111-2222-3333-4444-555555555555/api/headers/Authorization", "header"), document.HeldBack);
        Assert.Contains(new HeldBackValue("mcp/11111111-2222-3333-4444-555555555555/api/env/KEY", "env"), document.HeldBack);
    }
}
