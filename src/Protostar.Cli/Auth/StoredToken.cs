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

    /// <summary>The browser sign-in's token for the registry's MCP endpoint, or <c>null</c> when it has none.</summary>
    /// <remarks>
    /// The registry's HTTP API refuses a token issued for a resource, and <c>/mcp</c> accepts only one issued for it (registry ADR 0007),
    /// so one browser visit signs in twice: once for the API (<see cref="AccessToken"/>) and once with <c>resource=&lt;registry&gt;/mcp</c>.
    /// A session signed in before that has none. Never set for an access token,
    /// which the registry accepts in both places.
    /// </remarks>
    public McpSignIn? Mcp { get; init; }

    /// <summary>The administrator's sign-in, with the scope <c>registry:admin</c>, or <c>null</c> until an administration command made one.</summary>
    /// <remarks>
    /// Registry ADR 0021: administering needs a sign-in of its own, so that nothing the everyday one does (commands, hooks, <c>protostar mcp</c>)
    /// can administer. Only <see cref="AdministratorSession"/> reads it, for <c>protostar registry</c>; <see cref="AccessToken"/> is never sent
    /// there, and this is never sent anywhere else. Kept in this record so it is stored, protected and removed by <c>auth logout</c> with the
    /// everyday one, and a new sign-in, perhaps as someone else, drops it.
    /// </remarks>
    public AdministratorSignIn? Administrator { get; init; }

    /// <summary>True once the access token is within 30s of expiry (treat as needing refresh).</summary>
    [JsonIgnore]
    public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresAtUtc.AddSeconds(-30);
}

/// <summary>A browser sign-in's tokens with the scope <c>registry:admin</c>, used only by <c>protostar registry</c> (registry ADR 0021).</summary>
internal sealed record AdministratorSignIn
{
    public required string AccessToken { get; init; }
    public string? RefreshToken { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }

    /// <summary>True once the access token is within 30s of expiry (treat as needing refresh).</summary>
    [JsonIgnore]
    public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresAtUtc.AddSeconds(-30);
}

/// <summary>A browser sign-in's tokens for the registry's MCP endpoint, whose audience is <c>&lt;registry&gt;/mcp</c>.</summary>
internal sealed record McpSignIn
{
    public required string AccessToken { get; init; }
    public string? RefreshToken { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }

    /// <summary>True once the access token is within 30s of expiry (treat as needing refresh).</summary>
    [JsonIgnore]
    public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresAtUtc.AddSeconds(-30);
}
