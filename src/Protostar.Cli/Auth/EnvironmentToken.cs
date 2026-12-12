using System.Collections.Concurrent;
using Protostar.Cli.Registry;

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

    /// <summary>What the registry said the token is, once a lookup has succeeded; <c>null</c> before that.</summary>
    AccessTokenInfo? Current { get; }

    /// <summary>Asks the registry what the token is, once per process, and returns it as a session or why it cannot be used.</summary>
    /// <remarks>Never throws for an unreachable registry or an unusable value.</remarks>
    Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="IEnvironmentToken"/>.</summary>
internal sealed class EnvironmentToken : IEnvironmentToken
{
    private const string Prefix = "protostar_pat_";

    private readonly IRegistryCapabilities _capabilities;
    private readonly IAccessTokenApi _api;
    private readonly string? _value;
    private readonly ConcurrentDictionary<string, SessionLookup> _known = new(StringComparer.Ordinal);

    public EnvironmentToken(IRegistryCapabilities capabilities, IAccessTokenApi api)
        : this(capabilities, api, Environment.GetEnvironmentVariable(AuthConstants.TokenEnvVar))
    {
    }

    /// <summary>For tests: uses <paramref name="value"/> as the variable's value.</summary>
    internal EnvironmentToken(IRegistryCapabilities capabilities, IAccessTokenApi api, string? value)
    {
        _capabilities = capabilities;
        _api = api;
        _value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <inheritdoc />
    public bool IsSet => _value is not null;

    /// <inheritdoc />
    public AccessTokenInfo? Current { get; private set; }

    /// <inheritdoc />
    public async Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken)
    {
        // Checked before the value reaches a header: .NET's error for a malformed header value quotes the value.
        if (_value is null || !_value.StartsWith(Prefix, StringComparison.Ordinal) || !_value[Prefix.Length..].All(char.IsAsciiLetterOrDigit))
            return Unusable($"{AuthConstants.TokenEnvVar} does not hold a protostar access token; one starts with {Prefix}.");
        if (registry.Scheme == Uri.UriSchemeHttp && !registry.IsLoopback)
            return Unusable($"The access token was not sent to {RegistryEndpoint.CredentialKey(registry)}, because plain HTTP would show it to the network. Use an https:// registry URL.");

        var key = RegistryEndpoint.CredentialKey(registry);
        if (_known.TryGetValue(key, out var known))
            return known;

        // Strict: a registry from before access tokens answers a bare 401, which would read as a revoked token.
        var check = await _capabilities.RequireListedAsync(registry, cancellationToken, RegistryCapability.AccessTokens);
        if (check.Failure == RegistryCheckFailure.Unreachable)
            return Unreachable(null);
        if (!check.Ok)
            return Unusable(check.Detail!);

        var current = await _api.GetCurrentAccessTokenAsync(registry, _value, cancellationToken);
        if (current.Refused)
            return Unusable($"{current.Error} Create another with `protostar auth token create` on a machine that is signed in, and set {AuthConstants.TokenEnvVar} to it.");
        if (current.Token is not { } token)
            return Unreachable(current.Error);

        Current = token;
        return _known[key] = new SessionLookup(SessionState.Current, new StoredToken
        {
            Registry = key,
            AccessToken = _value,
            ExpiresAtUtc = token.ExpiresAt,
            Login = current.Login,
        })
        { FromEnvironment = true, Token = token };
    }

    private static SessionLookup Unusable(string problem) => new(SessionState.Expired, null) { FromEnvironment = true, Problem = problem };

    private static SessionLookup Unreachable(string? problem) => new(SessionState.RegistryUnreachable, null) { FromEnvironment = true, Problem = problem };
}
