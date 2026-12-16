using Protostar.Cli.Agents;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;
using Protostar.Cli.Sync;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>What <c>sync</c> and <c>setup</c> count as new from another machine before they pull it (cli#307).</summary>
public sealed class NewItemFinderTests
{
    private static readonly Uri Registry = new("https://registry.test");
    private static readonly IHarness Harness = new NoHarness();

    private readonly SkillPushServiceTests.FakeLedger _skillLedger = new();
    private readonly AgentPushTests.FakeAgentLedger _agentLedger = new();
    private readonly FakeCompare _compare = new();
    private readonly FakeDeclines _declines = new();

    private NewItemFinder Finder() => new(_compare, _compare, _skillLedger, _agentLedger, new SkillPushServiceTests.FakeMachine(), _declines);

    private static RegistryProvenance From(Guid machine, string name) => new(machine, name, null, null, null, null, null, null, null);

    [Fact]
    public async Task A_first_sync_finds_nothing_new_so_nothing_is_asked()
    {
        _compare.Skills.Add(NotInstalled("sofia-sql-style", From(Guid.NewGuid(), "council-5")));

        Assert.Empty(await Finder().FindAsync(new SyncScope(Registry.ToString(), "/harness", null), CancellationToken.None));
        Assert.Equal(0, _compare.Calls);
    }

    [Fact]
    public async Task A_later_sync_finds_what_another_machine_added_and_names_the_machine()
    {
        _skillLedger.Record(Registry, "/harness/skills/greet", new SkillLedgerEntry("hash", 1, "greet"));
        _compare.Skills.Add(NotInstalled("sofia-sql-style", From(Guid.NewGuid(), "council-5")));
        _compare.Skills.Add(NotInstalled("mine", From(SkillPushServiceTests.FakeMachine.Id, "test")));
        _compare.Skills.Add(NotInstalled("greet", From(Guid.NewGuid(), "council-5")));
        _compare.Skills.Add(new SkillComparison(Harness, "installed", SkillSyncState.UpToDate, Remote("installed", null), "/harness/skills/installed", 1));
        _compare.Agents.Add(new AgentComparison(Harness, "sofia-sql-reviewer", AgentSyncState.NotInstalled,
            new RegistryAgent("sofia-sql-reviewer", 1, "h", null, null, 1, Provenance: From(Guid.NewGuid(), "council-5")), null, null));

        var found = await Finder().FindAsync(new SyncScope(Registry.ToString(), "/harness", null), CancellationToken.None);

        Assert.Equal(
            [new NewItem(ClusterItemKind.Skill, "sofia-sql-style", null, null, "council-5", 1), new NewItem(ClusterItemKind.Agent, "sofia-sql-reviewer", null, null, "council-5", 1)],
            found.OrderBy(i => i.Kind));
    }

    // cli#316: a no is remembered for the version declined; a later version, or installing it, ends it.

    [Fact]
    public async Task The_version_declined_before_is_left_out_again_without_being_new()
    {
        _skillLedger.Record(Registry, "/harness/skills/greet", new SkillLedgerEntry("hash", 1, "greet"));
        _compare.Skills.Add(NotInstalled("py-style", From(Guid.NewGuid(), "old-laptop"), version: 3));
        _declines.Items.Add(new DeclinedItem(ClusterItemKind.Skill, "py-style", null, 3));

        var item = Assert.Single(await Finder().FindAsync(new SyncScope(Registry.ToString(), "/harness", null), CancellationToken.None));

        Assert.Equal(("py-style", 3, true, true), (item.Name, item.Version, item.Declined, item.DeclinedBefore));
    }

    [Fact]
    public async Task A_later_version_of_a_declined_item_is_new_again()
    {
        _skillLedger.Record(Registry, "/harness/skills/greet", new SkillLedgerEntry("hash", 1, "greet"));
        _compare.Skills.Add(NotInstalled("py-style", From(Guid.NewGuid(), "old-laptop"), version: 4));
        _declines.Items.Add(new DeclinedItem(ClusterItemKind.Skill, "py-style", null, 3));

        var item = Assert.Single(await Finder().FindAsync(new SyncScope(Registry.ToString(), "/harness", null), CancellationToken.None));

        Assert.Equal(("py-style", 4, false, false), (item.Name, item.Version, item.Declined, item.DeclinedBefore));
    }

    [Fact]
    public async Task A_declined_item_installed_since_by_its_own_pull_is_forgotten()
    {
        _skillLedger.Record(Registry, "/harness/skills/py-style", new SkillLedgerEntry("hash", 3, "py-style"));
        _declines.Items.Add(new DeclinedItem(ClusterItemKind.Skill, "py-style", null, 3));
        _declines.Items.Add(new DeclinedItem(ClusterItemKind.Agent, "py-style", null, 3));

        Assert.Empty(await Finder().FindAsync(new SyncScope(Registry.ToString(), "/harness", null), CancellationToken.None));

        Assert.Equal([ClusterItemKind.Agent], _declines.Items.Select(d => d.Kind));
    }

    [Fact]
    public void Declining_records_each_item_with_its_version()
    {
        Finder().Decline(new SyncScope(Registry.ToString(), "/harness", null),
            [new NewItem(ClusterItemKind.Agent, "sql-reviewer", null, null, "old-laptop", 2)]);

        var record = Assert.Single(_declines.Items);
        Assert.Equal((ClusterItemKind.Agent, "sql-reviewer", 2), (record.Kind, record.Name, record.Version));
        Assert.NotNull(record.DeclinedAt);
    }

    private static SkillComparison NotInstalled(string name, RegistryProvenance provenance, int version = 1) =>
        new(Harness, name, SkillSyncState.NotInstalled, Remote(name, provenance, version), null, null);

    private static RegistrySkill Remote(string name, RegistryProvenance? provenance, int version = 1) =>
        new(name, null, version, "h", DateTimeOffset.UtcNow, Provenance: provenance);

    private sealed class FakeDeclines : IDeclineLedger
    {
        public List<DeclinedItem> Items { get; } = [];

        public IReadOnlyList<DeclinedItem> Entries(Uri registry) => [.. Items];

        public void Record(Uri registry, IEnumerable<DeclinedItem> items)
        {
            foreach (var item in items)
            {
                Items.RemoveAll(d => DeclineLedger.Same(d, item));
                Items.Add(item);
            }
        }

        public void Forget(Uri registry, IEnumerable<DeclinedItem> items)
        {
            foreach (var item in items)
                Items.RemoveAll(d => DeclineLedger.Same(d, item));
        }
    }

    private sealed class NoHarness : IHarness
    {
        public string Id => "fake";
        public string DisplayName => "Fake";

        public bool TryLocate(string? rootOverride, out HarnessLocation location)
        {
            location = new HarnessLocation("/harness", "/harness/settings.json");
            return true;
        }
    }

    // Both comparisons, as `skills list` and `agents list` make them.
    private sealed class FakeCompare : ISkillPullService, IAgentPullService
    {
        public List<SkillComparison> Skills { get; } = [];
        public List<AgentComparison> Agents { get; } = [];
        public int Calls { get; private set; }

        public Task<SkillRemoteResult> CompareAsync(SkillRemoteRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new SkillRemoteResult(SkillPullRunFailure.None, null, Registry, Skills));
        }

        public Task<AgentRemoteResult> CompareAsync(AgentRemoteRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new AgentRemoteResult(AgentPullRunFailure.None, null, Registry, Agents));
        }

        public Task<SkillPullRunResult> PullAsync(SkillPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SkillPullRunResult> DismissAsync(SkillPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AgentPullRunResult> PullAsync(AgentPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AgentPullRunResult> DismissAsync(AgentPullRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
