using Protostar.Cli.Auth;
using System.Net.Http.Json;
using System.Text.Json;

namespace Protostar.Cli.Registry;

internal sealed partial class RegistryApi : IClusterApi
{
    /// <inheritdoc />
    public async Task<ClusterReply<IReadOnlyList<RemoteCluster>>> ListClustersAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, "/v1/clusters", accessToken);
        return await SendClusterAsync(request, ReadBodyAsync<IReadOnlyList<RemoteCluster>>, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ClusterReply<RemoteCluster>> GetClusterAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, ClusterPath(name), accessToken);
        return await SendClusterAsync(request, ReadBodyAsync<RemoteCluster>, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ClusterReply<ClusterCoverage>> GetClusterCoverageAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, ClusterPath(name) + "/coverage", accessToken);
        return await SendClusterAsync(request, ReadBodyAsync<ClusterCoverage>, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ClusterReply<RemoteCluster>> CreateClusterAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken) =>
        PostClusterAsync<RemoteCluster>(registry, accessToken, "/v1/clusters", new { name }, cancellationToken);

    /// <inheritdoc />
    public Task<ClusterReply<RemoteCluster>> RenameClusterAsync(
        Uri registry, string accessToken, string name, string newName, CancellationToken cancellationToken) =>
        PostClusterAsync<RemoteCluster>(registry, accessToken, $"{ClusterPath(name)}/rename", new { newName }, cancellationToken);

    /// <inheritdoc />
    public async Task<ClusterReply<bool>> DeleteClusterAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Delete, registry, ClusterPath(name), accessToken);
        return await SendClusterAsync(request, (_, _) => Task.FromResult(true), cancellationToken);
    }

    /// <inheritdoc />
    public Task<ClusterReply<ClusterChange>> AddClusterMembersAsync(
        Uri registry, string accessToken, string name, IReadOnlyList<ClusterItem> items, CancellationToken cancellationToken) =>
        PostClusterAsync<ClusterChange>(registry, accessToken, $"{ClusterPath(name)}/members", new { items }, cancellationToken);

    /// <inheritdoc />
    public Task<ClusterReply<ClusterChange>> RemoveClusterMembersAsync(
        Uri registry, string accessToken, string name, IReadOnlyList<ClusterItem> items, CancellationToken cancellationToken) =>
        PostClusterAsync<ClusterChange>(registry, accessToken, $"{ClusterPath(name)}/members/remove", new { items }, cancellationToken);

    private static string ClusterPath(string name) => $"/v1/clusters/{Uri.EscapeDataString(name)}";

    private async Task<ClusterReply<T>> PostClusterAsync<T>(Uri registry, string accessToken, string path, object body, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, path, accessToken);
        request.Content = JsonContent.Create(body, options: TranscriptJson.Options);
        return await SendClusterAsync(request, ReadBodyAsync<T>, cancellationToken);
    }

    private static async Task<T> ReadBodyAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync<T>(TranscriptJson.Options, cancellationToken) ?? throw new JsonException("Empty response.");

    // Not SendAsync: a refused item comes with the candidates the user chooses from, which ApiResult has no place for.
    private async Task<ClusterReply<T>> SendClusterAsync<T>(
        HttpRequestMessage request, Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
                return new ClusterReply<T>(await read(response, cancellationToken), null, true);

            var problem = response.Content.Headers.ContentType?.MediaType == "application/problem+json"
                ? await response.Content.ReadFromJsonAsync<ClusterProblem>(TranscriptJson.Options, cancellationToken)
                : null;
            return new ClusterReply<T>(
                default, new ClusterRefusal(problem?.Type, problem?.Title ?? Describe(response.StatusCode), problem?.Item, problem?.Candidates, problem?.Configuration), false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, request.RequestUri!);
            return new ClusterReply<T>(default, null, false);
        }
    }

    private sealed record ClusterProblem(string? Type, string? Title, ClusterItem? Item, IReadOnlyList<ClusterCandidate>? Candidates, RemoteClusterMember? Configuration);
}
