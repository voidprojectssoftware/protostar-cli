using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The checkout a pull records for a memory folder, and when it still counts (cli#180).</summary>
public sealed class MemoryCheckoutTests
{
    private static ProjectFacts Git(string main, string? root, params string[] remotes) =>
        new(main, main, true, root is null, root, root is null ? [] : [root], "main", [.. remotes.Select((u, i) => new GitRemote("r" + i, u))], main, main, "");

    [Fact]
    public void The_same_repo_in_the_same_place_still_counts()
    {
        var recorded = MemoryCheckout.Of(Git("/src/a", "c1", "https://x/a.git"))!;

        Assert.True(recorded.IsStill(Git("/src/a", "c1", "https://other/a.git")));
        Assert.False(recorded.IsStill(Git("/src/a", "c2", "https://x/a.git")));
        Assert.False(recorded.IsStill(Git("/src/b", "c1", "https://x/a.git")));
        Assert.False(recorded.IsStill(ProjectFacts.NotGit("/src/a", "/src/a")));
    }

    [Fact]
    public void Without_a_root_commit_the_remotes_decide_and_with_neither_nothing_counts()
    {
        var shallow = MemoryCheckout.Of(Git("/src/a", null, "https://y/a.git", "https://x/a.git"))!;

        Assert.True(shallow.IsStill(Git("/src/a", null, "https://x/a.git", "https://y/a.git")));
        Assert.False(shallow.IsStill(Git("/src/a", null, "https://x/b.git")));
        Assert.False(MemoryCheckout.Of(Git("/src/a", null))!.IsStill(Git("/src/a", null)));
        Assert.Null(MemoryCheckout.Of(ProjectFacts.NotGit("/src/a", "/src/a")));
    }

    [Fact]
    public void A_shallow_checkout_recorded_with_a_remote_password_still_counts_once_the_password_is_dropped()
    {
        // A ledger written before protostar-registry#312 kept remotes as git had them.
        var recorded = new MemoryCheckout("/src/a", null, ["git@x:a.git", "https://alice:tok@y/a.git"]);

        Assert.True(recorded.IsStill(Git("/src/a", null, "https://alice:tok@y/a.git", "git@x:a.git")));
        Assert.False(recorded.IsStill(Git("/src/a", null, "https://y/b.git", "git@x:a.git")));
    }
}

/// <summary>The memory ledger on disk, redirected to a temp config dir.</summary>
[Collection("ProtostarConfigDir")]
public sealed class MemoryLedgerFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pstar-memledger-").FullName;
    private readonly string? _previous = Environment.GetEnvironmentVariable("PROTOSTAR_CONFIG_DIR");
    private readonly Uri _registry = new("https://a.test");

    public MemoryLedgerFileTests() => Environment.SetEnvironmentVariable("PROTOSTAR_CONFIG_DIR", _dir);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PROTOSTAR_CONFIG_DIR", _previous);
        Directory.Delete(_dir, recursive: true);
    }

    private static Dictionary<string, MemoryLedgerEntry> Entries(int version) =>
        new() { ["MEMORY.md"] = new MemoryLedgerEntry("abc", 3, DateTimeOffset.UnixEpoch, version, DateTimeOffset.UnixEpoch) };

    [Fact]
    public void A_push_keeps_the_checkout_a_pull_recorded()
    {
        var ledger = new MemoryLedger();
        var checkout = new MemoryCheckout("/src/a", "c1", ["https://x/a.git"]);
        ledger.Save(_registry, "/mem/a", Entries(1), checkout);

        ledger.Save(_registry, "/mem/a", Entries(2));

        Assert.Equal(checkout with { Remotes = [] }, new MemoryLedger().Checkout(_registry, "/mem/a")! with { Remotes = [] });
        Assert.Equal(["https://x/a.git"], new MemoryLedger().Checkout(_registry, "/mem/a")!.Remotes);
        Assert.Equal(2, new MemoryLedger().Get(_registry, "/mem/a")["MEMORY.md"].Version);
    }

    [Fact]
    public void A_file_written_by_0_5_0_reads_with_its_entries_and_no_checkout()
    {
        var ledger = new MemoryLedger();
        ledger.Save(_registry, "/mem/a", Entries(4));
        var file = Directory.GetFiles(Path.Combine(_dir, "memory"), "*.json", SearchOption.AllDirectories).Single();
        // As 0.5.0 wrote it: the folder and its files, nothing else.
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new { Folder = "/mem/a", Files = Entries(4) }));

        Assert.Null(ledger.Checkout(_registry, "/mem/a"));
        Assert.Equal(4, ledger.Get(_registry, "/mem/a")["MEMORY.md"].Version);
    }
}
