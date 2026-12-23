using Duende.IdentityModel.OidcClient.Results;
using Protostar.Cli.Capture;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Auth;

/// <summary>
/// Production <see cref="IAccessTokenProvider"/>: reads the <see cref="ITokenStore"/> and refreshes an
/// expired access token through the registry's OIDC token endpoint.
/// </summary>
internal sealed class AccessTokenProvider : IAccessTokenProvider
{
    private readonly ITokenStore _tokens;

    private readonly IEnvironmentToken _environment;

    private readonly IAccessTokenCheck _check;

    private readonly IRegistryCapabilities _capabilities;

    public AccessTokenProvider(ITokenStore tokens, IEnvironmentToken environment, IAccessTokenCheck check, IRegistryCapabilities capabilities)
    {
        _tokens = tokens;
        _environment = environment;
        _check = check;
        _capabilities = capabilities;
    }

    /// <inheritdoc />
    public async Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken)
    {
        // Every command that talks to the registry comes here first and needs the folder later, for its ledgers if not for a
        // sign-in, so with nowhere to keep them it stops before anything is sent or written.
        _ = ProtostarPaths.ConfigDir();

        if (_environment.IsSet)
            return await _environment.GetSessionAsync(registry, cancellationToken);

        StoredToken? stored;
        try
        {
            stored = _tokens.Load(registry);
        }
        catch (CredentialsUnreadableException ex)
        {
            return new SessionLookup(SessionState.Unreadable, null) { Problem = ex.Message };
        }

        if (stored is null)
            return new SessionLookup(SessionState.None, null);
        if (stored.IsAccessToken)
            return await StoredAccessTokenAsync(registry, stored, cancellationToken);
        if (!stored.IsExpired)
            return new SessionLookup(SessionState.Current, stored);
        if (stored.RefreshToken is not { Length: > 0 })
            return new SessionLookup(SessionState.Expired, stored);

        // A hook never refreshes: its deadline could end the request while the registry rotates the token (cli#415). It skips as
        // for a registry it cannot reach, and the next command a person runs refreshes.
        if (HookRun.Active)
            return new SessionLookup(SessionState.RegistryUnreachable, stored);

        // The refresh is a POST, so a registry this protostar will not use is refused first (it throws; cli#372, cli#394).
        if ((await _capabilities.RequireAsync(registry, cancellationToken)).Failure == RegistryCheckFailure.Unreachable)
            return new SessionLookup(SessionState.RegistryUnreachable, stored);

        // One protostar at a time refreshes the stored sign-in, and one that waited reads what the other saved.
        using var held = await _tokens.LockAsync(TokenRefresh.LockWait, cancellationToken);
        if (held is null)
            return new SessionLookup(SessionState.RegistryUnreachable, stored);
        try
        {
            stored = _tokens.Load(registry);
        }
        catch (CredentialsUnreadableException ex)
        {
            return new SessionLookup(SessionState.Unreadable, null) { Problem = ex.Message };
        }

        if (stored is null)
            return new SessionLookup(SessionState.None, null);
        if (stored.IsAccessToken)
            return await StoredAccessTokenAsync(registry, stored, cancellationToken);
        if (!stored.IsExpired)
            return new SessionLookup(SessionState.Current, stored);
        if (stored.RefreshToken is not { Length: > 0 } refreshToken)
            return new SessionLookup(SessionState.Expired, stored);

        // Discovery is the next request to the registry, so it is where an unreachable registry shows. A token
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

        // invalid_grant above all: the registry ended the sign-in, and the command says to run `protostar auth login`.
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

    // Asked about in every run, as PROTOSTAR_TOKEN is: its machine, and whether it is read-only, come from the registry.
    private async Task<SessionLookup> StoredAccessTokenAsync(Uri registry, StoredToken stored, CancellationToken cancellationToken)
    {
        var check = await _check.CheckAsync(registry, stored.AccessToken, cancellationToken);
        return check.Failure switch
        {
            TokenCheckFailure.None => new SessionLookup(SessionState.Current, stored with { Login = check.Login ?? stored.Login }) { Token = check.Token },
            TokenCheckFailure.Unreachable => new SessionLookup(SessionState.RegistryUnreachable, stored) { Problem = check.Problem },
            TokenCheckFailure.Refused => new SessionLookup(SessionState.Expired, stored)
            {
                Problem = $"{check.Problem} Sign this machine in with a new one: create it with `protostar auth token create` on a machine that is signed in, then run `protostar auth login --token-stdin` here.",
            },
            _ => new SessionLookup(SessionState.Expired, stored) { Problem = check.Problem },
        };
    }
}
