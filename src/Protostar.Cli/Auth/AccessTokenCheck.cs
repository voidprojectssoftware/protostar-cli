using System.Collections.Concurrent;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Auth;

/// <summary>Asks the registry what an access token is, for <c>PROTOSTAR_TOKEN</c>, a token stored by <c>auth login --token</c>, and that sign-in.</summary>
/// <remarks>
/// The one place a token's value is checked and sent, so all three refuse the same values in the same way and never quote one.
/// Its machine is the token's own (registry ADR 0006), so <see cref="Current"/> is what <see cref="Sessions.MachineIdentity"/>
/// reports once a command has looked up its session.
/// </remarks>
internal interface IAccessTokenCheck
{
    /// <summary>The access token in use in this run, once the registry has described it; <c>null</c> before that and with a browser sign-in.</summary>
    AccessTokenInfo? Current { get; }

    /// <summary>Asks <paramref name="registry"/> about <paramref name="value"/>, once per process for each registry and value.</summary>
    /// <remarks>Never throws for an unreachable registry or an unusable value. A failure is not kept, so the next check asks again.</remarks>
    Task<TokenCheck> CheckAsync(Uri registry, string value, CancellationToken cancellationToken);
}

/// <summary>Why an access token cannot be used.</summary>
internal enum TokenCheckFailure
{
    /// <summary>The registry accepted it.</summary>
    None,

    /// <summary>The value is not shaped like a protostar access token, so it was not sent.</summary>
    NotAToken,

    /// <summary>The registry URL is plain HTTP to another machine, so it was not sent.</summary>
    PlainHttp,

    /// <summary>The registry is too old for access tokens, or speaks another API.</summary>
    Incompatible,

    /// <summary>The registry refused it: revoked, expired or unknown, which it does not tell apart.</summary>
    Refused,

    /// <summary>The registry did not answer, or not usably.</summary>
    Unreachable,
}

/// <summary>What the registry said about an access token.</summary>
/// <param name="Failure">Why it cannot be used, or <see cref="TokenCheckFailure.None"/>.</param>
/// <param name="Problem">Why, for people, never with the value; <c>null</c> for <see cref="TokenCheckFailure.None"/>.</param>
/// <param name="Token">The token, when the registry accepted it.</param>
/// <param name="Login">The login of the user it acts as, when the registry accepted it.</param>
internal sealed record TokenCheck(TokenCheckFailure Failure, string? Problem, AccessTokenInfo? Token, string? Login);

/// <summary>Production <see cref="IAccessTokenCheck"/>.</summary>
internal sealed class AccessTokenCheck : IAccessTokenCheck
{
    /// <summary>What every protostar access token starts with.</summary>
    public const string Prefix = "protostar_pat_";

    private readonly IRegistryCapabilities _capabilities;
    private readonly IAccessTokenApi _api;
    private readonly ConcurrentDictionary<(string Registry, string Value), TokenCheck> _known = new();

    public AccessTokenCheck(IRegistryCapabilities capabilities, IAccessTokenApi api)
    {
        _capabilities = capabilities;
        _api = api;
    }

    /// <inheritdoc />
    public AccessTokenInfo? Current { get; private set; }

    /// <summary>Whether, in this run, an access token was not a token at all or the registry refused it.</summary>
    /// <remarks>
    /// What <see cref="Sessions.SessionsJson.ErrorObject"/> reads to call the failure <c>invalid_token</c> rather than
    /// <c>session_expired</c> (cli#326): an access token has no session to expire, and is never refreshed. It is the one
    /// process-wide fact here, because the commands' failure enums carry only "the sign-in cannot be used", and the code is
    /// decided once, where the error object is made, rather than in each of them.
    /// </remarks>
    public static bool Unusable { get; private set; }

    /// <summary>Whether <paramref name="value"/> is shaped like a protostar access token.</summary>
    /// <remarks>Checked before the value reaches a header: .NET's error for a malformed header value quotes the value.</remarks>
    public static bool IsShapedLikeOne(string value) =>
        value.StartsWith(Prefix, StringComparison.Ordinal) && value.Length > Prefix.Length && value[Prefix.Length..].All(char.IsAsciiLetterOrDigit);

    /// <inheritdoc />
    public async Task<TokenCheck> CheckAsync(Uri registry, string value, CancellationToken cancellationToken)
    {
        var authority = RegistryEndpoint.CredentialKey(registry);
        if (!IsShapedLikeOne(value))
            return Fail(TokenCheckFailure.NotAToken, $"That is not a protostar access token; one starts with {Prefix}.");
        if (registry.Scheme == Uri.UriSchemeHttp && !registry.IsLoopback)
            return Fail(TokenCheckFailure.PlainHttp, $"The access token was not sent to {authority}, because plain HTTP would show it to the network. Use an https:// registry URL.");

        if (_known.TryGetValue((authority, value), out var known))
            return Remember(known);

        // Strict: a registry from before access tokens answers a bare 401, which would read as a revoked token.
        var check = await _capabilities.RequireListedAsync(registry, cancellationToken, RegistryCapability.AccessTokens);
        if (check.Failure == RegistryCheckFailure.Unreachable)
            return Fail(TokenCheckFailure.Unreachable, $"Could not reach the registry at {authority}.");
        if (!check.Ok)
            return Fail(TokenCheckFailure.Incompatible, check.Detail!);

        var current = await _api.GetCurrentAccessTokenAsync(registry, value, cancellationToken);
        if (current.Refused)
            return Fail(TokenCheckFailure.Refused, current.Error);
        if (current.Token is not { } token)
            return Fail(TokenCheckFailure.Unreachable, current.Error);

        return Remember(_known[(authority, value)] = new TokenCheck(TokenCheckFailure.None, null, token, current.Login));
    }

    private TokenCheck Remember(TokenCheck check)
    {
        Current = check.Token;
        return check;
    }

    private static TokenCheck Fail(TokenCheckFailure failure, string? problem)
    {
        if (failure is TokenCheckFailure.NotAToken or TokenCheckFailure.Refused)
            Unusable = true;
        return new(failure, problem, null, null);
    }
}
