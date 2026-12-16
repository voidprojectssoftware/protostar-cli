using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Mcp;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Tests for <c>configs secrets</c>: which held-back values a pulled source had, which of them this machine lacks, and that
/// a typed value reaches only this machine's files and <c>claude</c>'s standard input, never an argument or an outcome.
/// </summary>
public sealed class ConfigSecretsTests : IDisposable
{
    private const string Planted = "planted-value-7f3a";
    private const string PlantedToo = "planted-value-91c2";

    private readonly string _home = Path.Combine(Path.GetTempPath(), "protostar-secretstest-" + Guid.NewGuid().ToString("N"));
    private readonly Claude _claude = new();
    private readonly MemoryLedger _ledger = new();

    public ConfigSecretsTests() => Directory.CreateDirectory(Path.Combine(_home, ".claude"));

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

    private string ConfigDir => Path.Combine(_home, ".claude");

    [Fact]
    public void A_source_holds_back_env_names_mcp_values_and_whole_entries_by_name_only()
    {
        var source = new Dictionary<string, JsonObject>
        {
            ["settings/env/API_KEY"] = Node("""{"key":"settings/env/API_KEY","kind":"env","heldBack":true}"""),
            ["settings/model"] = Node("""{"key":"settings/model","kind":"setting","value":"opus"}"""),
            ["mcp/github"] = Node("""{"key":"mcp/github","kind":"mcp-server","value":{"command":"npx","env":{"GITHUB_TOKEN":{"heldBack":true}},"headers":{"Authorization":{"heldBack":true}}}}"""),
            ["mcp/tool"] = Node("""{"key":"mcp/tool","kind":"mcp-server","value":{"command":"tool","args":[{"heldBack":true,"secretType":"github-token"}]}}"""),
            ["mcp/0b9e2a3c-0000-0000-0000-000000000001/notes"] = Node("""{"key":"mcp/0b9e2a3c-0000-0000-0000-000000000001/notes","kind":"mcp-server","value":{"command":"notes","env":{"NOTES_KEY":{"heldBack":true}}}}"""),
            ["file/hooks/deploy.sh"] = Node("""{"key":"file/hooks/deploy.sh","kind":"file","heldBack":true,"secretType":"github-token"}"""),
            ["file/CLAUDE.md"] = Node("""{"key":"file/CLAUDE.md","kind":"file","sha256":"AB","size":2}"""),
        };

        var held = ConfigSecrets.HeldBackIn(source, key => key.EndsWith("/notes", StringComparison.Ordinal) ? "/work/app" : null);

        Assert.Equal(
            [
                "file/hooks/deploy.sh entry github-token",
                "mcp/0b9e2a3c-0000-0000-0000-000000000001/notes mcpEnv NOTES_KEY /work/app",
                "mcp/github mcpEnv GITHUB_TOKEN",
                "mcp/github mcpHeader Authorization",
                "mcp/tool entry github-token",
                "settings/env/API_KEY settingsEnv API_KEY",
            ],
            held.Select(Describe).OrderBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void Only_a_value_whose_place_is_here_and_empty_is_missing_and_a_whole_entry_is_listed_while_it_is_absent()
    {
        Settings("""{"env":{"EDITOR":"vim"}}""");
        State("""{"mcpServers":{"github":{"command":"npx","env":{"OTHER":"x"}},"full":{"command":"f","env":{"K":"v"}}}}""");
        File.WriteAllText(Path.Combine(ConfigDir, "CLAUDE.md"), "# rules");
        Pulled("laptop",
            new HeldBackSecret("settings/env/EDITOR", SecretPlace.SettingsEnv, "EDITOR"),
            new HeldBackSecret("settings/env/API_KEY", SecretPlace.SettingsEnv, "API_KEY"),
            new HeldBackSecret("mcp/github", SecretPlace.McpEnv, "GITHUB_TOKEN"),
            new HeldBackSecret("mcp/full", SecretPlace.McpEnv, "K"),
            new HeldBackSecret("mcp/absent", SecretPlace.McpEnv, "X"),
            new HeldBackSecret("file/hooks/deploy.sh", SecretPlace.Entry, SecretType: "github-token"),
            new HeldBackSecret("file/CLAUDE.md", SecretPlace.Entry, SecretType: "password"));
        Pulled("desktop", new HeldBackSecret("settings/env/API_KEY", SecretPlace.SettingsEnv, "API_KEY"));

        var found = Service().FindSecrets(ConfigDir)!;

        Assert.True(found.Pulled);
        Assert.Equal(["mcp/github/env/GITHUB_TOKEN", "settings/env/API_KEY"], found.Missing.Select(m => m.Key));
        Assert.Equal("file/hooks/deploy.sh", Assert.Single(found.CannotFill).Key);
    }

    [Fact]
    public void Nothing_pulled_means_nothing_to_ask()
    {
        var found = Service().FindSecrets(ConfigDir)!;

        Assert.False(found.Pulled);
        Assert.Empty(found.Missing);
    }

    [Fact]
    public void Typed_values_go_into_settings_env_and_through_claudes_standard_input_never_an_argument()
    {
        Settings("""{"model":"opus","env":{"EDITOR":"vim"}}""");
        var github = Node("""{"command":"npx","env":{"OTHER":"own-value"}}""");
        State($$$"""{"mcpServers":{"github":{{{github.ToJsonString()}}}}}""");
        var before = Hash("mcp/github", github);
        Pulled("laptop", [new HeldBackSecret("settings/env/API_KEY", SecretPlace.SettingsEnv, "API_KEY"), new HeldBackSecret("mcp/github", SecretPlace.McpEnv, "GITHUB_TOKEN")],
            ("mcp/github", before));

        var service = Service();
        var found = service.FindSecrets(ConfigDir)!;
        var written = service.WriteSecrets(found, new Dictionary<string, string>
        {
            ["settings/env/API_KEY"] = Planted,
            ["mcp/github/env/GITHUB_TOKEN"] = PlantedToo,
        });

        Assert.Equal(["mcp/github/env/GITHUB_TOKEN", "settings/env/API_KEY"], written.Set.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Empty(written.Skipped);
        var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(ConfigDir, "settings.json")))!;
        Assert.Equal(Planted, settings["env"]!["API_KEY"]!.GetValue<string>());
        Assert.Equal("vim", settings["env"]!["EDITOR"]!.GetValue<string>());
        Assert.Equal("opus", settings["model"]!.GetValue<string>());

        var add = Assert.Single(_claude.Calls, c => c.Arguments.Contains("add-json", StringComparison.Ordinal));
        Assert.Equal("mcp add-json --scope user github -", add.Arguments);
        var sent = JsonNode.Parse(add.Input!)!;
        Assert.Equal(PlantedToo, sent["env"]!["GITHUB_TOKEN"]!.GetValue<string>());
        Assert.Equal("own-value", sent["env"]!["OTHER"]!.GetValue<string>());
        Assert.DoesNotContain(_claude.Calls, c => c.Arguments.Contains(Planted, StringComparison.Ordinal) || c.Arguments.Contains(PlantedToo, StringComparison.Ordinal));
        Assert.DoesNotContain(written.Outcomes.SelectMany(o => o.Commands.Append(o.Problem ?? "")), t => t.Contains(Planted, StringComparison.Ordinal) || t.Contains(PlantedToo, StringComparison.Ordinal));

        // The server as it is now is what the last pull is recorded to have left, so the next pull sees no change here.
        var after = Hash("mcp/github", Node($$$"""{"command":"npx","env":{"OTHER":"own-value","GITHUB_TOKEN":"{{{PlantedToo}}}"}}"""));
        Assert.NotEqual(before, after);
        Assert.Equal(after, _ledger.Records.Values.Single().Entries["mcp/github"].Local);
    }

    [Fact]
    public void An_empty_answer_skips_the_key_and_it_stays_missing()
    {
        Settings("{}");
        Pulled("laptop", new HeldBackSecret("settings/env/API_KEY", SecretPlace.SettingsEnv, "API_KEY"));
        var service = Service();

        var written = service.WriteSecrets(service.FindSecrets(ConfigDir)!, new Dictionary<string, string> { ["settings/env/API_KEY"] = "" });

        Assert.Empty(written.Set);
        Assert.Equal(["settings/env/API_KEY"], written.Skipped);
        Assert.Equal("settings/env/API_KEY", Assert.Single(service.FindSecrets(ConfigDir)!.Missing).Key);
    }

    [Fact]
    public void A_claude_that_fails_and_repeats_its_input_never_brings_the_typed_value_back()
    {
        State("""{"mcpServers":{"github":{"command":"npx"}}}""");
        Pulled("laptop", new HeldBackSecret("mcp/github", SecretPlace.McpEnv, "GITHUB_TOKEN"));
        _claude.FailAdd = true;
        var service = Service();

        var written = service.WriteSecrets(service.FindSecrets(ConfigDir)!, new Dictionary<string, string> { ["mcp/github/env/GITHUB_TOKEN"] = Planted });

        var outcome = Assert.Single(written.Outcomes);
        Assert.False(outcome.Done);
        Assert.Contains(ConfigApply.SecretPlaceholder, outcome.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain(outcome.Commands.Append(outcome.Problem!), t => t.Contains(Planted, StringComparison.Ordinal));
        Assert.Empty(written.Set);
        Assert.DoesNotContain(_claude.Calls, c => c.Arguments.Contains(Planted, StringComparison.Ordinal));
    }

    [Fact]
    public void A_local_scope_server_is_written_in_its_checkout()
    {
        var folder = Path.Combine(_home, "src", "app");
        State("{\"projects\":{" + System.Text.Json.JsonSerializer.Serialize(folder) + ":{\"mcpServers\":{\"notes\":{\"command\":\"notes\"}}}}}");
        Pulled("laptop", new HeldBackSecret("mcp/0b9e2a3c-0000-0000-0000-000000000001/notes", SecretPlace.McpEnv, "NOTES_KEY", Folder: folder));
        var service = Service();
        var found = service.FindSecrets(ConfigDir)!;

        service.WriteSecrets(found, new Dictionary<string, string> { [Assert.Single(found.Missing).Key] = Planted });

        var add = Assert.Single(_claude.Calls, c => c.Arguments.Contains("add-json", StringComparison.Ordinal));
        Assert.Equal("mcp add-json --scope local notes -", add.Arguments);
        Assert.Equal(folder, add.WorkingDirectory);
    }

    [Fact]
    public void Claude_Code_writes_an_env_value_into_settings_and_keeps_every_other_key()
    {
        Settings("""{"theme":"dark"}""");
        var location = new HarnessLocation(ConfigDir, Path.Combine(ConfigDir, "settings.json"));

        var outcomes = Harness().WriteConfiguration(location, [new ConfigurationWrite("settings/env/API_KEY", "env", JsonValue.Create(Planted))]);

        Assert.True(Assert.Single(outcomes).Done);
        var settings = JsonNode.Parse(File.ReadAllText(location.SettingsPath))!;
        Assert.Equal("dark", settings["theme"]!.GetValue<string>());
        Assert.Equal(Planted, settings["env"]!["API_KEY"]!.GetValue<string>());
    }

    private static string Describe(HeldBackSecret h) =>
        string.Join(' ', new[] { h.Key, System.Text.Json.JsonSerializer.Serialize(h.Place).Trim('"'), h.Name ?? h.SecretType, h.Folder }.Where(s => s is not null));

    private static JsonObject Node(string json) => JsonNode.Parse(json)!.AsObject();

    private string Hash(string key, JsonObject value) =>
        ConfigApply.WrittenHashes("claude-code", _home, [new ConfigurationWrite(key, "mcp-server", value)], false)[key];

    private void Settings(string json) => File.WriteAllText(Path.Combine(ConfigDir, "settings.json"), json);

    private void State(string json) => File.WriteAllText(Path.Combine(_home, ".claude.json"), json);

    private void Pulled(string source, params HeldBackSecret[] heldBack) => Pulled(source, heldBack, Array.Empty<(string, string)>());

    private void Pulled(string source, HeldBackSecret[] heldBack, params (string Key, string Local)[] entries) =>
        _ledger.Records[$"https://registry.test|{ConfigDir}|machine:{source}"] = new ConfigLedgerSource(
            source, 1, DateTimeOffset.UnixEpoch, entries.ToDictionary(e => e.Key, e => new ConfigLedgerEntry(e.Local, e.Local, true)))
        {
            HeldBack = heldBack,
        };

    private ClaudeCodeHarness Harness() => new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), _claude, _home);

