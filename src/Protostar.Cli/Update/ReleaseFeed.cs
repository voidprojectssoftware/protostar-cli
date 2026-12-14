using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Update;

/// <summary>A published release and its binary for this platform.</summary>
/// <param name="Version">The version its binary reports.</param>
/// <param name="Tag">The git tag it is published under, which never changes for edge.</param>
/// <param name="Asset">The binary's file name.</param>
/// <param name="Size">The binary's length in bytes.</param>
/// <param name="Sha256">The binary's digest as GitHub computed it, in hexadecimal.</param>
internal sealed record Release(ReleaseVersion Version, string Tag, string Asset, long Size, string Sha256);

/// <summary>How much of a release has been downloaded.</summary>
internal sealed record DownloadProgress(long Done, long Total);

/// <summary>An update that cannot go on; the message is for the user.</summary>
internal sealed class UpdateException : Exception
{
    public UpdateException(string message)
        : base(message)
    {
    }
}

/// <summary>Reads protostar's published releases.</summary>
internal interface IReleaseFeed
{
    /// <summary>Finds the newest release of <paramref name="channel"/>.</summary>
    /// <exception cref="UpdateException">There is none to install, or GitHub could not be asked.</exception>
    Task<Release> FindAsync(ReleaseChannel channel, CancellationToken cancellationToken);

    /// <summary>Finds the release of exactly <paramref name="version"/>, older or newer than the running one.</summary>
    /// <exception cref="UpdateException">There is no such release to install, or GitHub could not be asked.</exception>
    Task<Release> FindVersionAsync(ReleaseVersion version, CancellationToken cancellationToken);

