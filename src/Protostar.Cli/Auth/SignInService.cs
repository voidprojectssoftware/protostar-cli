using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient;
using Duende.IdentityModel.OidcClient.Results;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Auth;

/// <summary>
/// Production <see cref="ISignInService"/>: OidcClient's Authorization Code + PKCE flow over a loopback redirect
/// (RFC 8252), with tokens kept in the <see cref="ITokenStore"/>.
/// </summary>
internal sealed class SignInService : ISignInService
{
    private readonly ITokenStore _tokens;
    private readonly IAccessTokenProvider _sessions;
    private readonly IDefaultRegistryStore _defaultRegistry;
    private readonly IAccessTokenCheck _check;
    private readonly IRegistryCapabilities _capabilities;

    public SignInService(
        ITokenStore tokens, IAccessTokenProvider sessions, IDefaultRegistryStore defaultRegistry, IAccessTokenCheck check, IRegistryCapabilities capabilities)
    {
        _tokens = tokens;
        _sessions = sessions;
        _defaultRegistry = defaultRegistry;
        _check = check;
        _capabilities = capabilities;
    }

    /// <inheritdoc />
    public async Task<SessionCheck> CheckAsync(Uri registry, CancellationToken cancellationToken)
    {
        var lookup = await _sessions.GetSessionAsync(registry, cancellationToken);
        if (lookup.State == SessionState.Unreadable)
            return new SessionCheck(registry, null, SessionVerification.Unreadable, null) { Problem = lookup.Problem };
        if (lookup.IsAccessToken)
        {
            // The lookup asked the registry about the token; userinfo is for browser sign-ins and refuses one.
            var verification = lookup.State switch
            {
                SessionState.Current => SessionVerification.Verified,
                SessionState.RegistryUnreachable => SessionVerification.Unreachable,
                _ => SessionVerification.Rejected,
            };
            return new SessionCheck(registry, lookup.Session, verification, lookup.Session?.Login)
            {
                FromEnvironment = lookup.FromEnvironment,
                Token = lookup.Token,
                Problem = lookup.Problem,
            };
        }

        if (lookup.Session is not { } stored)
            return new SessionCheck(registry, null, SessionVerification.NoSession, null);
        if (lookup.State == SessionState.RegistryUnreachable)
            return new SessionCheck(registry, stored, SessionVerification.Unreachable, stored.Login);

        // An access token was checked against /v1/meta above; a browser sign-in is too, so a registry on another API major, or
        // older than this protostar uses, is refused here (it throws), before sync or setup reach a step that writes (cli#394).
        if ((await _capabilities.RequireAsync(registry, cancellationToken)).Failure == RegistryCheckFailure.Unreachable)
            return new SessionCheck(registry, stored, SessionVerification.Unreachable, stored.Login);

        var (oidc, _) = await OidcClientFactory.CreateAsync(registry, browser: null, cancellationToken);
        if (oidc is null)
            return new SessionCheck(registry, stored, SessionVerification.Unreachable, stored.Login);

        UserInfoResult info;
        try
        {
            info = await oidc.GetUserInfoAsync(stored.AccessToken, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, registry);
            return new SessionCheck(registry, stored, SessionVerification.Unreachable, stored.Login);
        }

        if (info.IsError)
            return new SessionCheck(registry, stored, SessionVerification.Rejected, stored.Login);

        var login = info.Claims.FirstOrDefault(c => c.Type == "preferred_username")?.Value
            ?? info.Claims.FirstOrDefault(c => c.Type == "github_login")?.Value
            ?? stored.Login;
        return new SessionCheck(registry, stored, SessionVerification.Verified, login);
    }

