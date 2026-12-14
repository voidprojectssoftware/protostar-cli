using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Mcp;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Tests for plugins and marketplaces in a snapshot (protostar-cli#217): recorded as name, version and source, never a path or a
/// cache; planned as additions only, a local-folder marketplace flagged; and reinstalled through <c>claude plugin</c>.
/// </summary>
public sealed class PluginEntriesTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "protostar-plugintest-" + Guid.NewGuid().ToString("N"));
    private readonly RecordingClaude _claude = new();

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

    private HarnessLocation Location => new(Path.Combine(_home, ".claude"), Path.Combine(_home, ".claude", "settings.json"), false);

    private ClaudeCodeHarness Harness() => new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), _claude, _home);

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_home, ".claude", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string J(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    [Fact]
    public void A_snapshot_records_user_scope_plugins_with_their_version_and_marketplaces_by_source_only()
    {
        var plugins = Path.Combine(_home, ".claude", "plugins");
        Write("plugins/known_marketplaces.json", $$"""
            {
              "b-fac": { "source": { "source": "github", "repo": "acme/b-fac" }, "installLocation": {{J(plugins + "/marketplaces/b-fac")}}, "lastUpdated": "2026-12-01T00:00:00Z", "autoUpdate": true },
              "mine": { "source": { "source": "directory", "path": {{J(_home + "/src/my-market")}} }, "installLocation": {{J(_home + "/src/my-market")}}, "lastUpdated": "2026-12-01T00:00:00Z" },
              "private": { "source": { "source": "url", "url": "https://example.com/marketplace.json", "headers": { "Authorization": "Bearer abc" } }, "installLocation": "x" }
            }
            """);
        Write("plugins/installed_plugins.json", $$"""
            {
              "version": 2,
              "plugins": {
                "b-fac@b-fac": [ { "scope": "user", "installPath": {{J(plugins + "/cache/b-fac/b-fac/1.4.0")}}, "version": "1.4.0", "installedAt": "2026-12-01T00:00:00Z", "gitCommitSha": "0123456789abcdef0123456789abcdef01234567" } ],
                "repo-only@b-fac": [ { "scope": "project", "projectPath": {{J(_home + "/src/acme")}}, "installPath": "p", "version": "2.0.0" } ],
                "both@mine": [ { "scope": "local", "projectPath": "x", "installPath": "p", "version": "1" }, { "scope": "user", "installPath": "q", "version": "3.1.0" } ]
              }
            }
            """);
        Write("plugins/cache/b-fac/b-fac/1.4.0/plugin.json", "{}");

        var read = Harness().ReadConfiguration(Location);
        var document = ConfigurationDocument.Build("claude-code", read, OperatingSystem.IsWindows());
        var entries = ConfigApply.Entries(JsonNode.Parse(document.Json)!.AsObject());

        Assert.Equal(
            ["marketplace/b-fac", "marketplace/mine", "marketplace/private", "plugin/b-fac@b-fac", "plugin/both@mine"],
            entries.Keys.Where(k => k.StartsWith("marketplace/", StringComparison.Ordinal) || k.StartsWith("plugin/", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal("""{"repo":"acme/b-fac","source":"github"}""", entries["marketplace/b-fac"]["value"]!.ToJsonString());
        Assert.Equal("""{"path":"~/src/my-market","source":"directory"}""", entries["marketplace/mine"]["value"]!.ToJsonString());
        Assert.Equal("""{"version":"1.4.0"}""", entries["plugin/b-fac@b-fac"]["value"]!.ToJsonString());
        Assert.Equal("""{"version":"3.1.0"}""", entries["plugin/both@mine"]["value"]!.ToJsonString());
        Assert.True(entries["marketplace/private"]["value"]!["headers"]!["Authorization"]!["heldBack"]!.GetValue<bool>());

        foreach (var never in new[] { "installPath", "installLocation", "lastUpdated", "installedAt", "gitCommitSha", "cache", "Bearer abc", _home })
            Assert.DoesNotContain(never, document.Json, StringComparison.Ordinal);
        Assert.DoesNotContain(entries.Keys, k => k.Contains("cache", StringComparison.Ordinal));
    }

    [Fact]
    public void The_first_installed_plugins_layout_one_install_per_plugin_with_no_scope_reads_as_user_scope()
    {
        Write("plugins/installed_plugins.json", """{ "version": 1, "plugins": { "one@market": { "version": "1.0.0", "installPath": "p", "isLocal": false } } }""");

        var read = Harness().ReadConfiguration(Location);

        var entry = Assert.Single(read.Entries, e => e.Kind == PluginEntries.PluginKind);
        Assert.Equal("plugin/one@market", entry.Key);
        Assert.Equal("""{"version":"1.0.0"}""", entry.Value!.ToJsonString());
    }

    [Theory]
    [InlineData("""{"source":"github","repo":"acme/m"}""", "plugin marketplace add acme/m --scope user")]
    [InlineData("""{"source":"github","repo":"acme/m","ref":"v2"}""", "plugin marketplace add acme/m#v2 --scope user")]
    [InlineData("""{"source":"git","url":"https://git.example.com/m.git","sparsePaths":["a","b"]}""", "plugin marketplace add https://git.example.com/m.git --scope user --sparse a b")]
    [InlineData("""{"source":"url","url":"https://example.com/marketplace.json"}""", "plugin marketplace add https://example.com/marketplace.json --scope user")]
    [InlineData("""{"source":"directory","path":"/home/bob/src/m"}""", "plugin marketplace add /home/bob/src/m --scope user")]
    [InlineData("""{"source":"npm","package":"m"}""", null)]
    [InlineData("""{"source":"github","repo":"acme/m","path":"sub"}""", null)]
    [InlineData("""{"source":"url","url":"https://example.com/m.json","headers":{"A":"b"}}""", null)]
    public void A_marketplace_source_becomes_the_argument_claude_plugin_marketplace_add_takes(string source, string? expected)
    {
        var (arguments, problem) = PluginEntries.MarketplaceAdd(JsonNode.Parse(source));

        Assert.Equal(expected, arguments is null ? null : string.Join(' ', arguments));
        Assert.Equal(expected is null, problem is not null);
    }

    [Fact]
    public void Apply_adds_the_marketplace_then_installs_the_plugin_at_user_scope()
    {
        var outcomes = Harness().WriteConfiguration(Location, [
            new ConfigurationWrite("plugin/b-fac@b-fac", PluginEntries.PluginKind, new JsonObject { ["version"] = "1.4.0" }),
            new ConfigurationWrite("marketplace/b-fac", PluginEntries.MarketplaceKind, new JsonObject { ["source"] = "github", ["repo"] = "acme/b-fac" }),
        ]);

        Assert.Equal(["plugin marketplace add acme/b-fac --scope user", "plugin install b-fac@b-fac --scope user"], _claude.Calls);
        Assert.All(outcomes, o => Assert.True(o.Done));
        Assert.Equal(["claude plugin marketplace add acme/b-fac --scope user"], outcomes.Single(o => o.Key == "marketplace/b-fac").Commands);
    }

    [Fact]
    public void A_plugin_whose_marketplace_could_not_be_added_is_not_tried()
    {
        _claude.Fail = "marketplace";

        var outcomes = Harness().WriteConfiguration(Location, [
            new ConfigurationWrite("marketplace/m", PluginEntries.MarketplaceKind, new JsonObject { ["source"] = "github", ["repo"] = "acme/m" }),
            new ConfigurationWrite("plugin/p@m", PluginEntries.PluginKind, new JsonObject()),
        ]);

        Assert.Equal(["plugin marketplace add acme/m --scope user"], _claude.Calls);
        Assert.All(outcomes, o => Assert.False(o.Done));
        Assert.Equal("boom", outcomes[0].Problem);
        Assert.Equal(["claude plugin install 'p@m' --scope user"], outcomes[1].Commands);
    }

    [Fact]
    public void Without_claude_nothing_runs_and_each_command_is_handed_back()
    {
        _claude.Path = null;

        var outcomes = Harness().WriteConfiguration(Location, [
            new ConfigurationWrite("marketplace/m", PluginEntries.MarketplaceKind, new JsonObject { ["source"] = "directory", ["path"] = "/home/bob/src/m" }),
            new ConfigurationWrite("plugin/p@m", PluginEntries.PluginKind, new JsonObject { ["version"] = "1" }),
        ]);

        Assert.Empty(_claude.Calls);
        Assert.Equal(["claude plugin marketplace add /home/bob/src/m --scope user"], outcomes[0].Commands);
        Assert.Equal(["claude plugin install 'p@m' --scope user"], outcomes[1].Commands);
        Assert.All(outcomes, o => Assert.Equal("no claude command was found", o.Problem));
    }

    private static JsonObject Marketplace(string name, JsonObject source) => new() { ["key"] = $"marketplace/{name}", ["kind"] = "marketplace", ["value"] = source };

    private static JsonObject Plugin(string id, string version) => new() { ["key"] = $"plugin/{id}", ["kind"] = "plugin", ["value"] = new JsonObject { ["version"] = version } };

    private static ConfigDiffEntry Diff(string change, JsonObject? here, JsonObject? there) =>
        new((here ?? there)!["key"]!.GetValue<string>(), (here ?? there)!["kind"]!.GetValue<string>(), change, here, there, null, []);

    private static ApplyItems Plan(ConfigDiffEntry[] diff, JsonObject[] source, JsonObject[] here) => ConfigApply.Plan(
        new ConfigDiff("claude-code", new ConfigDiffSide(Guid.NewGuid(), "desktop", "linux", null), new ConfigDiffSide(Guid.NewGuid(), "laptop", "linux", 3), 0, diff),
        source.ToDictionary(e => e["key"]!.GetValue<string>(), e => e), here.ToDictionary(e => e["key"]!.GetValue<string>(), e => e),
        new Dictionary<string, HarnessConfigurationEntry>(), null, "/home/bob", "laptop");

    [Fact]
    public void A_pull_adds_what_this_machine_lacks_flags_a_local_folder_and_never_removes_or_downgrades()
    {
        var github = Marketplace("b-fac", new JsonObject { ["source"] = "github", ["repo"] = "acme/b-fac" });
        var local = Marketplace("mine", new JsonObject { ["source"] = "directory", ["path"] = "~/src/my-market" });
        var other = Marketplace("same-name", new JsonObject { ["source"] = "github", ["repo"] = "acme/one" });
        var otherHere = Marketplace("same-name", new JsonObject { ["source"] = "github", ["repo"] = "fork/one" });
        var plugin = Plugin("b-fac@b-fac", "1.4.0");
        var newer = Plugin("p@b-fac", "1.0.0");
        var newerHere = Plugin("p@b-fac", "2.0.0");
        var onlyHere = Plugin("extra@b-fac", "1.0.0");

        var plan = Plan(
            [Diff("only-right", null, github), Diff("only-right", null, local), Diff("changed", otherHere, other), Diff("only-right", null, plugin),
             Diff("changed", newerHere, newer), Diff("only-left", onlyHere, null)],
            [github, local, other, plugin, newer], [otherHere, newerHere, onlyHere]);

        Assert.Equal(["marketplace/b-fac", "marketplace/mine", "marketplace/same-name", "plugin/b-fac@b-fac"], plan.Items.Select(i => i.Key));
        Assert.Equal(ApplyStep.Add, plan.Items[0].Step);
        Assert.Empty(plan.Items[0].Flags);
        Assert.Equal(ApplyStep.Add, plan.Items[1].Step);
        Assert.Equal("/home/bob/src/my-market", plan.Items[1].Write!.Value!["path"]!.GetValue<string>());
        Assert.Contains("a marketplace in a local folder, ~/src/my-market, which this machine may not have", plan.Items[1].Flags);
        Assert.Equal(ApplyStep.NotWritten, plan.Items[2].Step);
        Assert.Equal(ApplyStep.Add, plan.Items[3].Step);
        Assert.Empty(plan.Items[3].Flags);
    }

    [Fact]
    public void A_plugin_from_a_flagged_local_folder_marketplace_is_flagged_with_it()
    {
        var local = Marketplace("mine", new JsonObject { ["source"] = "directory", ["path"] = "~/src/my-market" });
        var plugin = Plugin("notes@mine", "0.2.0");

        var plan = Plan([Diff("only-right", null, local), Diff("only-right", null, plugin)], [local, plugin], []);

        Assert.Equal(["its marketplace, mine, is in a local folder"], plan.Items[1].Flags);
    }

    [Fact]
    public void A_marketplace_claude_cannot_add_is_listed_as_not_written()
    {
        var npm = Marketplace("n", new JsonObject { ["source"] = "npm", ["package"] = "n" });

        var item = Assert.Single(Plan([Diff("only-right", null, npm)], [npm], []).Items);

        Assert.Equal(ApplyStep.NotWritten, item.Step);
        Assert.Contains("npm", item.Reason, StringComparison.Ordinal);
    }

    private sealed class RecordingClaude : IClaudeCommand
    {
        public string? Path { get; set; } = "/usr/bin/claude";

        public string? Fail { get; set; }

        public List<string> Calls { get; } = [];

        public string? Find() => Path;

        public (int ExitCode, string Output) Run(string executable, IReadOnlyList<string> arguments, string? configDir, string? workingDirectory = null, string? input = null)
        {
            Calls.Add(string.Join(' ', arguments));
            return Fail is { } bad && arguments.Contains(bad) ? (1, "boom\n") : (0, "ok");
        }
    }
}
