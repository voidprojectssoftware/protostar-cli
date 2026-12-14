using Protostar.Cli.Auth;
using Protostar.Cli.Commands;
using Protostar.Cli.Update;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// The decisions of <c>protostar update</c> and its notice. The update itself, with real binaries and a fake GitHub, is
/// driven by <c>scripts/check-update.mjs</c>, which CI runs on Linux and Windows.
/// </summary>
public sealed class UpdateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("protostar-update-").FullName;
    private readonly FakeFeed _feed = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("0.5.0", "0.5.1-alpha.0.1")]
    [InlineData("0.5.1-alpha.0.9", "0.5.1-alpha.0.10")]
    [InlineData("0.5.1-alpha.0.10", "0.5.1")]
    [InlineData("0.9.0", "0.10.0")]
    [InlineData("0.5.1-alpha", "0.5.1-alpha.0")]
    [InlineData("0.5.1-alpha.0.2", "0.5.1-beta")]
    public void Versions_are_ordered_as_SemVer_orders_them(string older, string newer)
    {
        Assert.True(Version(older).CompareTo(Version(newer)) < 0);
        Assert.True(Version(newer).CompareTo(Version(older)) > 0);
    }

    [Theory]
    [InlineData("edge")]
    [InlineData("v0.5.0")]
    [InlineData("0.5")]
    [InlineData("0.5.0\n")]
    [InlineData("99999999999.0.0")]
    [InlineData(null)]
    public void Anything_else_is_not_a_version(string? text) => Assert.Null(ReleaseVersion.Parse(text));

    [Theory]
    [InlineData("0.5.0", "0.6.0", null, "Available", "Stable")]
    [InlineData("0.5.0", "0.5.0", null, "AlreadyNewest", "Stable")]
    [InlineData("0.5.0", "0.4.0", null, "AlreadyNewest", "Stable")]
    [InlineData("0.5.1-alpha.0.2", "0.5.1-alpha.0.3", null, "Available", "Edge")]
    [InlineData("0.5.1-alpha.0.2", "0.5.0", "Stable", "Available", "Stable")]
    [InlineData("0.5.0", "0.4.1-alpha.0.9", "Edge", "Available", "Edge")]
    [InlineData("0.5.0", "0.5.0", "Stable", "AlreadyNewest", "Stable")]
    public async Task Only_a_chosen_channel_may_go_back(string current, string newest, string? chosen, string outcome, string track)
    {
        _feed.Newest = newest;
        var service = new UpdateService(Build(current), _feed);

        var result = await service.RunAsync(chosen is null ? null : Enum.Parse<ReleaseChannel>(chosen), null, checkOnly: true, null, CancellationToken.None);

        Assert.Equal(outcome, result.Outcome.ToString());
        Assert.Equal(track, _feed.Asked.Single().ToString());
    }

    [Theory]
    [InlineData("0.5.0", "0.4.0", "Available", "Stable")]
    [InlineData("0.5.0", "0.6.0", "Available", "Stable")]
    [InlineData("0.5.0", "0.5.0", "AlreadyInstalled", "Stable")]
    [InlineData("0.5.1-alpha.0.2", "0.5.0", "Available", "Stable")]
    public async Task A_chosen_version_is_looked_up_by_itself_up_or_down(string current, string wanted, string outcome, string track)
    {
        var result = await new UpdateService(Build(current), _feed).RunAsync(null, Version(wanted), checkOnly: true, null, CancellationToken.None);

        Assert.Equal(outcome, result.Outcome.ToString());
        Assert.Equal(track, result.Channel.ToString());
        Assert.Equal(wanted, Assert.Single(_feed.AskedFor).Text);
        Assert.Empty(_feed.Asked);
    }

    // Each script's own parameter: install.ps1 declares -Version, install.sh reads --version.
    [Theory]
    [InlineData(true, "install.ps1))) -Version 0.12.0")]
    [InlineData(false, "install.sh | sh -s -- --version 0.12.0")]
    public void The_installer_for_a_chosen_version_is_each_systems_own_one_liner(bool windows, string ending) =>
        Assert.EndsWith(ending, UpdatePresenter.Installer(ReleaseChannel.Stable, windows, Version("0.12.0")));

    // The same checks as any update: a trial run of the downloaded file that must report the version asked for.
    [Fact]
    public async Task A_chosen_older_version_replaces_the_running_file_and_brings_no_news()
    {
        if (OperatingSystem.IsWindows())
            return; // The release is a shell script here; scripts/check-update.mjs goes back on Windows with real binaries.
        var path = Installed("#!/bin/sh\necho 0.5.0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var result = await new UpdateService(Build("0.5.0") with { ExecutablePath = path }, _feed).RunAsync(null, Version("0.4.0"), false, null, CancellationToken.None);

        Assert.Equal((UpdateOutcome.Updated, "0.4.0"), (result.Outcome, result.To?.Text));
        Assert.Contains("echo 0.4.0", File.ReadAllText(path));
        Assert.Null(result.News);
    }

    // `update` and `changelog` name a build's track from its version alone, so one never says stable while the other says edge.
    [Theory]
    [InlineData("0.12.1-alpha.0.17", "Edge")]
    [InlineData("0.12.0", "Stable")]
    public async Task A_development_build_is_on_the_track_its_version_names(string version, string track)
    {
        var development = await new UpdateService(Build(version) with { IsRelease = false }, _feed).RunAsync(null, null, true, null, CancellationToken.None);

        Assert.Equal(UpdateOutcome.Refused, development.Outcome);
        Assert.Equal(track, development.Channel.ToString());
        Assert.Equal(Version(version).Channel, development.Channel);
        Assert.Equal(track == "Edge" ? "edge" : "stable", ReleaseFeed.Name(development.Channel));
    }

    [Fact]
    public async Task A_development_build_and_a_platform_without_releases_are_refused_before_anything_is_asked()
    {
        var development = await Run(Build("0.5.1-alpha.0.2") with { IsRelease = false });
        var arm = await Run(Build("0.5.0") with { Platform = "linux-arm64" });

        Assert.Equal((UpdateOutcome.Refused, true), (development.Outcome, development.OfferInstaller));
        Assert.Equal((UpdateOutcome.Refused, false), (arm.Outcome, arm.OfferInstaller));
        Assert.Contains("linux-arm64", arm.Problem);
        Assert.Empty(_feed.Asked);

        Task<UpdateResult> Run(RunningBuild build) => new UpdateService(build, _feed).RunAsync(null, null, false, null, CancellationToken.None);
    }

    [Fact]
    public void This_test_run_is_not_a_release_build() =>
        Assert.Equal((false, null), (RunningBuild.Current().IsRelease, RunningBuild.Current().TestServer));

    [Fact]
    public void The_Windows_swap_puts_the_old_version_back_when_the_new_one_cannot_be_moved_in()
    {
        var path = Installed("old");
        var installed = new InstalledBinary(path);

        Assert.ThrowsAny<IOException>(() => installed.ReplaceByMovingAside(Path.Combine(_dir, "missing")));

        Assert.Equal("old", File.ReadAllText(path));
        Assert.Empty(installed.Leftovers());
    }

    [Fact]
    public void The_Windows_swap_leaves_an_old_version_in_use_for_a_later_run()
    {
        var path = Installed("old");
        var installed = new InstalledBinary(path);
        var download = installed.NewDownloadPath();
        File.WriteAllText(download, "new");

        // As Windows holds a running executable: it may be renamed, and not deleted or opened for writing.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | (OperatingSystem.IsWindows() ? FileShare.Delete : 0)))
            installed.ReplaceByMovingAside(download);
        installed.DeleteOldVersions();

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Empty(installed.Leftovers());
    }

    [Fact]
    public void Only_one_update_holds_the_lock()
    {
        var installed = new InstalledBinary(Installed("old"));
        using (installed.Lock())
            Assert.Throws<UpdateException>(() => installed.Lock());
        installed.Lock().Dispose();
    }

    [Fact]
    public void The_notice_is_not_for_json_or_for_a_hooks_background_push()
    {
        Assert.False(UpdateNotice.IsForAProgram(new SearchCommand.Settings()));
        Assert.False(UpdateNotice.IsForAProgram(new SessionsPushCommand.Settings()));
        Assert.True(UpdateNotice.IsForAProgram(new SearchCommand.Settings { Json = true }));
        Assert.True(UpdateNotice.IsForAProgram(new SessionsPushCommand.Settings { Session = "x.jsonl" }));
        Assert.True(UpdateNotice.IsForAProgram(new AgentsPushCommand.Settings { FromHook = true }));
    }

    [Theory]
    [InlineData(1, "speaks registry API", "protostar update")]
    [InlineData(-1, "speaks registry API", "Update the registry")]
    public void A_registry_of_another_major_says_which_side_to_update(int ahead, string says, string fix)
    {
        var message = ApiCompatibility.Check(new RegistryMeta { ApiMajors = [AuthConstants.SupportedApiMajor + ahead] });

        Assert.Contains(says, message);
        Assert.Contains(fix, message);
    }

    private string Installed(string content)
    {
        var path = Path.Combine(_dir, OperatingSystem.IsWindows() ? "protostar.exe" : "protostar");
        File.WriteAllText(path, content);
        return path;
    }

    private static ReleaseVersion Version(string text) => ReleaseVersion.Parse(text)!;

    private static RunningBuild Build(string version) => new(Version(version), IsRelease: true, "linux-x64", "protostar", null);

    private sealed class FakeFeed : IReleaseFeed
    {
        public string Newest { get; set; } = "";

        public List<ReleaseChannel> Asked { get; } = [];

        public List<ReleaseVersion> AskedFor { get; } = [];

        public Task<Release> FindAsync(ReleaseChannel channel, CancellationToken cancellationToken)
        {
            Asked.Add(channel);
            return Task.FromResult(new Release(Version(Newest), "tag", "asset", 1, ""));
        }

        public Task<Release> FindVersionAsync(ReleaseVersion version, CancellationToken cancellationToken)
        {
            AskedFor.Add(version);
            return Task.FromResult(new Release(version, $"v{version}", "asset", 1, ""));
        }

        // The "release" is a script that says its version, which is all the trial run before the swap asks of it.
        public Task DownloadAsync(Release release, string path, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken) =>
            File.WriteAllTextAsync(path, $"#!/bin/sh\necho {release.Version}\n", cancellationToken);
    }
}
