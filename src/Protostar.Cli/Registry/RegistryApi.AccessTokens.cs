using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Registry;

internal sealed partial class RegistryApi : IAccessTokenApi
{
    /// <inheritdoc />
    public async Task<ApiResult<CreatedAccessToken>> CreateAccessTokenAsync(
        Uri registry, string accessToken, string name, bool readOnly, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, "/v1/access-tokens", accessToken);
        request.Content = JsonContent.Create(new { name, readOnly, expiresInSeconds = (long)lifetime.TotalSeconds }, options: TranscriptJson.Options);
        return await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<CreatedAccessToken>(TranscriptJson.Options, cancellationToken) is { Value.Length: > 0 } created
                ? created
                : throw new JsonException("the registry sent an unreadable access token."),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ApiResult<IReadOnlyList<AccessTokenInfo>>> ListAccessTokensAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, "/v1/access-tokens", accessToken);
        return await SendAsync<IReadOnlyList<AccessTokenInfo>>(
            request, async response => await response.Content.ReadFromJsonAsync<List<AccessTokenInfo>>(TranscriptJson.Options, cancellationToken) ?? [], cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ApiResult<bool>> RevokeAccessTokenAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Delete, registry, $"/v1/access-tokens/{id}", accessToken);
        return await SendAsync(request, _ => Task.FromResult(true), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<CurrentAccessToken> GetCurrentAccessTokenAsync(Uri registry, string value, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, "/v1/access-tokens/current", value);
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<CurrentBody>(TranscriptJson.Options, cancellationToken) is { AccessToken: { Name.Length: > 0 } token } body
                    && token.MachineId != Guid.Empty
                        ? new CurrentAccessToken(token, body.Login, false, null)
                        : new CurrentAccessToken(null, null, false, "The registry sent an unreadable answer about the access token.");
            }

            var title = (await ReadProblemAsync(response, cancellationToken))?.Title;
            return response.StatusCode == HttpStatusCode.Unauthorized
                ? new CurrentAccessToken(null, null, true, title ?? "The registry refused the access token.")
                : new CurrentAccessToken(null, null, false, title ?? Describe(response.StatusCode));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, request.RequestUri!);
            return new CurrentAccessToken(null, null, false, $"Could not reach the registry: {ex.Message}");
        }
    }

    private sealed record CurrentBody(AccessTokenInfo? AccessToken, string? Login);
}
