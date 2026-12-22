using Protostar.Cli.Projects;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>A remote's user part, and any password or token in it, is dropped before the CLI sends it (protostar-registry#312).</summary>
/// <remarks>
/// The expected values are the registry's for the same addresses (its RemoteUrlTests): the two copies of the rule must agree, so
/// that what the CLI sends normalises to the same project on the registry as before.
/// </remarks>
public sealed class RemoteUrlTests
{
    [Theory]
    [InlineData("https://alice:ghp_secretToken123@github.com/Owner/Repo.git", "https://github.com/Owner/Repo.git")]
    [InlineData("https://alice@github.com/Owner/Repo.git", "https://github.com/Owner/Repo.git")]
    [InlineData("https://x-access-token:tok@GitHub.com:443/Owner/Repo", "https://GitHub.com:443/Owner/Repo")]
    [InlineData("ssh://git@github.com:22/Owner/Repo.git", "ssh://github.com:22/Owner/Repo.git")]
    [InlineData("ssh://deploy:hunter2@github.com/Owner/Repo.git", "ssh://github.com/Owner/Repo.git")]
    [InlineData("git@github.com:Owner/Repo.git", "github.com:Owner/Repo.git")]
    [InlineData("deploy@gitlab.example.com:group/sub/repo", "gitlab.example.com:group/sub/repo")]
    [InlineData("user:pass@host.example:repo", "host.example:repo")]
    [InlineData("https://github.com/Owner/Repo.git", "https://github.com/Owner/Repo.git")]
    [InlineData("github.com:Owner/Repo.git", "github.com:Owner/Repo.git")]
    [InlineData("git@c:repo", "git@c:repo")]
    [InlineData("/srv/git/upstream.git", "/srv/git/upstream.git")]
    [InlineData(@"C:\repos\upstream.git", @"C:\repos\upstream.git")]
    [InlineData("file:///srv/git/upstream.git", "file:///srv/git/upstream.git")]
    public void The_user_part_is_dropped_and_nothing_else(string url, string expected) =>
        Assert.Equal(expected, RemoteUrl.WithoutUserInfo(url));

    [Fact]
    public void A_remote_never_holds_the_user_part_however_its_url_is_set()
    {
        var remote = new GitRemote("origin", "https://alice:tok@github.com/Owner/Repo.git");
        Assert.Equal("https://github.com/Owner/Repo.git", remote.Url);
        Assert.Equal("https://github.com/Owner/Repo.git", (remote with { Url = "https://bob:tok2@github.com/Owner/Repo.git" }).Url);
    }
}
