using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Memory;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="EncodedDirectorySearch"/>, over a temp tree and an injected Windows-shaped one.</summary>
public sealed class EncodedDirectorySearchTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pstar-search-").FullName;
    private readonly ClaudeCodeHarness _harness = new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand());

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows() && Directory.Exists(Path.Combine(_root, "x", "my")))
            File.SetUnixFileMode(Path.Combine(_root, "x", "my"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_root, recursive: true);
    }

    private string Make(params string[] parts)
    {
        var directory = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private readonly List<string> _listed = [];

    private EncodedDirectoryMatches Find(string name, int max = EncodedDirectorySearch.MaxListed) =>
        new EncodedDirectorySearch([_root], d => { _listed.Add(d); return Directory.EnumerateDirectories(d); }, max).Find(name, _harness.ProjectFolderName);

    [Fact]
    public void The_one_directory_whose_name_encodes_to_the_folder_is_found_and_no_directory_that_cannot_match_is_listed()
    {
        var repo = Make("x", "my-repo");
        Make("x", "other", "deep");
        Make("y");

        var result = Find(_harness.ProjectFolderName(repo));

        Assert.Equal(repo, result.Only);
        Assert.Equal([_root, Path.Combine(_root, "x")], _listed);
    }

    [Fact]
    public void Two_directories_that_encode_to_the_same_name_are_both_found_and_neither_is_the_only_one()
    {
        var dashed = Make("x", "my-repo");
        var nested = Make("x", "my", "repo");

        var result = Find(_harness.ProjectFolderName(dashed));

        Assert.Equal([dashed, nested], result.Directories.Order(StringComparer.Ordinal));
        Assert.Null(result.Only);
        Assert.False(result.Exhausted);
    }

    [Fact]
    public void A_name_nothing_on_disk_encodes_to_finds_nothing()
    {
        Make("x", "my-repo");

        var result = Find(_harness.ProjectFolderName(Path.Combine(_root, "x", "gone")));

        Assert.Empty(result.Directories);
        Assert.Null(result.Only);
    }

    [Fact]
    public void Case_is_the_directorys_own_and_compared_exactly()
    {
        var repo = Make("Zoe");

        Assert.Equal(repo, Find(_harness.ProjectFolderName(repo)).Only);
        // The lower-case name finds nothing even where the file system would open "zoe": the listing says "Zoe".
        Assert.Empty(Find(_harness.ProjectFolderName(Path.Combine(_root, "zoe"))).Directories);
    }

    [Fact]
    public void A_hidden_directory_is_found_through_its_doubled_separator()
    {
        var repo = Make(".config", "tool");

        Assert.Equal(repo, Find(_harness.ProjectFolderName(repo)).Only);
    }

    [Fact]
    public void A_directory_that_refuses_its_listing_is_passed_over_and_the_rest_still_searched()
    {
        var repo = Make("x", "my-repo");
        var locked = Make("x", "my");
        var search = new EncodedDirectorySearch(
            [_root], d => d == locked ? throw new UnauthorizedAccessException() : Directory.EnumerateDirectories(d));

        Assert.Equal(repo, search.Find(_harness.ProjectFolderName(repo), _harness.ProjectFolderName).Only);
    }

    [Fact]
    public void A_directory_the_file_system_will_not_list_is_passed_over()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
            return; // Unix permissions only, and root reads anything.
        var repo = Make("x", "my-repo");
        Make("x", "my", "repo");
        File.SetUnixFileMode(Path.Combine(_root, "x", "my"), UnixFileMode.None);

        Assert.Equal(repo, Find(_harness.ProjectFolderName(repo)).Only);
    }

    [Fact]
    public void A_search_stops_at_its_limit_and_says_so_rather_than_answering()
    {
        var repo = Make("a", "b", "c", "repo");

        var result = Find(_harness.ProjectFolderName(repo), max: 2);

        Assert.True(result.Exhausted);
        Assert.Null(result.Only);
        Assert.Equal(2, _listed.Count);
        Assert.Equal(repo, Find(_harness.ProjectFolderName(repo), max: 4).Only);
    }

    // Windows paths cannot be made on Linux, so the tree is injected: what Directory.EnumerateDirectories would list there.
    private static readonly Dictionary<string, string[]> WindowsTree = new()
    {
        [@"C:\"] = [@"C:\Users", @"C:\Windows"],
        [@"C:\Users"] = [@"C:\Users\Blake", @"C:\Users\Public"],
        [@"C:\Users\Blake"] = [@"C:\Users\Blake\Application Data", @"C:\Users\Blake\source"],
        [@"C:\Users\Blake\source"] = [@"C:\Users\Blake\source\repos"],
        [@"C:\Users\Blake\source\repos"] = [@"C:\Users\Blake\source\repos\zoe", @"C:\Users\Blake\source\repos\book-scan"],
        [@"D:\"] = [@"D:\Users"],
    };

    [Fact]
    public void A_windows_name_is_searched_from_its_drive_root_and_no_other()
    {
        var listed = new List<string>();
        var search = new EncodedDirectorySearch([@"C:\", @"D:\"], d =>
        {
            listed.Add(d);
            return d.EndsWith("Application Data", StringComparison.Ordinal) ? throw new UnauthorizedAccessException() : WindowsTree.GetValueOrDefault(d, []);
        });

        Assert.Equal("C--Users-Blake-source-repos-zoe", _harness.ProjectFolderName(@"C:\Users\Blake\source\repos\zoe"));
        Assert.Equal(@"C:\Users\Blake\source\repos\zoe", search.Find("C--Users-Blake-source-repos-zoe", _harness.ProjectFolderName).Only);
        Assert.Equal(@"C:\Users\Blake\source\repos\book-scan", search.Find("C--Users-Blake-source-repos-book-scan", _harness.ProjectFolderName).Only);
        Assert.DoesNotContain(listed, d => d.StartsWith('D') || d.Contains("Windows", StringComparison.Ordinal) || d.Contains("Public", StringComparison.Ordinal));
    }

    [Fact]
    public void A_unix_root_encodes_to_a_single_separator()
    {
        var tree = new Dictionary<string, string[]> { ["/"] = ["/tmp", "/usr"], ["/tmp"] = ["/tmp/x"], ["/tmp/x"] = ["/tmp/x/my-repo"] };
        var search = new EncodedDirectorySearch(["/"], d => tree.GetValueOrDefault(d, []));

        Assert.Equal("/tmp/x/my-repo", search.Find("-tmp-x-my-repo", _harness.ProjectFolderName).Only);
    }
}
