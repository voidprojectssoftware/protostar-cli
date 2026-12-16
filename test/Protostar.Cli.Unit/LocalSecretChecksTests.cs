using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Contract tests for the local secret checks (protostar-cli#363): a pull's hashes and the unchanged-setup checks use the
/// patterns the push to the same registry uses, where it lists <c>secret-patterns</c>, and the built-in ones otherwise.
/// </summary>
[Collection("ProtostarConfigDir")]
public sealed class LocalSecretChecksTests : IDisposable
{
    private const string Registry = "https://registry.test";
    private const string Home = "/home/bob";

    // Held back whole by the built-in patterns.
    private const string Password = "password=planted-hunter2";

    // The same built-in hold, and a value only the registry's pattern names.
    private const string PasswordAndAcme = "password=planted-hunter2 acme_1234567";

    private readonly string _root = Directory.CreateTempSubdirectory("pstar-local-secrets-").FullName;
    private readonly string? _previous = Environment.GetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar);

    public LocalSecretChecksTests() => Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, Path.Combine(_root, "protostar"));

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _previous);
        Directory.Delete(_root, recursive: true);
    }

    private static SecretMatcher Served { get; } = SecretMatcher.FromServed(new ServedSecretPatterns
    {
        Version = "v1",
        MatchTimeoutMilliseconds = 5000,
        Patterns = [new ServedSecretPattern { Type = "acme-key", Regex = "acme_[0-9]{6,}", Options = ["CultureInvariant"] }],
    });

    private string Claude => Path.Combine(_root, ".claude");

    [Fact]
    public void A_written_entrys_hash_agrees_with_the_pushed_document_built_with_the_registrys_patterns()
    {
        var write = new ConfigurationWrite("settings/vendor", "setting", JsonValue.Create("acme_1234567"));
        var pushed = Pushed(Served, new HarnessConfigurationEntry("settings/vendor", "setting", JsonValue.Create("acme_1234567")));

        var served = ConfigApply.WrittenHashes("claude-code", Home, [write], false, Served)["settings/vendor"];
        var builtIn = ConfigApply.WrittenHashes("claude-code", Home, [write], false)["settings/vendor"];

        Assert.Equal(ConfigApply.EntryHash(pushed["settings/vendor"]), served);
        Assert.NotEqual(served, builtIn);
        Assert.Equal(builtIn, ConfigApply.WrittenHashes("claude-code", Home, [write], false, SecretMatcher.BuiltIn)["settings/vendor"]);
    }

    [Fact]
    public void A_pull_writes_nothing_where_the_only_difference_is_a_value_the_registrys_patterns_hold_back_here()
    {
        // The source holds the value back under the registry's type; this machine has its own, which a push holds back alike.
        var raw = new HarnessConfigurationEntry("settings/vendor", "setting", JsonValue.Create("acme_1234567"));
        var source = new JsonObject
        {
            ["key"] = "settings/vendor", ["kind"] = "setting", ["value"] = new JsonObject { ["heldBack"] = true, ["secretType"] = "acme-key" },
        };

        // here: this machine as the pull's push-built document has it (BuildAsync); secrets: what the plan's hashes use.
        ApplyItems Plan(SecretMatcher here, SecretMatcher? secrets)
        {
            var built = Pushed(here, raw);
            var diff = new ConfigDiff(
                "claude-code", new ConfigDiffSide(Guid.NewGuid(), "desktop", "linux", null), new ConfigDiffSide(Guid.NewGuid(), "laptop", "linux", 3), 0,
                [new ConfigDiffEntry("settings/vendor", "setting", "changed", built["settings/vendor"], source, null, [])]);
            return ConfigApply.Plan(diff, new Dictionary<string, JsonObject> { ["settings/vendor"] = source }, built,
                new Dictionary<string, HarnessConfigurationEntry> { ["settings/vendor"] = raw }, null, Home, "laptop", secrets);
        }

        Assert.Empty(Plan(Served, Served).Items);

        // Before cli#363 the hash was the built-in patterns' while this machine's document was the registry's: a needless write.
        Assert.Equal(ApplyStep.Change, Assert.Single(Plan(Served, null).Items).Step);

        // A registry without secret-patterns: built-in on both sides, as before.
        Assert.Empty(Plan(SecretMatcher.BuiltIn, null).Items);
    }

    [Fact]
    public async Task The_unchanged_setup_shortcut_sees_a_change_only_the_registrys_patterns_see()
    {
        WriteSettings(Password);
        var ledger = new ConfigLedger();
        ledger.RecordPushed(new Uri(Registry), Claude, Fingerprint(), 4, new ServedFingerprint(Fingerprint(Served), "v1"));
        var patterns = new Patterns(Served, cached: true);

        var same = await Service(ledger, new NoRequests(), patterns).BackUpAsync(Registry, Claude, CancellationToken.None);
        var builtInBefore = Fingerprint();
        WriteSettings(PasswordAndAcme);
        var tokens = new CountingTokens();
        var changed = await Service(ledger, tokens, patterns).BackUpAsync(Registry, Claude, CancellationToken.None);

        Assert.True(same.Value!.Unchanged);
        Assert.Equal(builtInBefore, Fingerprint());
        Assert.Null(changed.Value);
        Assert.Equal(1, tokens.Asked);
    }

    [Fact]
    public async Task The_shortcut_reads_the_registrys_patterns_once_when_the_last_backup_used_them_and_they_are_not_held()
    {
        WriteSettings(Password);
        var ledger = new ConfigLedger();
        ledger.RecordPushed(new Uri(Registry), Claude, Fingerprint(), 4, new ServedFingerprint(Fingerprint(Served), "v1"));
        var patterns = new Patterns(Served, cached: false);

        var run = await Service(ledger, new SignedIn(), patterns).BackUpAsync(Registry, Claude, CancellationToken.None);

        Assert.True(run.Value!.Unchanged);
        Assert.Equal(1, patterns.Asked);
    }

    [Fact]
    public async Task Without_the_capability_the_shortcut_asks_nothing_and_decides_by_the_built_in_patterns_as_before()
    {
        // A push to a registry without secret-patterns records no served fingerprint.
        WriteSettings(Password);
        var ledger = new ConfigLedger();
        ledger.RecordPushed(new Uri(Registry), Claude, Fingerprint(), 4);
        var patterns = new Patterns(Served, cached: false);

        WriteSettings(PasswordAndAcme);
        var run = await Service(ledger, new NoRequests(), patterns).BackUpAsync(Registry, Claude, CancellationToken.None);

        Assert.True(run.Value!.Unchanged);
        Assert.Equal(0, patterns.Asked);
        Assert.DoesNotContain("served", File.ReadAllText(Path.Combine(_root, "protostar", "config-ledger.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_hook_check_uses_the_registrys_patterns_only_when_held_and_never_asks()
    {
        WriteSettings(Password);
        var ledger = new ConfigLedger();
        ledger.RecordPushed(new Uri(Registry), Claude, Fingerprint(), 4, new ServedFingerprint(Fingerprint(Served), "v1"));
        WriteSettings(PasswordAndAcme);

        var held = new Patterns(Served, cached: true);
        var notHeld = new Patterns(Served, cached: false);

        Assert.True(Service(ledger, new NoRequests(), held).Changed(Registry, Claude));
        Assert.False(Service(ledger, new NoRequests(), notHeld).Changed(Registry, Claude));
        Assert.Equal(0, held.Asked + notHeld.Asked);
    }

    [Fact]
    public void A_held_set_of_another_version_than_the_last_backups_counts_as_a_change()
    {
        WriteSettings(Password);
        var ledger = new ConfigLedger();
        ledger.RecordPushed(new Uri(Registry), Claude, Fingerprint(), 4, new ServedFingerprint(Fingerprint(Served), "v0"));

        Assert.True(Service(ledger, new NoRequests(), new Patterns(Served, cached: true)).Changed(Registry, Claude));
    }

    // This machine's entries as a push builds them with these patterns.
    private static Dictionary<string, JsonObject> Pushed(SecretMatcher secrets, params HarnessConfigurationEntry[] entries) =>
        ConfigApply.Entries(JsonNode.Parse(ConfigurationDocument.Build("claude-code", new HarnessConfiguration(Home, entries, []), false, secrets: secrets).Json)!.AsObject());

    private void WriteSettings(string helper)
    {
        Directory.CreateDirectory(Claude);
        File.WriteAllText(Path.Combine(Claude, "settings.json"), new JsonObject { ["helper"] = helper }.ToJsonString());
    }

    private ConfigurationService Service(IConfigLedger ledger, IAccessTokenProvider tokens, ISecretPatternSource patterns) =>
        new(tokens, null!, null!, null!, new Machine(), new HarnessCatalog([Harness()]), null!, null!, ledger, patterns);

    private ClaudeCodeHarness Harness() => new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand(), _root);

    private string Fingerprint(SecretMatcher? secrets = null) =>
        ConfigurationService.Fingerprint(Harness().ReadConfiguration(new HarnessLocation(Claude, Path.Combine(Claude, "settings.json"), false)), secrets);

    private sealed class Patterns : ISecretPatternSource
    {
        private readonly SecretMatcher _served;
        private readonly bool _cached;

        public Patterns(SecretMatcher served, bool cached)
        {
            _served = served;
            _cached = cached;
        }

        public int Asked { get; private set; }

        public Task<SecretMatcher> ForAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
        {
            Asked++;
            return Task.FromResult(_served);
        }

        public SecretMatcher? Cached(Uri registry) => _cached ? _served : null;
    }

    private sealed class NoRequests : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This check asks the registry nothing.");
    }

    private sealed class SignedIn : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) =>
            Task.FromResult(SessionLookups.Of(new StoredToken { Registry = Registry, AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) }));
    }

    private sealed class CountingTokens : IAccessTokenProvider
    {
        public int Asked { get; private set; }

        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken)
        {
            Asked++;
            return Task.FromResult(SessionLookups.Of(null));
        }
    }

    private sealed class Machine : IMachineIdentity
    {
        public MachineInfo Get() => new(Guid.Empty, "laptop", "linux");

        public bool IsRegisteredWith(Uri registry) => true;

        public void MarkRegistered(Uri registry)
        {
        }

        public void ForgetRegistration(Uri registry) => throw new NotSupportedException();

        public void Rename(string name) => throw new NotSupportedException("A backup never renames the machine.");
    }
}
