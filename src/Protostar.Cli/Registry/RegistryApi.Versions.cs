using System.Net.Http.Json;
using System.Text.Json;
using Protostar.Cli.Auth;

namespace Protostar.Cli.Registry;

/// <summary>The version-list half of <see cref="RegistryApi"/>.</summary>
internal sealed partial class RegistryApi : IVersionHistoryApi
{
    /// <inheritdoc />
    public async Task<ApiResult<RegistryHistory>> GetVersionsAsync(
        Uri registry, string accessToken, HistoryKind kind, string name, Guid? projectId, CancellationToken cancellationToken)
    {
        var path = kind == HistoryKind.Skill ? SkillPath(name, "/versions", projectId) : AgentPath(name, "/versions", projectId);
        using var request = Request(HttpMethod.Get, registry, path, accessToken);
        return await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<RegistryHistory>(TranscriptJson.Options) ?? throw new JsonException("Empty response."),
            cancellationToken);
    }
}
