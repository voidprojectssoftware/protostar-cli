using System.Net.Http.Json;

namespace Protostar.Cli.Registry;

internal sealed partial class RegistryApi : ISyncStateApi
{
    /// <inheritdoc />
    public async Task<ApiResult<IReadOnlyList<SyncStateAnswer>>> GetSyncStateAsync(
        Uri registry, string accessToken, IReadOnlyList<SyncStateQuestion> questions, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, "/v1/sync-state", accessToken);
        request.Content = JsonContent.Create(
            new
            {
                items = questions.Select(q => new
                {
                    kind = q.Kind,
                    name = q.Name,
                    projectId = q.ProjectId,
                    baseVersion = q.BaseVersion,
                    contentHash = q.ContentHash,
                    folderProjectId = q.FolderProjectId,
                }),
            },
            options: TranscriptJson.Options);
        var result = await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<SyncStateResponse>(TranscriptJson.Options, cancellationToken)
                ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
        if (result.Value is not { Items: { } items })
            return new ApiResult<IReadOnlyList<SyncStateAnswer>>(null, result.Error ?? "The registry sent no answers.", Refused: result.Refused);
        if (items.Count != questions.Count)
            return ApiResult<IReadOnlyList<SyncStateAnswer>>.Fail($"The registry answered {items.Count} of {questions.Count} copies.");
        return ApiResult<IReadOnlyList<SyncStateAnswer>>.Success(items);
    }

    // The response body: one answer per copy, in the order asked. The fields that repeat the question are not read.
    private sealed record SyncStateResponse(IReadOnlyList<SyncStateAnswer>? Items);
}
