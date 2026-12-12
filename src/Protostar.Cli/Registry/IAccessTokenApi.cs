using System.Text.Json.Serialization;

namespace Protostar.Cli.Registry;

/// <summary>The registry's access token endpoints (registry ADR 0006), as the CLI uses them.</summary>
/// <remarks>Never throws for an unreachable registry or a refused request; those come back as an error.</remarks>
internal interface IAccessTokenApi
{
    /// <summary><c>POST /v1/access-tokens</c>: creates a token. The answer is the only time its value is shown.</summary>
    Task<ApiResult<CreatedAccessToken>> CreateAccessTokenAsync(
        Uri registry, string accessToken, string name, bool readOnly, TimeSpan lifetime, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/access-tokens</c>: the user's tokens that have not been revoked, expired ones included.</summary>
    Task<ApiResult<IReadOnlyList<AccessTokenInfo>>> ListAccessTokensAsync(Uri registry, string accessToken, CancellationToken cancellationToken);

    /// <summary><c>DELETE /v1/access-tokens/{id}</c>: revokes a token.</summary>
    Task<ApiResult<bool>> RevokeAccessTokenAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/access-tokens/current</c>: what the token <paramref name="value"/> is, and whose.</summary>
    Task<CurrentAccessToken> GetCurrentAccessTokenAsync(Uri registry, string value, CancellationToken cancellationToken);
}

/// <summary>An access token, never with its value.</summary>
internal sealed record AccessTokenInfo
{
    [JsonPropertyName("id")] public Guid Id { get; init; }

    /// <summary>Its name, which is also the name of the machine its clients report as.</summary>
    [JsonPropertyName("name")] public string Name { get; init; } = "";

    /// <summary>Whether the registry refuses it for everything that can change something.</summary>
    [JsonPropertyName("readOnly")] public bool ReadOnly { get; init; }

    /// <summary>The machine every client using the token reports as.</summary>
    [JsonPropertyName("machineId")] public Guid MachineId { get; init; }

    [JsonPropertyName("createdAt")] public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("expiresAt")] public DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>A token just created, with the value that is shown once.</summary>
internal sealed record CreatedAccessToken
{
    [JsonPropertyName("accessToken")] public AccessTokenInfo AccessToken { get; init; } = new();

    [JsonPropertyName("value")] public string Value { get; init; } = "";
}

/// <summary>The registry's answer about the token in use.</summary>
/// <param name="Token">The token; <c>null</c> when <paramref name="Error"/> is set.</param>
/// <param name="Login">The login of the user it acts as.</param>
/// <param name="Refused">Whether the registry does not accept it: revoked, expired or unknown, which it does not tell apart.</param>
/// <param name="Error">Why there is no answer.</param>
internal sealed record CurrentAccessToken(AccessTokenInfo? Token, string? Login, bool Refused, string? Error);
