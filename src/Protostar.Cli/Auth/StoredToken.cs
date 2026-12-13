using System.Text.Json.Serialization;

namespace Protostar.Cli.Auth;

/// <summary>
/// The persisted session for one registry, stored as JSON in <c>~/.protostar/credentials.json</c>.
/// </summary>
internal sealed record StoredToken
{
    public required string Registry { get; init; }
    public required string AccessToken { get; init; }
    public string? RefreshToken { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public string? Subject { get; init; }
    public string? Login { get; init; }
    public string? Name { get; init; }

    /// <summary>Whether <see cref="AccessToken"/> is an access token stored by <c>auth login --token</c> rather than a browser sign-in's.</summary>
    /// <remarks>Such a token is never refreshed, and the registry is asked what it is in each run, as with <c>PROTOSTAR_TOKEN</c> (ADR 0004).</remarks>
    public bool IsAccessToken { get; init; }

    /// <summary>True once the access token is within 30s of expiry (treat as needing refresh).</summary>
    [JsonIgnore]
    public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresAtUtc.AddSeconds(-30);
}
