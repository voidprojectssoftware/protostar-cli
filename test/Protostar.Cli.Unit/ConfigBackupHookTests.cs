using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Tests for the <c>SessionEnd</c> hook backing up this machine's setup in the background when it changed (cli#212).</summary>
[Collection("ProtostarConfigDir")]
public sealed class ConfigBackupHookTests : IDisposable
{
    private const string Registry = "https://registry.test";

    private readonly string _root = Directory.CreateTempSubdirectory("pstar-config-hook-").FullName;
    private readonly string? _previous = Environment.GetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar);

    public ConfigBackupHookTests() => Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, Path.Combine(_root, "protostar"));

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _previous);
        Directory.Delete(_root, recursive: true);
    }

    private string Claude => Path.Combine(_root, ".claude");

    private string Transcript()
    {
        var path = Path.Combine(_root, "s.jsonl");
        File.WriteAllText(path, "{}\n");
        return $$"""{"session_id":"s","hook_event_name":"SessionEnd","transcript_path":{{System.Text.Json.JsonSerializer.Serialize(path)}}}""";
    }

    private static CaptureService Capture(SessionCaptureTests.FakeBackground background, Protostar.Cli.Configurations.IConfigurationService configuration) =>
        new(new NoSkills(), background, new AgentPushTests.FakeAgentPush(), new FakeClusterChoice(), configuration);

    [Fact]
    public async Task Session_end_starts_a_setup_push_only_when_the_setup_changed()
    {
        var background = new SessionCaptureTests.FakeBackground();

        var changed = await Capture(background, SessionCaptureTests.FakeConfiguration.Of(changed: true)).HandleAsync("SessionEnd", Transcript(), CancellationToken.None);
        var same = await Capture(background, SessionCaptureTests.FakeConfiguration.Of()).HandleAsync("SessionEnd", Transcript(), CancellationToken.None);

        Assert.Equal(1, background.ConfigurationStarted);
        Assert.Equal("protostar capture (SessionEnd): backing up the session and this machine's changed setup in the background.", CapturePresenter.Describe("SessionEnd", changed));
        Assert.Equal("protostar capture (SessionEnd): backing up the session in the background.", CapturePresenter.Describe("SessionEnd", same));
    }

    [Fact]
    public async Task Session_end_without_a_transcript_still_backs_up_a_changed_setup()
    {
        var background = new SessionCaptureTests.FakeBackground();

        var result = await Capture(background, SessionCaptureTests.FakeConfiguration.Of(changed: true)).HandleAsync("SessionEnd", "{}", CancellationToken.None);

        Assert.Equal(CaptureAction.ChangesHandedOff, result.Action);
        Assert.Equal(1, background.ConfigurationStarted);
        Assert.Equal("protostar capture (SessionEnd): backing up this machine's changed setup in the background.", CapturePresenter.Describe("SessionEnd", result));
    }

    [Fact]
    public async Task Stop_never_looks_at_the_setup()
    {
        var configuration = SessionCaptureTests.FakeConfiguration.Of(changed: true);
        var background = new SessionCaptureTests.FakeBackground();

        await Capture(background, configuration).HandleAsync("Stop", Transcript(), CancellationToken.None);

        Assert.Equal(0, ((SessionCaptureTests.FakeConfiguration)(object)configuration).Asked);
        Assert.Equal(0, background.ConfigurationStarted);
    }

    [Fact]
    public async Task A_setup_that_cannot_be_checked_fails_the_capture_quietly()
    {
        var result = await Capture(new SessionCaptureTests.FakeBackground(), SessionCaptureTests.FakeConfiguration.Of(failure: new FormatException("bad url")))
            .HandleAsync("SessionEnd", Transcript(), CancellationToken.None);
        var logged = new List<string>();

        Assert.Equal(0, CapturePresenter.Render("SessionEnd", result, TextWriter.Null, logged.Add, _ => { }));
        Assert.Contains("Could not start the setup backup: bad url", Assert.Single(logged));
    }

    [Fact]
    public void The_background_setup_push_runs_configs_push_from_the_hook()
    {
        var startInfo = BackgroundPush.ConfigurationStartInfo("/opt/protostar", windows: false);

        Assert.Equal(["configs", "push", "--from-hook"], startInfo.ArgumentList);
        Assert.True(startInfo.RedirectStandardOutput);
    }

    [Fact]
    public void The_fingerprint_changes_with_the_setup_and_is_kept_once_backed_up()
    {
        Directory.CreateDirectory(Claude);
        File.WriteAllText(Path.Combine(Claude, "settings.json"), """{"model":"opus"}""");
        var ledger = new ConfigLedger();
        var sut = Service(ledger);
        var registry = new Uri(Registry);

        Assert.True(sut.Changed(Registry, Claude));

        // What a push records once the registry holds the snapshot: the fingerprint of the setup it read.
        ledger.RecordPushed(registry, Claude, Fingerprint(), 1);
        Assert.False(sut.Changed(Registry, Claude));

        File.WriteAllText(Path.Combine(Claude, "settings.json"), """{"model":"sonnet"}""");
        Assert.True(sut.Changed(Registry, Claude));
        Assert.True(sut.Changed("https://other.test", Claude));
    }

    [Fact]
    public void The_push_record_leaves_the_apply_records_alone()
    {
        var ledger = new ConfigLedger();
        var registry = new Uri(Registry);
        var applied = new ConfigLedgerSource("laptop", 3, DateTimeOffset.UnixEpoch, new Dictionary<string, ConfigLedgerEntry> { ["settings/model"] = new("A", "B", true) });
        ledger.Record(registry, Claude, "machine:x", applied);

        ledger.RecordPushed(registry, Claude, "F1", 2);

        Assert.Equal("F1", ledger.Pushed(registry, Claude));
        Assert.Equal(applied.Entries, ledger.Get(registry, Claude, "machine:x")!.Entries);
        Assert.Null(ledger.Get(registry, Claude, "machine:x")!.Fingerprint);

        // configs secrets reads the sources applied into the folder; this machine's own push is not one.
        Assert.Equal(["machine:x"], ledger.InFolder(Claude).Keys.Select(k => k[(k.LastIndexOf('|') + 1)..]));
    }

    [Fact]
    public void A_read_only_token_is_neither_logged_nor_recorded()
    {
        var logged = new List<string>();
        var records = new List<CaptureRecord>();

        CapturePresenter.RenderBackgroundConfigPush(Failed(SessionSyncFailure.ReadOnlyToken), Catalog(), TextWriter.Null, logged.Add, records.Add);

        Assert.Empty(logged);
        Assert.Empty(records);
    }

    [Fact]
    public void An_unreachable_registry_is_logged_and_recorded() =>
        AssertLoggedAndRecorded(SessionSyncFailure.RegistryUnreachable, CaptureFailure.RegistryUnreachable, "Could not reach the registry");

    [Fact]
    public void A_registry_without_snapshots_is_logged_and_recorded() =>
        AssertLoggedAndRecorded(SessionSyncFailure.Incompatible, CaptureFailure.Incompatible, "too old");

    private static void AssertLoggedAndRecorded(SessionSyncFailure failure, CaptureFailure reason, string said)
    {
        var logged = new List<string>();
        var records = new List<CaptureRecord>();

        var exit = CapturePresenter.RenderBackgroundConfigPush(Failed(failure, "This registry is too old for backing up harness setups."), Catalog(), TextWriter.Null, logged.Add, records.Add);

        Assert.Equal(0, exit);
        Assert.Contains($"protostar configs push (background): setup not backed up: ", Assert.Single(logged));
        Assert.Contains(said, logged[0]);
        var record = Assert.Single(records);
        Assert.Equal((CaptureKind.Configuration, false, reason), (record.Kind, record.Ok, record.Reason));
    }

    [Fact]
    public void A_secret_refusal_names_the_entries_and_is_recorded_as_refused()
    {
        var logged = new List<string>();
        var records = new List<CaptureRecord>();
        var refusal = new ConfigRefusal(ConfigRefusal.Secret, "Refused.", [new RefusedSecret("settings/apiKeyHelper", "github-token")]);

        CapturePresenter.RenderBackgroundConfigPush(new ConfigRun<ConfigPush>(default, false, SessionSyncFailure.None, null, new Uri(Registry), refusal), Catalog(),
            TextWriter.Null, logged.Add, records.Add);

        Assert.EndsWith(
            "setup not backed up: the registry found values it never stores, in settings/apiKeyHelper (github-token). " +
            "Move each into an environment variable the setting or script reads, or run `protostar update`.", Assert.Single(logged));
        Assert.Equal(CaptureFailure.Refused, Assert.Single(records).Reason);
    }

    [Fact]
    public void A_backup_is_recorded_and_not_logged()
    {
        var logged = new List<string>();
        var records = new List<CaptureRecord>();
        var push = new ConfigPush(true, true, 4, 7, [], [], new MachineInfo(Guid.NewGuid(), "laptop", "linux"), []);
        var output = new StringWriter();

        CapturePresenter.RenderBackgroundConfigPush(new ConfigRun<ConfigPush>(push, true, SessionSyncFailure.None, null, new Uri(Registry), null), Catalog(), output, logged.Add, records.Add);

        Assert.Empty(logged);
        Assert.Equal("protostar configs push (background): backed up this machine's setup as version 4.", output.ToString().Trim());
        Assert.Equal((CaptureKind.Configuration, true, 7), (records[0].Kind, records[0].Ok, records[0].Items));
    }

    private static ConfigRun<ConfigPush> Failed(SessionSyncFailure failure, string? detail = null) =>
        new(default, false, failure, detail, new Uri(Registry), null);

    private static IHarnessCatalog Catalog() => new HarnessCatalog([]);

    [Fact]
    public void The_ledger_names_the_newest_apply_into_the_folder_from_the_registry_and_never_this_machines_push()
    {
        // cli#329: status's Setup row reads this, with no registry asked.
        var ledger = new ConfigLedger();
        var registry = new Uri(Registry);
        var at = DateTimeOffset.Parse("2026-12-14T10:00:00Z");
        ConfigLedgerSource Applied(string name, DateTimeOffset when) => new(name, 1, when, new Dictionary<string, ConfigLedgerEntry>());

        Assert.Null(ledger.LastApplied(registry, Claude));

        ledger.Record(registry, Claude, $"machine:{Guid.NewGuid():D}", Applied("old-laptop", at));
        ledger.Record(registry, Claude, $"configuration:{Guid.NewGuid():D}", Applied("desk", at.AddMinutes(-5)));
        ledger.Record(new Uri("https://other.test"), Claude, $"machine:{Guid.NewGuid():D}", Applied("elsewhere", at.AddMinutes(10)));
        ledger.Record(registry, Path.Combine(_root, "other-claude"), $"machine:{Guid.NewGuid():D}", Applied("other-folder", at.AddMinutes(10)));
        ledger.RecordPushed(registry, Claude, "fingerprint", 3);

        Assert.Equal(new ConfigApplied("old-laptop", "machine", at), ledger.LastApplied(registry, Claude));

        ledger.Record(registry, Claude, $"configuration:{Guid.NewGuid():D}", Applied("studio", at.AddMinutes(1)));

        Assert.Equal(new ConfigApplied("studio", "configuration", at.AddMinutes(1)), ledger.LastApplied(registry, Claude));
    }

    private ConfigurationService Service(IConfigLedger ledger) =>
        new(null!, null!, null!, null!, null!, new HarnessCatalog([Harness()]),
            null!, null!, ledger);

    private ClaudeCodeHarness Harness() => new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand(), _root);

    private string Fingerprint() =>
        ConfigurationService.Fingerprint(Harness().ReadConfiguration(new HarnessLocation(Claude, Path.Combine(Claude, "settings.json"), false)));

    private sealed class NoSkills : Protostar.Cli.Skills.ISkillPushService
    {
        public Task<Protostar.Cli.Skills.SkillPushRunResult> PushAsync(Protostar.Cli.Skills.SkillPushRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
