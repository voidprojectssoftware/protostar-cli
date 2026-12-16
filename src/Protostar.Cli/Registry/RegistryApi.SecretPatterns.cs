using System.Net.Http.Json;
using System.Text.Json;

namespace Protostar.Cli.Registry;

/// <summary>The registry's secret patterns (protostar-cli#224).</summary>
internal sealed partial class RegistryApi : ISecretPatternApi
{
    /// <inheritdoc />
    public async Task<ApiResult<ServedSecretPatterns>> GetSecretPatternsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, "/v1/secret-patterns", accessToken);
        return await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<ServedSecretPatterns>(TranscriptJson.Options, cancellationToken)
                ?? throw new JsonException("No secret patterns in the answer."),
            cancellationToken);
    }
}
