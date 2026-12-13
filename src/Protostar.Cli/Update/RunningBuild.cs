using System.Reflection;
using System.Runtime.InteropServices;

namespace Protostar.Cli.Update;

/// <summary>What an update needs to know about the protostar that is running.</summary>
/// <param name="Version">Its version; <c>null</c> when it is not one a release could have.</param>
/// <param name="IsRelease">Whether a release workflow built it: a single file marked with the <c>ReleaseBuild</c> property.</param>
/// <param name="Platform">The operating system and CPU it was built for, as release files are named (<c>linux-x64</c>).</param>
/// <param name="ExecutablePath">The file it was started from, which may be a symbolic link on Windows.</param>
/// <param name="TestServer">Where a test build looks for releases instead of GitHub; <c>null</c> in every shipped build.</param>
internal sealed record RunningBuild(ReleaseVersion? Version, bool IsRelease, string Platform, string ExecutablePath, Uri? TestServer)
{
    private static readonly string[] ReleasedPlatforms = ["win-x64", "win-arm64", "linux-x64", "osx-arm64"];

    /// <summary>The build that is running now.</summary>
    /// <remarks>
    /// The mark and the test address are compiled in (see <c>Protostar.Cli.csproj</c> and ADR 0003), so nothing on the
    /// user's machine can change them. A marked build that still has its <c>protostar.dll</c> beside it is the
    /// intermediate output of a publish, not the published file.
    /// </remarks>
    public static RunningBuild Current()
    {
        var metadata = typeof(RunningBuild).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToLookup(a => a.Key, a => a.Value);
        var singleFile = !File.Exists(Path.Combine(AppContext.BaseDirectory, "protostar.dll"));
        return new RunningBuild(
            ReleaseVersion.Parse(CliInfo.Version),
            metadata["ReleaseBuild"].Contains("true") && singleFile,
            $"{(OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux")}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}",
            Environment.ProcessPath ?? "",
            metadata["UpdateTestServer"].FirstOrDefault() is { } server ? new Uri(server) : null);
    }

    /// <summary>Whether releases have a binary for this platform.</summary>
    public bool HasReleases => ReleasedPlatforms.Contains(Platform);

    /// <summary>The release file for this platform, named as the release workflows and install scripts name it.</summary>
    public string AssetName => $"protostar-{Platform}{(OperatingSystem.IsWindows() ? ".exe" : "")}";
}
