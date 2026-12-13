using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Infrastructure;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Where protostar's files go, which is never relative to the current folder (#176).</summary>
[Collection("ProtostarConfigDir")]
public sealed class ProtostarPathsTests : IDisposable
{
    private readonly string _missing = Path.Combine(Path.GetTempPath(), "protostar-no-such-home-" + Guid.NewGuid().ToString("N"));
    private readonly string? _home = Environment.GetEnvironmentVariable("HOME");
    private readonly string? _configDir = Environment.GetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("HOME", _home);
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _configDir);
    }

    [Fact]
    public void A_home_that_does_not_exist_yet_still_holds_the_folder()
    {
        if (OperatingSystem.IsWindows())
            return; // Windows does not take the home folder from the environment.
        Environment.SetEnvironmentVariable("HOME", _missing);
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, null);

        Assert.Equal(Path.Combine(_missing, ".protostar"), ProtostarPaths.ConfigDir());
        Assert.False(Directory.Exists(_missing));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("somewhere", "somewhere")]
    [InlineData("/", null)]
    [InlineData("/", "")]
    public void A_home_that_is_empty_relative_or_only_assumed_is_none(string reported, string? variable) =>
        Assert.Null(HomeFolder.Usable(reported, variable));

    [Fact]
    public void A_home_named_by_the_variable_may_be_the_root()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;

        Assert.Equal(root, HomeFolder.Usable(root, root));
    }

    [Fact]
    public void Without_a_home_the_message_names_the_variable()
    {
        var error = Assert.Throws<NoConfigDirException>(() => ProtostarPaths.ConfigDir(overridden: null, home: null));

        Assert.Contains("PROTOSTAR_CONFIG_DIR", error.Message);
        Assert.Equal(_missing, ProtostarPaths.ConfigDir(_missing, home: null));
    }

    [Fact]
    public void A_relative_override_is_refused_and_logging_for_a_hook_still_does_not_throw()
    {
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, "relative");

        Assert.Contains("'relative'", Assert.Throws<NoConfigDirException>(() => ProtostarPaths.ConfigDir()).Message);
        CaptureLog.Append("line");
        CaptureRecords.Append(new CaptureRecord(DateTimeOffset.UtcNow, CaptureKind.Skills, true, null, 0));
        Assert.False(Directory.Exists("relative"));
    }
}
