using Duende.IdentityModel.OidcClient.Results;

namespace Protostar.Cli.Auth;

/// <summary>
/// Production <see cref="IAccessTokenProvider"/>: reads the <see cref="ITokenStore"/> and refreshes an
/// expired access token through the registry's OIDC token endpoint.
/// </summary>
internal sealed class AccessTokenProvider : IAccessTokenProvider
{
    private readonly ITokenStore _tokens;

    private readonly IEnvironmentToken _environment;

    public AccessTokenProvider(ITokenStore tokens, IEnvironmentToken environment)
    {
        _tokens = tokens;
        _environment = environment;
    }

    /// <inheritdoc />
    public async Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken)
    {
        // Every command that talks to the registry comes here first and needs the folder later, for its ledgers if not for a
        // sign-in, so with nowhere to keep them it stops before anything is sent or written.
        _ = ProtostarPaths.ConfigDir();

        if (_environment.IsSet)
            return await _environment.GetSessionAsync(registry, cancellationToken);

        var stored = _tokens.Load(registry);
        if (stored is null)
            return new SessionLookup(SessionState.None, null);
        if (!stored.IsExpired)
            return new SessionLookup(SessionState.Current, stored);
        if (stored.RefreshToken is not { Length: > 0 } refreshToken)
            return new SessionLookup(SessionState.Expired, stored);

        // Discovery is the first request to the registry, so it is where an unreachable registry shows. A token
        // request that fails after it is not thrown either, unless it timed out: OidcClient returns it as an error result.
        var (oidc, _) = await OidcClientFactory.CreateAsync(registry, browser: null, cancellationToken);
        if (oidc is null)
            return new SessionLookup(SessionState.RegistryUnreachable, stored);

        RefreshTokenResult refreshed;
        try
        {
            refreshed = await oidc.RefreshTokenAsync(refreshToken, backChannelParameters: null, scope: null, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, registry);
            return new SessionLookup(SessionState.RegistryUnreachable, stored);
        }

        if (refreshed.IsError || string.IsNullOrEmpty(refreshed.AccessToken))
            return new SessionLookup(SessionState.Expired, stored);

        stored = stored with
        {
            AccessToken = refreshed.AccessToken,
            RefreshToken = string.IsNullOrEmpty(refreshed.RefreshToken) ? stored.RefreshToken : refreshed.RefreshToken,
            ExpiresAtUtc = refreshed.AccessTokenExpiration,
        };
        _tokens.Save(stored);
        return new SessionLookup(SessionState.Current, stored);
    }
}
