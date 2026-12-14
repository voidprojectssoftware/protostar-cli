namespace Protostar.Cli.Auth;

/// <summary>The access token in <c>PROTOSTAR_TOKEN</c>, which is used instead of any stored session when it is set.</summary>
/// <remarks>
/// For a machine without a browser, such as a container (registry ADR 0006). It is never written to disk, never refreshed
/// and never printed. Its machine is the token's own, so every container that uses one token is one machine.
/// </remarks>
internal interface IEnvironmentToken
{
    /// <summary>Whether the variable holds anything; a blank value counts as not set.</summary>
    bool IsSet { get; }

    /// <summary>Asks the registry what the token is, once per process, and returns it as a session or why it cannot be used.</summary>
    /// <remarks>Never throws for an unreachable registry or an unusable value.</remarks>
    Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="IEnvironmentToken"/>.</summary>
internal sealed class EnvironmentToken : IEnvironmentToken
{
    private readonly IAccessTokenCheck _check;
    private readonly string? _value;

    public EnvironmentToken(IAccessTokenCheck check)
        : this(check, Environment.GetEnvironmentVariable(AuthConstants.TokenEnvVar))
    {
    }

    /// <summary>For tests: uses <paramref name="value"/> as the variable's value.</summary>
    internal EnvironmentToken(IAccessTokenCheck check, string? value)
    {
        _check = check;
        _value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <inheritdoc />
    public bool IsSet => _value is not null;

    /// <summary>Whether <c>PROTOSTAR_TOKEN</c> is set to something that is not shaped like a protostar access token at all.</summary>
    /// <remarks>
    /// Such a value is used in place of any stored sign-in and can never work, so every sign-in failure of the process is
    /// this one; <see cref="Sessions.SessionsJson.ErrorObject"/> reads it to give the failure its own error code.
    /// </remarks>
    public static bool HoldsNoToken =>
        Environment.GetEnvironmentVariable(AuthConstants.TokenEnvVar) is { } value && !string.IsNullOrWhiteSpace(value) &&
        !AccessTokenCheck.IsShapedLikeOne(value.Trim());

    /// <inheritdoc />
    public async Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken)
    {
        if (_value is null)
            return Unusable(NotAToken);

        var check = await _check.CheckAsync(registry, _value, cancellationToken);
        switch (check.Failure)
        {
            case TokenCheckFailure.None:
                return new SessionLookup(SessionState.Current, new StoredToken
                {
                    Registry = RegistryEndpoint.CredentialKey(registry),
                    AccessToken = _value,
                    ExpiresAtUtc = check.Token!.ExpiresAt,
                    Login = check.Login,
                })
                { FromEnvironment = true, Token = check.Token };
            case TokenCheckFailure.Unreachable:
                return new SessionLookup(SessionState.RegistryUnreachable, null) { FromEnvironment = true, Problem = check.Problem };
            case TokenCheckFailure.NotAToken:
                return Unusable(NotAToken);
            case TokenCheckFailure.Refused:
                return Unusable($"{check.Problem} Create another with `protostar auth token create` on a machine that is signed in, and set {AuthConstants.TokenEnvVar} to it.");
            default:
                return Unusable(check.Problem!);
        }
    }

    private static string NotAToken => $"{AuthConstants.TokenEnvVar} does not hold a protostar access token; one starts with {AccessTokenCheck.Prefix}.";

    private static SessionLookup Unusable(string problem) => new(SessionState.Expired, null) { FromEnvironment = true, Problem = problem };
}