    // Only the catalog and the ledger are used: configs secrets asks no registry.
    private ConfigurationService Service() => new(null!, null!, null!, null!, null!, new HarnessCatalog([Harness()]), null!, null!, _ledger);

    private sealed class MemoryLedger : IConfigLedger
    {
        public Dictionary<string, ConfigLedgerSource> Records { get; } = new(StringComparer.Ordinal);

        public ConfigLedgerSource? Get(Uri registry, string configDir, string source) => throw new InvalidOperationException("configs secrets reads by folder.");

        public bool Record(Uri registry, string configDir, string source, ConfigLedgerSource record) => throw new InvalidOperationException("configs secrets records by key.");

        public IReadOnlyDictionary<string, ConfigLedgerSource> InFolder(string configDir) =>
            Records.Where(p => p.Key.Contains($"|{configDir}|", StringComparison.Ordinal)).ToDictionary(p => p.Key, p => p.Value);

        public bool Record(string key, ConfigLedgerSource record)
        {
            Records[key] = record;
            return true;
        }

        public ConfigApplied? LastApplied(Uri registry, string configDir) => throw new InvalidOperationException("configs secrets reads by folder.");

        public string? Pushed(Uri registry, string configDir) => throw new InvalidOperationException("configs secrets never pushes.");

        public void RecordPushed(Uri registry, string configDir, string fingerprint, int version, ServedFingerprint? served = null) => throw new InvalidOperationException("configs secrets never pushes.");
    }

    private sealed class Claude : IClaudeCommand
    {
        public bool FailAdd { get; set; }

        public List<(string Arguments, string? WorkingDirectory, string? Input)> Calls { get; } = [];

        public string? Find() => "/usr/bin/claude";

        public (int ExitCode, string Output) Run(string executable, IReadOnlyList<string> arguments, string? configDir, string? workingDirectory = null, string? input = null)
        {
            Calls.Add((string.Join(' ', arguments), workingDirectory, input));
            return FailAdd && arguments[1] == "add-json" ? (1, $"Invalid server: {input}") : (0, "ok");
        }
    }
}
