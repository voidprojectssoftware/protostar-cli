using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient.Results;
using Protostar.Cli.Capture;

namespace Protostar.Cli.Auth;

/// <summary>Supplies the bearer token <c>protostar mcp</c> sends to the registry's MCP endpoint.</summary>
/// <remarks>
/// Registry ADR 0007: an access token (<c>PROTOSTAR_TOKEN</c>, or one stored by <c>auth login --token</c>) is accepted at <c>/mcp</c>
/// and sent as it is. A browser sign-in's API token is not: <c>/mcp</c> accepts only a token issued with
/// <c>resource=&lt;registry&gt;/mcp</c>, which <c>auth login</c> gets in the same browser visit (<see cref="StoredToken.Mcp"/>).
/// </remarks>
internal interface IMcpTokenProvider
{
    /// <summary>The token for <c>/mcp</c> at <paramref name="registry"/>, refreshed first when it has expired.</summary>
    /// <remarks>Never throws for an unreachable registry; the lookup says why there is no token instead.</remarks>
    Task<McpTokenLookup> GetAsync(Uri registry, CancellationToken cancellationToken);
}

/// <summary>A token for the MCP endpoint, or why there is none.</summary>
/// <param name="Token">The bearer token, or <c>null</c>.</param>
/// <param name="Problem">Why there is no token, for people; <c>null</c> when there is one.</param>
/// <param name="ExpiresAtUtc">When a browser sign-in's token expires; <c>null</c> for an access token, which the registry is asked about instead.</param>
/// <param name="Refreshed">Whether the token was just refreshed with <c>resource=&lt;registry&gt;/mcp</c>.</param>
internal sealed record McpTokenLookup(string? Token, string? Problem, DateTimeOffset? ExpiresAtUtc = null, bool Refreshed = false);

/// <summary>Production <see cref="IMcpTokenProvider"/>: the session's access token, or the browser sign-in's token for <c>/mcp</c>.</summary>
internal sealed class McpTokenProvider : IMcpTokenProvider
{
    /// <summary>What a browser sign-in without a token for <c>/mcp</c> is told: it is from before the CLI asked for one, or it expired.</summary>
    internal const string SignInAgain =
        "This machine's sign-in has no token for the registry's MCP endpoint. Run `protostar auth login` again to get one, then restart your agent.";

    // Why there is no token when the registry could not be asked for one, or a hook left the asking to the next command.
    private const string Unreachable = "Could not reach the registry to renew the MCP endpoint's token.";

    private readonly IAccessTokenProvider _sessions;
    private readonly ITokenStore _tokens;

    public McpTokenProvider(IAccessTokenProvider sessions, ITokenStore tokens)
    {
        _sessions = sessions;
        _tokens = tokens;
    }

    /// <inheritdoc />
    public async Task<McpTokenLookup> GetAsync(Uri registry, CancellationToken cancellationToken)
    {
        var lookup = await _sessions.GetSessionAsync(registry, cancellationToken);
        if (lookup.State == SessionState.None)
            return new McpTokenLookup(null, "Not signed in. Run `protostar auth login`, then restart your agent.");
        if (lookup.IsAccessToken)
        {
            return lookup is { State: SessionState.Current, Session: { } session }
                ? new McpTokenLookup(session.AccessToken, null)
                : new McpTokenLookup(null, lookup.Problem ?? "The registry refused this machine's access token.");
        }

        if (lookup.Session is not { } stored)
            return new McpTokenLookup(null, lookup.Problem ?? SignInAgain);
        if (stored.Mcp is { IsExpired: false } current)
            return new McpTokenLookup(current.AccessToken, null, current.ExpiresAtUtc);

        // A hook never refreshes (cli#415): the next command a person runs does.
        if (HookRun.Active)
            return new McpTokenLookup(null, Unreachable);

        // One protostar at a time refreshes the stored sign-in, and one that waited reads what the other saved.
        using var held = await _tokens.LockAsync(TokenRefresh.LockWait, cancellationToken);
        if (held is null)
            return new McpTokenLookup(null, Unreachable);
        try
        {
            stored = _tokens.Load(registry) ?? stored;
        }
        catch (CredentialsUnreadableException ex)
        {
            return new McpTokenLookup(null, ex.Message);
        }

        if (stored.Mcp is { IsExpired: false } refreshedMeanwhile)
            return new McpTokenLookup(refreshedMeanwhile.AccessToken, null, refreshedMeanwhile.ExpiresAtUtc);

        // An expired token for /mcp is renewed with its own refresh token. A sign-in from before the CLI asked for one has none,
        // so the session's own refresh token is offered with the resource instead: a registry that issued it without one refuses
        // (invalid_target) and leaves it usable, and the person is told to sign in again.
        var ownRefresh = stored.Mcp?.RefreshToken is { Length: > 0 };
        if ((ownRefresh ? stored.Mcp!.RefreshToken : stored.RefreshToken) is not { Length: > 0 } refreshToken)
            return new McpTokenLookup(null, SignInAgain);

        var (oidc, error) = await OidcClientFactory.CreateAsync(registry, browser: null, cancellationToken, loadProfile: false);
        if (oidc is null)
            return new McpTokenLookup(null, $"Could not reach the registry to renew the MCP endpoint's token: {error}");

        // RFC 8707: the refresh names the resource, so the new token is for /mcp.
        RefreshTokenResult refreshed;
        try
        {
            refreshed = await oidc.RefreshTokenAsync(
                refreshToken,
                new Parameters { new KeyValuePair<string, string>("resource", OidcClientFactory.McpResource(oidc)) },
                scope: null,
                cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, registry);
            return new McpTokenLookup(null, Unreachable);
        }

        if (refreshed.IsError || string.IsNullOrEmpty(refreshed.AccessToken))
            return new McpTokenLookup(null, SignInAgain);

        var rotated = string.IsNullOrEmpty(refreshed.RefreshToken) ? refreshToken : refreshed.RefreshToken;
        var renewed = new McpSignIn
        {
            AccessToken = refreshed.AccessToken,
            RefreshToken = ownRefresh ? rotated : null,
            ExpiresAtUtc = refreshed.AccessTokenExpiration,
        };

        // Saved over the stored session read under the lock. When the session's own refresh token was used, the one that came
        // back replaces it, since a refresh token is good for one use only.
        _tokens.Save(ownRefresh ? stored with { Mcp = renewed } : stored with { Mcp = renewed, RefreshToken = rotated });
        return new McpTokenLookup(renewed.AccessToken, null, renewed.ExpiresAtUtc, Refreshed: true);
    }
}
