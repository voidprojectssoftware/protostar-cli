using Protostar.Cli.Memory;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Protostar.Cli.Status;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>How <c>protostar status</c> places each item here against the registry, and the command it gives (cli#348).</summary>
public sealed class RegistryStandingTests
{
    private static readonly Guid Here = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    [Theory]
    [InlineData("UpToDate", "InStep")]
    [InlineData("LocalChanges", "Ahead")]
    [InlineData("LocalOnly", "Ahead")]
    [InlineData("NotInstalled", "Behind")]
    [InlineData("UpdateAvailable", "Behind")]
    [InlineData("ChangedBoth", "Decision")]
    [InlineData("RemovedInRegistry", "Decision")]
    [InlineData("Conflict", "Decision")]
    public void A_skill_is_in_step_ahead_behind_or_a_decision(string state, string place) =>
        Assert.Equal(Enum.Parse<ItemPlace>(place), RegistryStanding.Place(Enum.Parse<SkillSyncState>(state)));

    [Fact]
    public void Another_projects_skill_does_not_count() =>
        Assert.Null(RegistryStanding.Place(SkillSyncState.OtherProject));

    [Theory]
    [InlineData(0, 0, 0, 0, null)]
    [InlineData(3, 0, 0, 0, null)]
    [InlineData(3, 1, 0, 0, "protostar skills push")]
    [InlineData(3, 0, 2, 0, "protostar skills pull")]
    [InlineData(3, 1, 2, 0, "protostar sync")]
    [InlineData(3, 1, 2, 1, "protostar skills list")]
    public void Each_line_has_the_one_command_that_levels_it(int inStep, int ahead, int behind, int decisions, string? fix) =>
        Assert.Equal(fix, new KindStanding(StandingKind.Skills, inStep, ahead, behind, decisions).Fix);

    [Fact]
    public void Settings_ahead_are_pushed_and_a_kind_not_asked_has_no_command()
    {
        Assert.Equal("protostar configs push", new KindStanding(StandingKind.Settings, 0, 1, 0, 0).Fix);
        Assert.Null(new KindStanding(StandingKind.Agents, 0, 0, 0, 0, "Could not reach the registry.").Fix);
    }

    [Fact]
    public void Memory_compares_this_machines_version_with_the_newest_and_counts_what_is_only_in_the_registry()
    {
        var project = new MemoryListedProject(Guid.NewGuid(), "acme-web",
        [
            File("MEMORY.md", latest: 3, Mine(3, MemoryLocalState.BackedUp)),
            File("ports.md", latest: 4, Mine(2, MemoryLocalState.BackedUp)),
            File("notes.md", latest: 2, Mine(2, MemoryLocalState.Changed)),
            File("deploy.md", latest: 5, Mine(2, MemoryLocalState.Changed)),
            File("new.md", latest: null, Mine(null, MemoryLocalState.New)),
            File("from-laptop.md", latest: 1, Theirs(1)),
            File("big.md", latest: null, Mine(null, MemoryLocalState.TooLarge)),
        ]);
        var elsewhere = new MemoryListedProject(Guid.NewGuid(), "not-here", [File("x.md", latest: 1, Theirs(1))]);

        var standing = RegistryStanding.Of(StandingKind.Memory, RegistryStanding.Places(
            new MemoryListResult(SessionSyncFailure.None, null, new Uri("https://registry.test"), [project, elsewhere], [])));

        Assert.Equal(new KindStanding(StandingKind.Memory, InStep: 1, Ahead: 2, Behind: 2, Decisions: 1), standing);
    }

    private static MemoryListedFile File(string path, int? latest, params MemoryCopy[] copies) =>
        new(path, latest, null, copies) { Latest = latest };

    private static MemoryCopy Mine(int? version, MemoryLocalState state) => new(Here, "this", "/work/acme-web", version, null, true, state);

    private static MemoryCopy Theirs(int version) => new(Other, "laptop", "/home/l/acme-web", version, null, false, null);
}
