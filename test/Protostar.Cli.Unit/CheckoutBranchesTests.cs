using System.Diagnostics;
using Protostar.Cli.Projects;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="CheckoutBranches"/>, against real git repos built in a temp folder.</summary>
/// <remarks>The cases are cli#78's: origin/HEAD, then exactly one of main and master, a detached HEAD, worktrees, no git.</remarks>
public sealed class CheckoutBranchesTests : IDisposable
{
    private readonly string _root = Path.GetFullPath(Directory.CreateTempSubdirectory("pstar-branches-").FullName);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private static void Git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["GIT_AUTHOR_NAME"] = start.Environment["GIT_COMMITTER_NAME"] = "Test";
        start.Environment["GIT_AUTHOR_EMAIL"] = start.Environment["GIT_COMMITTER_EMAIL"] = "test@example.invalid";
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)} failed: {error}");
    }

    private string Repo(string name, string branch = "main")
    {
        var repo = Path.Combine(_root, name);
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q", "-b", branch);
        File.WriteAllText(Path.Combine(repo, "a.txt"), "a");
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "root");
        return repo;
    }

    // A clone of a bare origin whose HEAD is `head`, so the clone has refs/remotes/origin/HEAD.
    private string Clone(string head)
    {
        var source = Repo("source", head);
        var bare = Path.Combine(_root, "origin.git");
        Git(_root, "clone", "-q", "--bare", source, bare);
        var clone = Path.Combine(_root, "clone");
        Git(_root, "clone", "-q", bare, clone);
        return clone;
    }

    [Fact]
    public void A_clone_on_origins_head_branch_is_on_the_default_branch()
    {
        var clone = Clone("trunk");

        Assert.Equal(new CheckoutBranch(BranchState.OnDefault, "trunk", "trunk"), new CheckoutBranches().Of(clone));
    }

    [Fact]
    public void A_feature_worktree_of_a_clone_is_off_the_default_branch()
    {
        var clone = Clone("main");
        var worktree = Path.Combine(_root, "wt");
        Git(clone, "worktree", "add", "-q", worktree, "-b", "feature/x");

        var branch = new CheckoutBranches().Of(Path.Combine(worktree, "sub", "missing"));

        Assert.Equal(new CheckoutBranch(BranchState.OffDefault, "feature/x", "main"), branch);
        Assert.Equal("On branch feature/x; project skills sync only from main.", branch.Holds("project skills"));
    }

    [Fact]
    public void Without_origin_head_exactly_one_of_main_and_master_is_the_default()
    {
        var repo = Repo("plain", "master");
        Git(repo, "switch", "-q", "-c", "topic");

        Assert.Equal(new CheckoutBranch(BranchState.OffDefault, "topic", "master"), new CheckoutBranches().Of(repo));
    }

    [Fact]
    public void With_both_main_and_master_and_no_origin_head_the_default_is_unknown()
    {
        var repo = Repo("both");
        Git(repo, "branch", "master");

        var branch = new CheckoutBranches().Of(repo);

        Assert.Equal(new CheckoutBranch(BranchState.DefaultUnknown, "main", null), branch);
        Assert.Null(branch.Holds("project skills"));
        Assert.NotNull(branch.Unknown("project skills"));
    }

    [Fact]
    public void A_detached_head_is_off_the_default_branch()
    {
        var repo = Repo("detached");
        Git(repo, "switch", "-q", "--detach");

        var branch = new CheckoutBranches().Of(repo);

        Assert.Equal(new CheckoutBranch(BranchState.OffDefault, null, "main"), branch);
        Assert.Equal("On a detached HEAD; project agents sync only from main.", branch.Holds("project agents"));
    }

    [Fact]
    public void A_folder_outside_git_or_without_git_syncs_as_always()
    {
        var plain = Directory.CreateDirectory(Path.Combine(_root, "plain-folder")).FullName;

        Assert.Equal(BranchState.NotGit, new CheckoutBranches().Of(plain).State);
        Assert.Equal(BranchState.NotGit, new CheckoutBranches("no-such-git-executable").Of(Repo("r")).State);
    }
}
