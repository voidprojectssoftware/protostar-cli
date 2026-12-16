using Protostar.Cli.Auth;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Setup;
using Protostar.Cli.Sync;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Tests for <c>sync</c> and <c>setup</c> backing up this machine's setup, with the hook's fingerprint (cli#245).</summary>
[Collection("ProtostarConfigDir")]
public sealed class SetupBackupTests : IDisposable
{
    private const string Registry = "https://registry.test";

    private readonly string _root = Directory.CreateTempSubdirectory("pstar-setup-backup-").FullName;
    private readonly string? _previous = Environment.GetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar);

    public SetupBackupTests() => Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, Path.Combine(_root, "protostar"));

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _previous);
        Directory.Delete(_root, recursive: true);
    }

    private string Claude => Path.Combine(_root, ".claude");

    [Fact]
    public async Task An_unchanged_setup_is_not_sent_and_the_registry_is_never_asked()
    {
        WriteSettings("""{"model":"opus"}""");
        var ledger = new ConfigLedger();
        ledger.RecordPushed(new Uri(Registry), Claude, Fingerprint(), 4);

        // No token provider, API or capability check: any request would throw.
        var run = await Service(ledger, new NoRequests()).BackUpAsync(Registry, Claude, CancellationToken.None);

        Assert.True(run.Ok);
        Assert.Equal((true, false, false, 4, 1), (run.Value!.Unchanged, run.Value.Sent, run.Value.Created, run.Value.Version, run.Value.Entries));
        Assert.Equal(SetupOutcome.AlreadyDone, SyncSteps.BackupStep(run).Outcome);
    }

    [Fact]
    public async Task The_backup_is_one_span_with_its_outcome_and_version()
    {
        WriteSettings("""{"model":"opus"}""");
        var ledger = new ConfigLedger();
        ledger.RecordPushed(new Uri(Registry), Claude, Fingerprint(), 4);
        var spans = new List<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = s => s.Name == Protostar.Cli.Infrastructure.CliActivity.SourceName,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        await Service(ledger, new NoRequests()).BackUpAsync(Registry, Claude, CancellationToken.None);

        var span = Assert.Single(spans, s => s.OperationName == "ConfigurationService.BackUp");
        Assert.Equal("snapshot", span.GetTagItem("protostar.resource.kind"));
        Assert.Equal("unchanged", span.GetTagItem("protostar.outcome"));
        Assert.Equal(4, span.GetTagItem("protostar.resource.version"));
    }

    [Fact]
    public async Task A_changed_or_never_backed_up_setup_goes_to_the_push()
    {
        WriteSettings("""{"model":"opus"}""");
        var ledger = new ConfigLedger();
        var tokens = new CountingTokens();

        var never = await Service(ledger, tokens).BackUpAsync(Registry, Claude, CancellationToken.None);
        ledger.RecordPushed(new Uri(Registry), Claude, Fingerprint(), 1);
        WriteSettings("""{"model":"sonnet"}""");
        var changed = await Service(ledger, tokens).BackUpAsync(Registry, Claude, CancellationToken.None);
        // The fingerprint is per registry: another one is backed up on its own.
        WriteSettings("""{"model":"opus"}""");
        var other = await Service(ledger, tokens).BackUpAsync("https://other.test", Claude, CancellationToken.None);

        Assert.Equal(3, tokens.Asked);
        Assert.All([never, changed, other], r => Assert.Equal(SessionSyncFailure.NotLoggedIn, r.Failure));
    }

    [Fact]
    public async Task A_plugin_installed_since_the_last_backup_is_a_change_and_one_unchanged_is_not()
    {
        WriteSettings("""{"model":"opus"}""");
        WritePlugins("""{ "version": 2, "plugins": { "b-fac@b-fac": [ { "scope": "user", "installPath": "p", "version": "1.4.0" } ] } }""");
        var ledger = new ConfigLedger();
        ledger.RecordPushed(new Uri(Registry), Claude, Fingerprint(), 2);

        var same = await Service(ledger, new NoRequests()).BackUpAsync(Registry, Claude, CancellationToken.None);
        WritePlugins("""{ "version": 2, "plugins": { "b-fac@b-fac": [ { "scope": "user", "installPath": "p", "version": "1.4.0" } ], "notes@mine": [ { "scope": "user", "installPath": "q", "version": "0.2.0" } ] } }""");
        var tokens = new CountingTokens();
        var added = await Service(ledger, tokens).BackUpAsync(Registry, Claude, CancellationToken.None);

        Assert.True(same.Value!.Unchanged);
        Assert.Equal(2, same.Value.Entries);
        Assert.Equal(1, tokens.Asked);
        Assert.Null(added.Value);
    }

    [Fact]
    public void No_Claude_Code_is_a_skip_and_a_refusal_or_an_incompatible_registry_fails()
    {
        var url = new Uri(Registry);

        // Every supported registry has snapshots (cli#372): a registry on another API major is a failure, as in the other steps.
        Assert.Equal((SetupOutcome.Failed, SetupSkip.None), Classify(new(null, false, SessionSyncFailure.Incompatible, null, url, null)));
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.NoHarness), Classify(new(null, false, SessionSyncFailure.None, null, null, new ConfigRefusal(ConfigurationService.NoHarness, "no"))));
        Assert.Equal((SetupOutcome.Failed, SetupSkip.None), Classify(new(null, false, SessionSyncFailure.None, null, url, new ConfigRefusal("secret-found", "no"))));
        Assert.Equal((SetupOutcome.Done, SetupSkip.None), Classify(new(Push(created: true), true, SessionSyncFailure.None, null, url, null)));
    }

    [Fact]
    public void A_new_snapshot_is_counted_as_gone_up_and_names_the_command_that_brings_it_elsewhere()
    {
        var summary = Summary(Backup(new(Push(created: true), true, SessionSyncFailure.None, null, new Uri(Registry), null)));

        Assert.Equal(
            "This machine is level with the registry: its setup went up.\n" +
            "  Another machine applies it after a preview with `protostar configs pull --machine laptop`.",
            summary.TrimStart('✦', '*', ' '));
    }

    [Fact]
    public void An_unchanged_setup_leaves_nothing_to_do()
    {
        var unchanged = Push(created: false) with { Unchanged = true };

        Assert.StartsWith("Nothing to do.", Summary(Backup(new(unchanged, true, SessionSyncFailure.None, null, new Uri(Registry), null))).TrimStart('✓', '+', ' '));
    }

    [Fact]
    public void The_step_says_settings_unchanged_or_why_they_went_up()
    {
        // A sync run only to check reads as one (council wave 5): unchanged says so, a new version says what changed.
        Assert.Equal("Settings unchanged since version 3, so nothing was backed up.", SetupPresenter.BackedUp(Push(created: false) with { Unchanged = true, Version = 3 }));
        Assert.Equal("Backed up this machine's Claude Code setup as version 3: its settings changed since version 2.", SetupPresenter.BackedUp(Push(created: true) with { Version = 3 }));
        Assert.Equal("Backed up this machine's Claude Code setup as version 1.", SetupPresenter.BackedUp(Push(created: true) with { Version = 1 }));
    }

    [Fact]
    public void A_registry_on_another_API_major_fails_the_backup_and_says_why()
    {
        const string why = "This protostar speaks registry API v1, but the registry supports v2. Run `protostar update` to get a newer protostar.";
        var result = Backup(new(null, false, SessionSyncFailure.Incompatible, why, new Uri(Registry), null));

        Assert.False(result.Succeeded);
        Assert.DoesNotContain("too old", Summary(result));
    }

    [Fact]
    public void Sync_json_gives_the_snapshot()
    {
        var json = SyncJson.Object(Backup(new(Push(created: true), true, SessionSyncFailure.None, null, new Uri(Registry), null)), new HarnessCatalog([]));

        var step = Assert.Single(json["steps"]!.AsArray())!;
        Assert.Equal("configuration", step["step"]!.GetValue<string>());
        Assert.Equal("done", step["outcome"]!.GetValue<string>());
        Assert.Equal(7, step["snapshot"]!["version"]!.GetValue<int>());
        Assert.True(step["snapshot"]!["created"]!.GetValue<bool>());
        Assert.False(step["snapshot"]!["unchanged"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Sync_backs_up_the_setup_but_not_with_a_read_only_token()
    {
        var configurations = new FakeConfigurations();
        var steps = new SyncSteps(null!, null!, null!, null!, null!, configurations, SessionOf.None, new ModelSyncState());

        var kept = await steps.SetupBackupAsync(new SyncScope(Registry, Claude, null), CancellationToken.None);
        var readOnly = await steps.SetupBackupAsync(new SyncScope(Registry, Claude, null, PullOnly: true), CancellationToken.None);

        Assert.Equal(SetupOutcome.AlreadyDone, kept.Outcome);
        Assert.Equal((SetupOutcome.Skipped, SetupSkip.ReadOnlyToken), (readOnly.Outcome, readOnly.Skip));
        Assert.Equal(1, configurations.BackedUp);
    }

    private static (SetupOutcome, SetupSkip) Classify(ConfigRun<ConfigPush> run)
    {
        var step = SyncSteps.BackupStep(run);
        return (step.Outcome, step.Skip);
    }

    private static ConfigPush Push(bool created) => new(created, created, 7, 5, [], [], new MachineInfo(Guid.Empty, "laptop", "linux"), []);

    private static SyncResult Backup(ConfigRun<ConfigPush> run) =>
        new(new Uri(Registry), SyncStop.None, null, [SyncSteps.BackupStep(run)]);

    private static string Summary(SyncResult result) => Markup.Remove(string.Join('\n', SyncPresenter.Summary(result)));

    private void WriteSettings(string json)
    {
        Directory.CreateDirectory(Claude);
        File.WriteAllText(Path.Combine(Claude, "settings.json"), json);
    }

    private void WritePlugins(string json)
    {
        Directory.CreateDirectory(Path.Combine(Claude, "plugins"));
        File.WriteAllText(Path.Combine(Claude, "plugins", "installed_plugins.json"), json);
    }

    private ConfigurationService Service(IConfigLedger ledger, IAccessTokenProvider tokens) =>
        new(tokens, null!, null!, null!, new Machine(), new HarnessCatalog([Harness()]), null!, null!, ledger);

    private ClaudeCodeHarness Harness() => new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand(), _root);

    private string Fingerprint() =>
        ConfigurationService.Fingerprint(Harness().ReadConfiguration(new HarnessLocation(Claude, Path.Combine(Claude, "settings.json"), false)));

    private sealed class NoRequests : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An unchanged setup asks the registry nothing.");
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
