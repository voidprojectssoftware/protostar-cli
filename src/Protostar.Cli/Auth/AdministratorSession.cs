using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient;
using Duende.IdentityModel.OidcClient.Results;
using Protostar.Cli.Administration;
using Protostar.Cli.Capture;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Auth;

/// <summary>Keeps the administrator's sign-in, with the scope <c>registry:admin</c>, beside the everyday one (registry ADR 0021).</summary>
/// <remarks>
/// The one place that reads or writes <see cref="StoredToken.Administrator"/>. Its token is for <c>protostar registry</c> alone: every other
/// command gets the everyday sign-in from <see cref="IAccessTokenProvider"/>, which never hands this one out, so nothing a hook, a sync or
/// <c>protostar mcp</c> does can administer. Like <see cref="ISignInService"/> it returns data only, except for the sign-in URL, which
/// <see cref="LoopbackBrowser"/> prints while it waits.
/// </remarks>
internal interface IAdministratorSession
{
    /// <summary>The administrator's access token for <paramref name="registry"/>: the one kept, refreshed when it expired, or a new sign-in.</summary>
    /// <param name="registry">The registry, which this machine is signed in to through the browser.</param>
    /// <param name="signIn">How to sign in when nothing kept can be used; <c>null</c> when no one is there to, which fails with <see cref="AdministratorSignInFailure.SignInNeeded"/>.</param>
    /// <param name="fresh">Sign in again even when a token is kept, as after the registry refused it.</param>
    /// <param name="cancellationToken">Cancels the refresh or the sign-in.</param>
    Task<AdministratorToken> GetAsync(Uri registry, SignInOptions? signIn, bool fresh, CancellationToken cancellationToken);

    /// <summary>Forgets the administrator's sign-in for <paramref name="registry"/>, keeping the everyday one, as when the account stopped administering.</summary>
    void Forget(Uri registry);
}

/// <summary>Why there is no administrator's token.</summary>
internal enum AdministratorSignInFailure
{
    None,

    /// <summary>This machine has no browser sign-in to the registry to keep it beside.</summary>
    NotSignedIn,

    /// <summary>This machine is signed in with an access token, which can never administer.</summary>
    AccessToken,

    /// <summary>The credential store could not be read or written; the detail says why.</summary>
    Credentials,

    /// <summary>None is kept and no one is there to sign in through a browser.</summary>
    SignInNeeded,

    /// <summary>The registry answered the sign-in with <c>access_denied</c>: the account does not administer it.</summary>
    NotAnAdministrator,

    /// <summary>The browser signed in as another account than this machine's.</summary>
    OtherAccount,

    /// <summary>The registry did not answer.</summary>
    RegistryUnreachable,

    /// <summary>The browser sign-in was not completed in time.</summary>
    TimedOut,

    /// <summary>The registry refused the sign-in for another reason; the detail says why.</summary>
    Rejected,
}

/// <summary>The administrator's access token, or why there is none.</summary>
/// <param name="AccessToken">The token, to send only with an administration request; <c>null</c> when <paramref name="Failure"/> is set.</param>
/// <param name="Failure">Why there is none.</param>
/// <param name="Detail">What the registry or the store said, for people.</param>
/// <param name="SignedIn">Whether a browser sign-in made it just now, rather than one kept.</param>
internal sealed record AdministratorToken(string? AccessToken, AdministratorSignInFailure Failure, string? Detail, bool SignedIn = false)
{
    public bool Ok => Failure == AdministratorSignInFailure.None;

    public static AdministratorToken Fail(AdministratorSignInFailure failure, string? detail = null) => new(null, failure, detail);
}

/// <summary>Production <see cref="IAdministratorSession"/>: the browser sign-in of <see cref="SignInService"/>, for <see cref="AuthConstants.AdministratorScopes"/>.</summary>
internal sealed class AdministratorSession : IAdministratorSession
{
    private readonly ITokenStore _tokens;

    public AdministratorSession(ITokenStore tokens) => _tokens = tokens;

    /// <inheritdoc />
    public async Task<AdministratorToken> GetAsync(Uri registry, SignInOptions? signIn, bool fresh, CancellationToken cancellationToken)
    {
        StoredToken? stored;
        try
        {
            stored = _tokens.Load(registry);
        }
        catch (CredentialsUnreadableException ex)
        {
            return AdministratorToken.Fail(AdministratorSignInFailure.Credentials, ex.Message);
        }

        if (stored is null)
            return AdministratorToken.Fail(AdministratorSignInFailure.NotSignedIn);
        if (stored.IsAccessToken)
            return AdministratorToken.Fail(AdministratorSignInFailure.AccessToken);

        if (!fresh && stored.Administrator is { } kept)
        {
            if (!kept.IsExpired)
                return new AdministratorToken(kept.AccessToken, AdministratorSignInFailure.None, null);
            if (await RefreshAsync(registry, stored, kept, cancellationToken) is { } refreshed)
                return refreshed;
        }

        return signIn is null
            ? AdministratorToken.Fail(AdministratorSignInFailure.SignInNeeded)
            : await SignInAsync(registry, stored, signIn, cancellationToken);
    }

    /// <inheritdoc />
    public void Forget(Uri registry)
    {
        try
        {
            if (_tokens.Load(registry) is { Administrator: not null } stored)
                _tokens.Save(stored with { Administrator = null });
        }
        catch (CredentialsUnreadableException)
        {
            // Nothing could be read, so nothing is forgotten; the registry refuses the token anyway.
        }
    }

