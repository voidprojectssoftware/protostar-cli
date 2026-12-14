using Protostar.Cli.Auth;
using Protostar.Cli.Commands;
using Protostar.Cli.Update;
using Spectre.Console.Cli;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary><c>protostar update</c> and its notice where protostar has no folder for its files (cli#176).</summary>
/// <remarks>
/// No process-wide variable is changed: other tests read <c>PROTOSTAR_CONFIG_DIR</c> in parallel. The missing folder is
/// what <see cref="ProtostarPaths.ConfigDir(string?, string?)"/> answers for a user with no home.
/// </remarks>
public sealed class UpdateWithoutConfigDirTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("protostar-update-nodir-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string NoHome() => ProtostarPaths.ConfigDir(null, home: null);

    [Fact]
    public void The_notice_never_looks_and_never_writes()
    {
        Assert.Throws<NoConfigDirException>(NoHome);
        var feed = new Feed("0.9.0");
        var shown = new List<string>();
        var notice = new UpdateNotice(Build("0.5.0"), feed, TimeProvider.System, () => true, (newest, _) => shown.Add(newest), NoHome);
        var context = new CommandContext([], new NoArguments(), "status", null);
        var result = 0;

        notice.Intercept(context, new SearchCommand.Settings());
        notice.RegistryContacted();
        var look = notice.Look;
        notice.InterceptResult(context, new SearchCommand.Settings(), ref result);

        // Before cli#176's check here, a look started and failed on the folder, unseen because nothing awaits it.
        Assert.Null(look);
        Assert.Equal(0, feed.Asked);
        Assert.Empty(shown);
    }

    // UpdateService and InstalledBinary work only from the running file's own path: neither asks for the home folder,
    // protostar's folder or InstallLocations.DefaultDir(), so a user with none of them can still update.
    [Fact]
    public async Task An_update_replaces_the_running_file_where_it_is()
    {
        if (OperatingSystem.IsWindows())
            return; // The new version is a shell script here; the real swap on Windows is covered by scripts/check-update.mjs.
        var path = Path.Combine(_dir, "protostar");
        File.WriteAllText(path, "#!/bin/sh\necho 0.5.0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var result = await new UpdateService(Build("0.5.0") with { ExecutablePath = path }, new Feed("0.6.0")).RunAsync(null, null, false, null, CancellationToken.None);

        Assert.Equal(UpdateOutcome.Updated, result.Outcome);
        Assert.Contains("0.6.0", File.ReadAllText(path));
        Assert.Equal(["protostar"], Directory.GetFileSystemEntries(_dir).Select(Path.GetFileName));
    }

    private static RunningBuild Build(string version) => new(ReleaseVersion.Parse(version)!, IsRelease: true, "linux-x64", "protostar", null);

    private sealed class Feed(string newest) : IReleaseFeed
    {
        public int Asked { get; private set; }

        public Task<Release> FindAsync(ReleaseChannel channel, CancellationToken cancellationToken)
        {
            Asked++;
            return Task.FromResult(new Release(ReleaseVersion.Parse(newest)!, "tag", "asset", 1, ""));
        }

        public Task<Release> FindVersionAsync(ReleaseVersion version, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DownloadAsync(Release release, string path, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken) =>
            File.WriteAllTextAsync(path, $"#!/bin/sh\necho {newest}\n", cancellationToken);
    }

    private sealed class NoArguments : IRemainingArguments
    {
        public ILookup<string, string?> Parsed { get; } = Array.Empty<string>().ToLookup(a => a, a => (string?)a);
        public IReadOnlyList<string> Raw { get; } = [];
    }
}