    /// <summary>Downloads the binary of <paramref name="release"/> into a new file, and checks its size and digest.</summary>
    /// <exception cref="UpdateException">The download failed or is not the published file. What was written is left for the caller to delete.</exception>
    Task DownloadAsync(Release release, string path, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="IReleaseFeed"/>: the GitHub releases of this repository.</summary>
/// <remarks>What is trusted here, and why the address cannot be configured, is ADR 0003. Requests carry nothing about the user.</remarks>
internal sealed partial class ReleaseFeed : IReleaseFeed, IDisposable
{
    private const string Repository = "voidprojectssoftware/protostar-cli";

    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(30);

    // For one read, not the whole download: a slow connection is fine, a dead one is not.
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    // GitHub is a third party: requests to it carry no trace context and make no spans (ADR 0006).
    private readonly HttpClient _http = new(UntracedHttp.Handler()) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly RunningBuild _build;
    private readonly Uri _api;
    private readonly Uri _downloads;

    public ReleaseFeed(RunningBuild build)
    {
        _build = build;
        _api = new Uri(build.TestServer ?? new Uri("https://api.github.com"), $"/repos/{Repository}/releases/");
        _downloads = new Uri(build.TestServer ?? new Uri("https://github.com"), $"/{Repository}/releases/download/");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("protostar-cli");
    }

    /// <inheritdoc />
    public async Task<Release> FindAsync(ReleaseChannel channel, CancellationToken cancellationToken) =>
        Resolve(channel, await LookUpAsync(
            channel == ReleaseChannel.Edge ? "tags/edge" : "latest",
            // The edge release is deleted and made again for every build.
            $"There is no {Name(channel)} release right now. Try again in a few minutes.",
            cancellationToken));

    /// <inheritdoc />
    public async Task<Release> FindVersionAsync(ReleaseVersion version, CancellationToken cancellationToken)
    {
        // Every edge build is published under the one tag `edge`, so only the newest can be had.
        if (version.Channel == ReleaseChannel.Edge)
        {
            var edge = await FindAsync(ReleaseChannel.Edge, cancellationToken);
            return edge.Version.Equals(version) ? edge : throw new UpdateException(
                $"{version} is an edge build, and only the newest edge build, {edge.Version}, can be installed. Give a stable version, or take edge with `protostar update --channel edge`.");
        }

        return Resolve(ReleaseChannel.Stable, await LookUpAsync(
            $"tags/v{version.Text}",
            $"There is no release {version}. The releases are listed at https://github.com/{Repository}/releases.",
            cancellationToken));
    }

    private Release Resolve(ReleaseChannel channel, ReleaseResponse found)
    {
        // A stable release names its version in its tag. The edge tag is always `edge`, so its notes do.
        var version = ReleaseVersion.Parse(channel == ReleaseChannel.Stable
            ? found.TagName?.TrimStart('v')
            : VersionLine().Match(found.Body ?? "") is { Success: true } line ? line.Groups[1].Value : null);
        if (found.TagName is null || version is null)
            throw new UpdateException($"The {Name(channel)} release on GitHub does not say its version, so it cannot be compared with this one.");

        // A release is published a few minutes before its binaries are built and attached.
        var asset = found.Assets?.FirstOrDefault(a => a.Name == _build.AssetName && a.State == "uploaded")
            ?? throw new UpdateException($"Release {version} has no binary for {_build.Platform} yet. Try again in a few minutes.");
        if (asset.Digest is not { } digest || Sha256Digest().Match(digest) is not { Success: true } sha256)
            throw new UpdateException($"GitHub gives no sha256 digest for {_build.AssetName} {version}, so it cannot be verified.");

        return new Release(version, found.TagName, _build.AssetName, asset.Size, sha256.Groups[1].Value);
    }

    /// <inheritdoc />
    public async Task DownloadAsync(Release release, string path, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(StallTimeout);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long done = 0;
        try
        {
            var url = new Uri(_downloads, $"{Uri.EscapeDataString(release.Tag)}/{release.Asset}");
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub answered {(int)response.StatusCode} for the download.");

            await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[128 * 1024];
            int read;
            while ((read = await source.ReadAsync(buffer, stall.Token)) > 0)
            {
                done += read;
                if (done > release.Size)
                    break;
                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), stall.Token);
                progress?.Report(new DownloadProgress(done, release.Size));
                stall.CancelAfter(StallTimeout);
            }

            // To the disk before it can be renamed into place, or a power cut could leave an empty binary there.
            file.Flush(flushToDisk: true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("The download stopped: GitHub sent nothing for a minute.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new UpdateException($"The download failed: {ex.Message.TrimEnd('.')}.");
        }

        if (done != release.Size)
            throw new UpdateException($"The download is not the published file: expected {release.Size} bytes, got {(done > release.Size ? "more" : done)}.");
        if (!string.Equals(Convert.ToHexString(hash.GetHashAndReset()), release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("The download is not the published file: its sha256 digest does not match.");
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The track's name as <c>--channel</c> takes it.</summary>
    public static string Name(ReleaseChannel channel) => channel == ReleaseChannel.Edge ? "edge" : "stable";

    /// <param name="release">The release's address under the releases API: <c>latest</c>, <c>tags/edge</c>, <c>tags/v1.2.3</c>.</param>
    /// <param name="notFound">What to say when GitHub has no such release.</param>
    private async Task<ReleaseResponse> LookUpAsync(string release, string notFound, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(LookupTimeout);
        try
        {
            using var response = await _http.GetAsync(new Uri(_api, release), timeout.Token);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => await response.Content.ReadFromJsonAsync<ReleaseResponse>(timeout.Token)
                    ?? throw new UpdateException("GitHub sent an unreadable answer."),
                HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests =>
                    throw new UpdateException("GitHub is limiting requests from this network. Try again in an hour."),
                HttpStatusCode.NotFound => throw new UpdateException(notFound),
                var status => throw new UpdateException($"GitHub answered {(int)status}."),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("GitHub did not answer.");
        }
        catch (JsonException)
        {
            throw new UpdateException("GitHub sent an unreadable answer.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new UpdateException($"Could not reach GitHub: {ex.Message.TrimEnd('.')}.");
        }
    }

    [GeneratedRegex(@"^Version: (\S+)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex VersionLine();

    [GeneratedRegex(@"\Asha256:([0-9a-fA-F]{64})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Digest();

    private sealed record ReleaseResponse
    {
        [JsonPropertyName("tag_name")] public string? TagName { get; init; }
        [JsonPropertyName("body")] public string? Body { get; init; }
        [JsonPropertyName("assets")] public List<AssetResponse>? Assets { get; init; }
    }

    private sealed record AssetResponse
    {
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("state")] public string? State { get; init; }
        [JsonPropertyName("size")] public long Size { get; init; }
        [JsonPropertyName("digest")] public string? Digest { get; init; }
    }
}