    // The kept sign-in renewed, or null when the registry would not renew it, so a browser sign-in follows.
    private async Task<AdministratorToken?> RefreshAsync(Uri registry, StoredToken stored, AdministratorSignIn kept, CancellationToken cancellationToken)
    {
        if (kept.RefreshToken is not { Length: > 0 })
            return null;

        // A hook never refreshes (cli#415); none reaches here, and none ever should.
        if (HookRun.Active)
            return AdministratorToken.Fail(AdministratorSignInFailure.RegistryUnreachable);

        // One protostar at a time refreshes the stored sign-in, and one that waited reads what the other saved.
        using var held = await _tokens.LockAsync(TokenRefresh.LockWait, cancellationToken);
        if (held is null)
            return AdministratorToken.Fail(AdministratorSignInFailure.RegistryUnreachable);
        try
        {
            stored = _tokens.Load(registry) ?? stored;
        }
        catch (CredentialsUnreadableException ex)
        {
            return AdministratorToken.Fail(AdministratorSignInFailure.Credentials, ex.Message);
        }

        if (stored.Administrator is not { } latest)
            return null;
        if (!latest.IsExpired)
            return new AdministratorToken(latest.AccessToken, AdministratorSignInFailure.None, null);
        if (latest.RefreshToken is not { Length: > 0 } refreshToken)
            return null;

        var (oidc, error) = await OidcClientFactory.CreateAsync(registry, browser: null, cancellationToken, scope: AuthConstants.AdministratorScopes);
        if (oidc is null)
            return AdministratorToken.Fail(AdministratorSignInFailure.RegistryUnreachable, error);

        RefreshTokenResult refreshed;
        try
        {
            refreshed = await oidc.RefreshTokenAsync(refreshToken, backChannelParameters: null, scope: null, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, registry);
            return AdministratorToken.Fail(AdministratorSignInFailure.RegistryUnreachable, ex.Message);
        }

        if (refreshed.IsError || string.IsNullOrEmpty(refreshed.AccessToken))
            return null;

        var renewed = new AdministratorSignIn
        {
            AccessToken = refreshed.AccessToken,
            RefreshToken = string.IsNullOrEmpty(refreshed.RefreshToken) ? refreshToken : refreshed.RefreshToken,
            ExpiresAtUtc = refreshed.AccessTokenExpiration,
        };
        // Not saved is not fatal: the token works for this run, and the next one refreshes again.
        _tokens.Save(stored with { Administrator = renewed });
        return new AdministratorToken(renewed.AccessToken, AdministratorSignInFailure.None, null);
    }

    private async Task<AdministratorToken> SignInAsync(Uri registry, StoredToken stored, SignInOptions options, CancellationToken cancellationToken)
    {
        var browser = new LoopbackBrowser(openBrowser: !options.NoBrowser, registry, AdministrationPresenter.SignInReason);
        var (oidc, discoveryError) = await OidcClientFactory.CreateAsync(registry, browser, cancellationToken, scope: AuthConstants.AdministratorScopes);
        if (oidc is null)
            return AdministratorToken.Fail(AdministratorSignInFailure.RegistryUnreachable, discoveryError);

        var request = new LoginRequest();
        if (!string.IsNullOrWhiteSpace(options.Provider))
            request.FrontChannelExtraParameters = new Parameters { new KeyValuePair<string, string>("identity_provider", options.Provider.Trim()) };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : options.Timeout);

        LoginResult result;
        try
        {
            result = await oidc.LoginAsync(request, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!timeout.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, registry);
            return AdministratorToken.Fail(AdministratorSignInFailure.RegistryUnreachable, ex.Message);
        }
        catch (OperationCanceledException)
        {
            return AdministratorToken.Fail(AdministratorSignInFailure.TimedOut);
        }
        catch (HttpRequestException ex)
        {
            return AdministratorToken.Fail(AdministratorSignInFailure.RegistryUnreachable, ex.Message);
        }

        // Registry ADR 0021: an account that does not administer the registry is sent back with access_denied and no code.
        if (result.IsError)
        {
            return result.Error == "access_denied"
                ? AdministratorToken.Fail(AdministratorSignInFailure.NotAnAdministrator, result.ErrorDescription)
                : AdministratorToken.Fail(AdministratorSignInFailure.Rejected, result.ErrorDescription is { Length: > 0 } d ? d : result.Error);
        }

        // The browser may be signed in to the registry as someone else: their right to administer is not this machine's to keep.
        var subject = result.User?.FindFirst("sub")?.Value;
        if (stored.Subject is { } everyday && subject != everyday)
        {
            var login = result.User?.FindFirst("preferred_username")?.Value ?? result.User?.FindFirst("github_login")?.Value;
            return AdministratorToken.Fail(AdministratorSignInFailure.OtherAccount, login);
        }

        var signedIn = new AdministratorSignIn
        {
            AccessToken = result.AccessToken!,
            RefreshToken = result.RefreshToken,
            ExpiresAtUtc = result.AccessTokenExpiration,
        };
        // Read again, so a refresh of the everyday sign-in while the browser was open is kept.
        StoredToken current;
        try
        {
            current = _tokens.Load(registry) ?? stored;
        }
        catch (CredentialsUnreadableException ex)
        {
            return AdministratorToken.Fail(AdministratorSignInFailure.Credentials, ex.Message);
        }

        // Not kept is not fatal: the token works for this command, and the next one signs in again.
        var kept = _tokens.Save(current with { Administrator = signedIn });
        return new AdministratorToken(signedIn.AccessToken, AdministratorSignInFailure.None, kept ? null : AdministrationPresenter.NotKept, SignedIn: true);
    }
}
