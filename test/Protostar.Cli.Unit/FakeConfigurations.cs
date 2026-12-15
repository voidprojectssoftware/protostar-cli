using System.Text.Json.Nodes;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Unit;

/// <summary>The configuration service as a cluster's sync uses it: a pull plan of the entries set here, and a record of what was applied.</summary>
internal sealed class FakeConfigurations : IConfigurationService
{
    private static readonly Uri Registry = new("https://registry.test");

    /// <summary>The entries a pull of any configuration would plan, as <c>(key, step, tied to its machine)</c>.</summary>
    public List<(string Key, ApplyStep Step, bool Tied)> Entries { get; } = [];

    /// <summary>The refusal a plan answers with instead.</summary>
    public ConfigRefusal? Refusal { get; set; }

    /// <summary>The configurations planned, by name, in order.</summary>
    public List<string> Planned { get; } = [];

    /// <summary>What each apply was asked to write: the keys, and whether entries tied to the machine were included.</summary>
    public List<(string[] Keys, bool Flagged, bool Force)> Applied { get; } = [];

    public Task<ConfigRun<PullPlan>> PlanPullAsync(string? registry, string? harnessHome, ConfigSide source, CancellationToken cancellationToken)
    {
        var name = source.Name ?? source.Machine!;
        Planned.Add(name);
        if (Refusal is not null)
            return Task.FromResult(new ConfigRun<PullPlan>(null, false, SessionSyncFailure.None, null, Registry, Refusal));

        var items = Entries.Select(e => new ApplyItem(
            e.Key, "setting", e.Step, null, new JsonObject(), null, e.Tied ? ["a path outside home"] : [], [], null,
            e.Step is ApplyStep.KeptHere or ApplyStep.NotWritten ? null : new ConfigurationWrite(e.Key, "setting", JsonValue.Create(1)))).ToList();
        var plan = new PullPlan(
            new PullSource(name, "configuration", $"configuration:{Guid.Empty:D}", $"protostar configs pull {name} --force"),
            3, new ConfigDiffSide(Guid.Empty, "this", "linux", null), items, [], Equal: 2)
        {
            Registry = Registry,
            Location = new HarnessLocation("/home/x/.claude", "/home/x/.claude/settings.json"),
            Home = "/home/x",
            Harness = null!,
            SourceEntries = new Dictionary<string, JsonObject>(),
            HereEntries = new Dictionary<string, JsonObject>(),
        };
        return Task.FromResult(new ConfigRun<PullPlan>(plan, true, SessionSyncFailure.None, null, Registry, null));
    }

    /// <summary>What writing an entry does, by key; <c>null</c> (or a <c>null</c> answer) writes it.</summary>
    public Func<string, ConfigurationWriteOutcome?>? Outcome { get; set; }

    public ConfigPulled ApplyPull(PullPlan plan, bool force, bool flagged)
    {
        var chosen = plan.Chosen(force, flagged);
        Applied.Add(([.. chosen.Select(i => i.Key)], flagged, force));
        return new ConfigPulled(plan, [.. chosen.Select(i => Outcome?.Invoke(i.Key) ?? new ConfigurationWriteOutcome(i.Key, true, [], null))], true, force, flagged);
    }

    public Task<ConfigRun<ConfigListing>> OtherSetupsAsync(string? registry, CancellationToken cancellationToken) => throw new NotSupportedException();

    public bool Changed(string? registry, string? harnessHome) => throw new NotSupportedException();

    public Task<ConfigRun<ConfigPush>> PushAsync(string? registry, string? harnessHome, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>How many times sync backed up this machine's setup, and with which cluster filter it was never given.</summary>
    public int BackedUp { get; private set; }

    /// <summary>What the next backup answers; unchanged since version 2 by default, so nothing was sent.</summary>
    public ConfigRun<ConfigPush>? Backup { get; set; }

    public Task<ConfigRun<ConfigPush>> BackUpAsync(string? registry, string? harnessHome, CancellationToken cancellationToken)
    {
        BackedUp++;
        return Task.FromResult(Backup ?? new ConfigRun<ConfigPush>(
            new ConfigPush(false, false, 2, 5, [], [], new MachineInfo(Guid.Empty, "this", "linux"), []) { Unchanged = true }, true, SessionSyncFailure.None, null, Registry, null));
    }

    public Task<ConfigRun<IReadOnlyList<RemoteSnapshot>>> ListAsync(string? registry, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ConfigRun<SnapshotContent>> ShowAsync(string? registry, string machine, int? version, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ConfigRun<RemoteSnapshot>> FindAsync(string? registry, string machine, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ConfigRun<ConfigDiff>> DiffAsync(string? registry, string? harnessHome, IReadOnlyList<ConfigSide> sides, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public SecretsFound? FindSecrets(string? harnessHome) => throw new NotSupportedException();

    public SecretsWritten WriteSecrets(SecretsFound found, IReadOnlyDictionary<string, string> values) => throw new NotSupportedException();

    public Task<ConfigRun<bool>> DeleteAsync(string? registry, Guid machineId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ConfigRun<ConfigListing>> ListAllAsync(string? registry, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ConfigRun<ConfigurationContent>> ShowConfigurationAsync(string? registry, string name, int? version, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ConfigRun<RemoteConfiguration>> FindConfigurationAsync(string? registry, string name, CancellationToken cancellationToken, bool write = false) =>
        throw new NotSupportedException();

    public Task<ConfigRun<ConfigSaved>> CreateAsync(string? registry, string name, string? fromMachine, byte[]? document, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ConfigRun<ConfigurationDraft>> StartEditAsync(string? registry, string name, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ConfigRun<ConfigSaved>> FinishEditAsync(string? registry, ConfigurationDraft draft, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ConfigRun<bool>> RenameAsync(string? registry, string name, string newName, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ConfigRun<bool>> DeleteConfigurationAsync(string? registry, string name, CancellationToken cancellationToken) => throw new NotSupportedException();
}
