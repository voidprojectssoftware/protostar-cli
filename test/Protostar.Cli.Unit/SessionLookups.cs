using Protostar.Cli.Auth;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Unit;

/// <summary>Builds the <see cref="SessionLookup"/> a fake <see cref="IAccessTokenProvider"/> returns.</summary>
internal static class SessionLookups
{
    /// <summary>What the real provider returns for <paramref name="token"/> when no refresh succeeds: none, expired, or current.</summary>
    public static SessionLookup Of(StoredToken? token) => token is null
        ? new SessionLookup(SessionState.None, null)
        : new SessionLookup(token.IsExpired ? SessionState.Expired : SessionState.Current, token);

    /// <summary>A read-only access token from <c>PROTOSTAR_TOKEN</c>.</summary>
    public static SessionLookup ReadOnlyToken(string registry) => new(
        SessionState.Current, new StoredToken { Registry = registry, AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) })
    {
        FromEnvironment = true,
        Token = new AccessTokenInfo { Name = "viewer", ReadOnly = true, MachineId = Guid.NewGuid() },
    };

    /// <summary>An expired session the registry could not be reached to refresh.</summary>
    public static SessionLookup Unreachable(string registry) => new(
        SessionState.RegistryUnreachable,
        new StoredToken { Registry = registry, AccessToken = "stale", RefreshToken = "refresh", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(-1) });
}
