using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sync;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The file in which a machine remembers the new items it declined (cli#316).</summary>
/// <remarks>In the config-dir collection because the ledger lives in a throwaway config folder this points at.</remarks>
[Collection("ProtostarConfigDir")]
public sealed class DeclineLedgerTests : IDisposable
{
    private static readonly Uri Registry = new("https://registry.test");
    private static readonly Uri Other = new("https://other.test");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "protostar-declined-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previous = Environment.GetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar);

    public DeclineLedgerTests() => Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _dir);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _previous);
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private string FilePath => Path.Combine(_dir, "declined.json");

    [Fact]
    public void A_machine_with_no_record_has_declined_nothing()
    {
        Assert.Empty(new DeclineLedger().Entries(Registry));
    }

    [Fact]
    public void Declines_are_kept_per_registry_and_a_new_one_replaces_the_old_version()
    {
        var ledger = new DeclineLedger();
        var at = DateTimeOffset.Parse("2026-12-15T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var project = Guid.NewGuid();

        ledger.Record(Registry, [new DeclinedItem(ClusterItemKind.Skill, "py-style", null, 1, at), new DeclinedItem(ClusterItemKind.Agent, "sql-reviewer", project, 2, at)]);
        ledger.Record(Registry, [new DeclinedItem(ClusterItemKind.Skill, "py-style", null, 3, at)]);

        Assert.Equal(
            [new DeclinedItem(ClusterItemKind.Agent, "sql-reviewer", project, 2, at), new DeclinedItem(ClusterItemKind.Skill, "py-style", null, 3, at)],
            new DeclineLedger().Entries(Registry));
        Assert.Empty(ledger.Entries(Other));
        Assert.Contains("\"kind\": \"skill\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void Forgetting_drops_the_item_whatever_its_version()
    {
        var ledger = new DeclineLedger();
        ledger.Record(Registry, [new DeclinedItem(ClusterItemKind.Skill, "py-style", null, 3), new DeclinedItem(ClusterItemKind.Agent, "py-style", null, 3)]);

        ledger.Forget(Registry, [new DeclinedItem(ClusterItemKind.Skill, "py-style", null, 1)]);

        Assert.Equal([ClusterItemKind.Agent], ledger.Entries(Registry).Select(d => d.Kind));
    }

    [Fact]
    public void A_record_without_the_newer_fields_reads_fine_and_a_corrupt_file_reads_as_nothing_declined()
    {
        Directory.CreateDirectory(_dir);
        var key = RegistryEndpoint.CredentialKey(Registry);
        File.WriteAllText(FilePath, $$"""{"{{key}}":[{"kind":"skill","name":"py-style","version":1},{"kind":"project","name":"x","version":1},{"kind":"agent","version":1}]}""");

        var item = Assert.Single(new DeclineLedger().Entries(Registry));
        Assert.Equal(new DeclinedItem(ClusterItemKind.Skill, "py-style", null, 1), item);

        File.WriteAllText(FilePath, "{ not json");
        Assert.Empty(new DeclineLedger().Entries(Registry));
    }
}
