using System.ComponentModel;
using System.Diagnostics;
using Protostar.Cli.Install;

namespace Protostar.Cli.Update;

/// <summary>How an update ended.</summary>
internal enum UpdateOutcome
{
    /// <summary>The installed binary was replaced.</summary>
    Updated,

    /// <summary>There is nothing newer to install.</summary>
    AlreadyNewest,

    /// <summary>There is a version to install, and only a check was asked for.</summary>
    Available,

    /// <summary>This build cannot replace itself where it is; nothing was downloaded.</summary>
    Refused,

    /// <summary>It went wrong on the way. The old version is in place.</summary>
    Failed,

    /// <summary>The user stopped it. The old version is in place.</summary>
    Stopped,
}

/// <summary>What <c>protostar update</c> did.</summary>
/// <param name="Channel">The track that was looked at.</param>
/// <param name="From">The version that is running.</param>
/// <param name="To">The newest version on the track; <c>null</c> when it was not found out.</param>
/// <param name="Path">The installed binary.</param>
/// <param name="Problem">Why it was refused or failed, as a sentence.</param>
/// <param name="OfferInstaller">Whether the install script is the way on.</param>
internal sealed record UpdateResult(
    UpdateOutcome Outcome, ReleaseChannel Channel, string From, ReleaseVersion? To, string? Path = null, string? Problem = null, bool OfferInstaller = false);

/// <summary>Replaces the running protostar with a published release.</summary>
internal interface IUpdateService
{
    /// <summary>Looks for a release and, unless <paramref name="checkOnly"/>, installs it over the running binary.</summary>
    /// <param name="channel">The track to take, where an older version counts too; <c>null</c> for anything newer on the running version's track.</param>
    Task<UpdateResult> RunAsync(ReleaseChannel? channel, bool checkOnly, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="IUpdateService"/>. The order of the steps, and why, is ADR 0003.</summary>
internal sealed class UpdateService : IUpdateService
{
    // A first start can be slow: .NET unpacks itself and a virus scanner may read the whole file.
    private static readonly TimeSpan TrialTimeout = TimeSpan.FromMinutes(1);

    private readonly RunningBuild _build;
    private readonly IReleaseFeed _feed;

    public UpdateService(RunningBuild build, IReleaseFeed feed)
    {
        _build = build;
        _feed = feed;
    }

    /// <inheritdoc />
    public async Task<UpdateResult> RunAsync(ReleaseChannel? channel, bool checkOnly, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var track = channel ?? _build.Version?.Channel ?? ReleaseChannel.Stable;
        var result = new UpdateResult(UpdateOutcome.Refused, track, CliInfo.Version, null);
        if (!_build.HasReleases)
            return result with { Problem = $"There is no release binary for {_build.Platform}. Build the new version from source, as this one was." };
        if (!_build.IsRelease || _build.Version is not { } current)
            return result with { Channel = channel ?? ReleaseChannel.Stable, Problem = "This is a development build, which does not update itself.", OfferInstaller = true };

        result = result with { From = current.Text };
        try
        {
            var release = await _feed.FindAsync(track, cancellationToken);
            result = result with { To = release.Version };
            var difference = release.Version.CompareTo(current);
            if (difference == 0 || (difference < 0 && channel is null))
                return result with { Outcome = UpdateOutcome.AlreadyNewest };
            if (checkOnly)
                return result with { Outcome = UpdateOutcome.Available };

            var installed = new InstalledBinary(_build.ExecutablePath);
            result = result with { Path = installed.Path };
            using var held = installed.Lock();
            installed.DeleteOldVersions();
            installed.DeleteStaleDownloads();
            await InstallAsync(installed, release, progress, cancellationToken);
            return result with { Outcome = UpdateOutcome.Updated };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return result with { Outcome = UpdateOutcome.Stopped };
        }
        catch (FolderNotWritableException ex)
        {
            return result with { Outcome = UpdateOutcome.Refused, Problem = ex.Message, OfferInstaller = true };
        }
        catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException)
        {
            return result with { Outcome = UpdateOutcome.Failed, Problem = ex.Message };
        }
    }

    private async Task InstallAsync(InstalledBinary installed, Release release, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var download = installed.NewDownloadPath();
        try
        {
            await _feed.DownloadAsync(release, download, progress, cancellationToken);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(download, File.GetUnixFileMode(installed.Path));
            await TryOutAsync(download, release.Version, cancellationToken);

            // This process goes on after the swap, to say what it did.
            LoadedProgram.LoadAll();
            cancellationToken.ThrowIfCancellationRequested();
            installed.ReplaceWith(download);
        }
        finally
        {
            InstalledBinary.DeleteDownload(download);
        }
    }

    // A verified file can still be one this system cannot run, or be published under the wrong version.
    private static async Task TryOutAsync(string path, ReleaseVersion expected, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TrialTimeout);
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(path, "--version") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true })!;
        }
        catch (Win32Exception ex)
        {
            throw new UpdateException($"The new version does not start here: {ex.Message.TrimEnd('.')}.");
        }

        using (process)
        {
            try
            {
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                var reported = (await process.StandardOutput.ReadToEndAsync(timeout.Token)).Trim();
                await errors;
                await process.WaitForExitAsync(timeout.Token);
                if (process.ExitCode != 0)
                    throw new UpdateException($"The new version does not run here: it exited with code {process.ExitCode}.");
                if (reported != expected.Text)
                    throw new UpdateException($"The downloaded file says it is version \"{reported}\", not {expected}.");
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
                cancellationToken.ThrowIfCancellationRequested();
                throw new UpdateException("The new version does not run here: it did not answer.");
            }
        }
    }
}