    /// <inheritdoc />
    public async Task<SignInResult> SignInAsync(Uri registry, SignInOptions options, CancellationToken cancellationToken)
    {
        // Fails here when there is no folder to keep the session in, rather than after the browser.
        _ = ProtostarPaths.ConfigDir();

        RegistryMeta? meta;
        using (var client = new RegistryClient(registry))
        {
            try
            {
                meta = await client.GetMetaAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                RegistryEndpoint.NoteTimeout(ex, registry);
                return Fail(SignInFailure.RegistryUnreachable, ex.Message);
            }

            if (meta is null)
                return Fail(SignInFailure.NotARegistry, null);
            RelayCapabilityCache.Note(registry, meta);
            if (ApiCompatibility.Check(meta) is { } incompatibility)
                return Fail(SignInFailure.Incompatible, incompatibility);
            // Before the browser opens: a sign-in to a registry this protostar will not use is refused as every command is (cli#372).
            if (MinimumRegistry.Refusal(meta, registry) is { } outdated)
                throw new RegistryOutdatedException(outdated, registry);
        }

        var browser = new LoopbackBrowser(openBrowser: !options.NoBrowser, registry);
        var (oidc, discoveryError) = await OidcClientFactory.CreateAsync(registry, browser, cancellationToken);
        if (oidc is null)
            return Fail(SignInFailure.RegistryUnreachable, discoveryError);

        var request = new LoginRequest();
        // A provider hint lets the registry skip its chooser and forward straight to that provider.
        if (!string.IsNullOrWhiteSpace(options.Provider))
        {
            request.FrontChannelExtraParameters = new Parameters
            {
                new KeyValuePair<string, string>("identity_provider", options.Provider.Trim()),
            };
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : options.Timeout);

        // A second authorize request in the same visit, for protostar mcp's token (ADR 0007).
        (OidcClient Client, AuthorizeState State)? mcp = null;
        if (await OidcClientFactory.CreateAsync(registry, browser, cancellationToken, loadProfile: false) is ({ } mcpClient, _))
        {
            var parameters = new Parameters { new KeyValuePair<string, string>("resource", OidcClientFactory.McpResource(mcpClient)) };
            foreach (var extra in request.FrontChannelExtraParameters ?? [])
                parameters.Add(extra);
            var state = await mcpClient.PrepareLoginAsync(parameters, cancellationToken);
            if (!state.IsError)
            {
                browser.ThenSignIn(state.StartUrl);
                mcp = (mcpClient, state);
            }
        }

        LoginResult result;
        try
        {
            result = await oidc.LoginAsync(request, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!timeout.IsCancellationRequested)
        {
            // The browser came back, and then the registry did not answer the code exchange.
            RegistryEndpoint.NoteTimeout(ex, registry);
            return Fail(SignInFailure.RegistryUnreachable, ex.Message);
        }
        catch (OperationCanceledException)
        {
            return Fail(SignInFailure.TimedOut, null);
        }
        catch (HttpRequestException ex)
        {
            return Fail(SignInFailure.RegistryUnreachable, ex.Message);
        }

        if (result.IsError)
            return Fail(SignInFailure.Rejected, result.ErrorDescription is { Length: > 0 } d ? d : result.Error ?? "the registry rejected the sign-in.");

        // With LoadProfile enabled, OidcClient has already merged the userinfo claims (including the
        // custom github_login) onto the principal, so no extra round trip is needed.
        var user = result.User;
        var login = user?.FindFirst("preferred_username")?.Value ?? user?.FindFirst("github_login")?.Value;

        var saved = _tokens.Save(new StoredToken
        {
            Registry = RegistryEndpoint.CredentialKey(registry),
            AccessToken = result.AccessToken!,
            RefreshToken = result.RefreshToken,
            ExpiresAtUtc = result.AccessTokenExpiration,
            Subject = user?.FindFirst("sub")?.Value,
            Login = login,
            Name = user?.FindFirst("name")?.Value,
            Mcp = mcp is { } follow ? await McpSignInAsync(follow.Client, follow.State, browser.FollowUpCallback, cancellationToken) : null,
        }, replaceCorrupt: true) && _defaultRegistry.Save(registry);

        return saved
            ? new SignInResult(SignInFailure.None, null, registry, login)
            : Fail(SignInFailure.SaveFailed, null);

        SignInResult Fail(SignInFailure failure, string? detail) => new(failure, detail, registry, null);
    }

    // The token for /mcp from the follow-up callback, or null when it did not come back or the registry refused it: the API sign-in
    // stands without it, and protostar mcp says to sign in again.
    private static async Task<McpSignIn?> McpSignInAsync(OidcClient client, AuthorizeState state, string? callback, CancellationToken cancellationToken)
    {
        if (callback is null)
            return null;
        try
        {
            var result = await client.ProcessResponseAsync(callback, state, cancellationToken: cancellationToken);
            return result.IsError || string.IsNullOrEmpty(result.AccessToken)
                ? null
                : new McpSignIn { AccessToken = result.AccessToken, RefreshToken = result.RefreshToken, ExpiresAtUtc = result.AccessTokenExpiration };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<SignInResult> SignInWithTokenAsync(Uri registry, string value, CancellationToken cancellationToken)
    {
        _ = ProtostarPaths.ConfigDir();

        var check = await _check.CheckAsync(registry, value, cancellationToken);
        var failure = check.Failure switch
        {
            TokenCheckFailure.None => SignInFailure.None,
            TokenCheckFailure.Unreachable => SignInFailure.RegistryUnreachable,
            TokenCheckFailure.Incompatible => SignInFailure.Incompatible,
            _ => SignInFailure.Rejected,
        };
        if (failure != SignInFailure.None)
            return new SignInResult(failure, check.Problem, registry, null);

        var token = check.Token!;
        var saved = _tokens.Save(new StoredToken
        {
            Registry = RegistryEndpoint.CredentialKey(registry),
            AccessToken = value,
            ExpiresAtUtc = token.ExpiresAt,
            Login = check.Login,
            IsAccessToken = true,
        }, replaceCorrupt: true) && _defaultRegistry.Save(registry);

        return new SignInResult(saved ? SignInFailure.None : SignInFailure.SaveFailed, null, registry, check.Login) { Token = token };
    }
}
