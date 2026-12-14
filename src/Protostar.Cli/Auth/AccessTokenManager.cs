using Protostar.Cli.Registry;

namespace Protostar.Cli.Auth;

/// <summary>Creates, lists and revokes the user's access tokens, for <c>auth token</c>.</summary>
/// <remarks>
/// Needs a browser sign-in: the registry lets no access token manage tokens, so neither does this while one is in use, from
/// <c>PROTOSTAR_TOKEN</c> or stored by <c>auth login --token</c>.
/// </remarks>
internal interface IAccessTokenManager
{
    /// <summary>Creates a token that lives for <paramref name="lifetime"/>.</summary>
    Task<TokenResult<CreatedAccessToken>> CreateAsync(string? registry, string name, bool readOnly, TimeSpan lifetime, CancellationToken cancellationToken);

    /// <summary>The tokens that have not been revoked, expired ones included.</summary>
    Task<TokenResult<IReadOnlyList<AccessTokenInfo>>> ListAsync(string? registry, CancellationToken cancellationToken);

    /// <summary>Revokes the token named <paramref name="name"/>.</summary>
    Task<TokenResult<AccessTokenInfo>> RevokeAsync(string? registry, string name, CancellationToken cancellationToken);
}

/// <summary>The outcome of an <c>auth token</c> command.</summary>
/// <param name="Value">The result; <c>null</c> when <paramref name="Error"/> is set.</param>
/// <param name="Code">The stable <c>--json</c> error code.</param>
/// <param name="Error">What went wrong, for people.</param>
/// <param name="Registry">The registry asked; <c>null</c> when the URL was invalid.</param>
internal sealed record TokenResult<T>(T? Value, string? Code, string? Error, Uri? Registry)
    where T : class;

/// <summary>Production <see cref="IAccessTokenManager"/>.</summary>
internal sealed class AccessTokenManager : IAccessTokenManager
{
    private readonly IEnvironmentToken _environment;
    private readonly IAccessTokenProvider _sessions;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IAccessTokenApi _api;

    public AccessTokenManager(IEnvironmentToken environment, IAccessTokenProvider sessions, IRegistryCapabilities capabilities, IAccessTokenApi api)
    {
        _environment = environment;
        _sessions = sessions;
        _capabilities = capabilities;
        _api = api;
    }

    /// <inheritdoc />
    public Task<TokenResult<CreatedAccessToken>> CreateAsync(
        string? registry, string name, bool readOnly, TimeSpan lifetime, CancellationToken cancellationToken) =>
        RunAsync(registry, (url, session) => _api.CreateAccessTokenAsync(url, session, name, readOnly, lifetime, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<TokenResult<IReadOnlyList<AccessTokenInfo>>> ListAsync(string? registry, CancellationToken cancellationToken) =>
        RunAsync(registry, (url, session) => _api.ListAccessTokensAsync(url, session, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<TokenResult<AccessTokenInfo>> RevokeAsync(string? registry, string name, CancellationToken cancellationToken) =>
        RunAsync(registry, async (url, session) =>
        {
            var listed = await _api.ListAccessTokensAsync(url, session, cancellationToken);
            if (!listed.Ok)
                return ApiResult<AccessTokenInfo>.Fail(listed.Error!);
            if (listed.Value!.FirstOrDefault(t => t.Name == name) is not { } token)
                return ApiResult<AccessTokenInfo>.Fail($"You have no access token named '{name}'. `protostar auth token list` shows them.");
            var revoked = await _api.RevokeAccessTokenAsync(url, session, token.Id, cancellationToken);
            return revoked.Ok ? ApiResult<AccessTokenInfo>.Success(token) : ApiResult<AccessTokenInfo>.Fail(revoked.Error!);
        }, cancellationToken);

    private async Task<TokenResult<T>> RunAsync<T>(string? registryOption, Func<Uri, string, Task<ApiResult<T>>> call, CancellationToken cancellationToken)
        where T : class
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException ex)
        {
            return new TokenResult<T>(null, "invalid_registry", ex.Message, null);
        }

        TokenResult<T> Fail(string code, string error) => new(null, code, error, registry);

        if (_environment.IsSet)
            return Fail("access_token_in_use", $"An access token cannot manage access tokens, and {AuthConstants.TokenEnvVar} is set. Run this on a machine that is signed in, or unset it.");

        var authority = RegistryEndpoint.CredentialKey(registry);
        var lookup = await _sessions.GetSessionAsync(registry, cancellationToken);
        if (lookup.IsAccessToken)
            return Fail("access_token_in_use", $"An access token cannot manage access tokens, and this machine is signed in to {authority} with one. Run this on a machine signed in through the browser.");
        switch (lookup.State)
        {
            case SessionState.None:
                return Fail("not_signed_in", $"Not signed in to {authority}. Run `protostar auth login` first.");
            case SessionState.Expired:
                return Fail("session_expired", $"Your session for {authority} has expired. Run `protostar auth login` again.");
            case SessionState.RegistryUnreachable:
                return Fail("registry_unreachable", $"Could not reach the registry at {authority}.");
            case SessionState.Unreadable:
                return Fail("session_expired", lookup.Problem!);
        }

        var check = await _capabilities.RequireListedAsync(registry, cancellationToken, RegistryCapability.AccessTokens);
        if (check.Failure == RegistryCheckFailure.Unreachable)
            return Fail("registry_unreachable", $"Could not reach the registry at {authority}.");
        if (!check.Ok)
            return Fail("registry_incompatible", check.Detail!);

        var result = await call(registry, lookup.Session!.AccessToken);
        return result.Ok ? new TokenResult<T>(result.Value, null, null, registry) : Fail("refused", result.Error!);
    }
}
