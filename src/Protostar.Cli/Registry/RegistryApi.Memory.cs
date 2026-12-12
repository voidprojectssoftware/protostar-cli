using System.Net.Http.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Projects;

namespace Protostar.Cli.Registry;

/// <summary>The memory half of <see cref="RegistryApi"/>.</summary>
internal sealed partial class RegistryApi : IMemoryApi
{
    /// <inheritdoc />
    public async Task<ApiResult<MemoryPushResponse>> PushMemoryAsync(
        Uri registry, string accessToken, Guid machineId, ProjectFacts facts, IReadOnlyList<MemoryUpload> files, IReadOnlyList<string> deleted,
        CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, "/v1/memory", accessToken);
        request.Content = JsonContent.Create(
            new { machineId, project = facts, files = files.Select(f => new { path = f.Path, content = f.Content, baseVersion = f.BaseVersion }), deleted },
            options: TranscriptJson.Options);
        var result = await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<MemoryPushResponse>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken,
            machineId);
        // A registry from before memory backup has no such route. Saying so beats a bare status code.
        return result.Error == Describe(System.Net.HttpStatusCode.NotFound)
            ? ApiResult<MemoryPushResponse>.Fail(ApiCompatibility.TooOld(RegistryCapability.Memory))
            : result;
    }

    /// <inheritdoc />
    public async Task<ApiResult<IReadOnlyList<RemoteMemoryProject>>> ListMemoryProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, "/v1/memory", accessToken);
        var result = await SendAsync<IReadOnlyList<RemoteMemoryProject>>(
            request,
            async response => await response.Content.ReadFromJsonAsync<RemoteMemoryProject[]>(TranscriptJson.Options) ?? [],
            cancellationToken);
        return result.Error == Describe(System.Net.HttpStatusCode.NotFound)
            ? ApiResult<IReadOnlyList<RemoteMemoryProject>>.Fail(ApiCompatibility.TooOld(RegistryCapability.Memory))
            : result;
    }

    /// <inheritdoc />
    public async Task<ApiResult<RemoteMemoryProjectFiles>> ListMemoryFilesAsync(Uri registry, string accessToken, Guid projectId, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, $"/v1/memory/{projectId}", accessToken);
        return await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<RemoteMemoryProjectFiles>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ApiResult<RemoteMemoryContent>> GetMemoryContentAsync(Uri registry, string accessToken, Guid projectId, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, $"/v1/memory/{projectId}/content", accessToken);
        var result = await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<RemoteMemoryContent>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
        // An unknown project carries a problem title; only a registry without the route answers a bare 404.
        return result.Error == Describe(System.Net.HttpStatusCode.NotFound)
            ? ApiResult<RemoteMemoryContent>.Fail(ApiCompatibility.TooOld(RegistryCapability.MemoryContent))
            : result;
    }

    /// <inheritdoc />
    public async Task<ApiResult<RemoteMemoryContent>> GetRedactedMemoryContentAsync(
        Uri registry, string accessToken, Guid projectId, string? path, int? version, CancellationToken cancellationToken)
    {
        var query = "redacted=true" + (path is null ? "" : "&path=" + Uri.EscapeDataString(path)) + (version is null ? "" : $"&version={version}");
        using var request = Request(HttpMethod.Get, registry, $"/v1/memory/{projectId}/content?{query}", accessToken);
        return await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<RemoteMemoryContent>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
    }
}
