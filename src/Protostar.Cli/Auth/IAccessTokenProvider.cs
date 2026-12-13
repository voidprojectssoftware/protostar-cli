using Protostar.Cli.Registry;

namespace Protostar.Cli.Auth;

/// <summary>
/// Supplies the registry session to use: the access token in <c>PROTOSTAR_TOKEN</c> when it is set, otherwise the stored
/// session, refreshed first when its access token has expired.
/// </summary>
/// <remarks>
/// The one place that knows how to turn a stored session into a usable bearer token, so every command
/// that calls the registry (status, skill push, the capture hook) refreshes the same way and persists
/// the refreshed token for the next run.
/// </remarks>
internal interface IAccessTokenProvider
{
    /// <summary>
    /// Loads the session for <paramref name="registry"/>, refreshing and re-saving it when the access
    /// token has expired and a refresh token is available.
    /// </summary>
    /// <remarks>
    /// Never throws for an unreachable registry: a refresh that cannot reach it, including its OIDC discovery
    /// document, comes back as <see cref="SessionState.RegistryUnreachable"/>.
    /// </remarks>
    Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken);
}

/// <summary>Whether a usable session exists for a registry.</summary>
internal enum SessionState
{
    /// <summary>No session is stored for the registry.</summary>
    None,

    /// <summary>The access token has not expired, as stored or just refreshed.</summary>
    Current,

    /// <summary>The access token expired and the registry did not renew it (no refresh token, or it refused the refresh).</summary>
    Expired,

    /// <summary>The access token expired and the registry could not be reached to renew it.</summary>
    RegistryUnreachable,

    /// <summary>The credential store could not be read, so whether a session is stored is not known; <see cref="SessionLookup.Problem"/> says why.</summary>
    /// <remarks>
    /// Not <see cref="None"/>: that would tell someone who is signed in to sign in again. Commands with no words of their own for it
    /// treat it as they treat <see cref="Expired"/>, which prints <see cref="SessionLookup.Problem"/> in place of their own message.
    /// </remarks>
    Unreadable,
}

/// <summary>The stored session for a registry, after any refresh.</summary>
/// <param name="State">Whether the session can be used.</param>
/// <param name="Session">The session, set for every state but <see cref="SessionState.None"/> and <see cref="SessionState.Unreadable"/>; its token is only usable when <see cref="State"/> is <see cref="SessionState.Current"/>.</param>
/// <remarks>
/// With an access token in <c>PROTOSTAR_TOKEN</c> there is no stored session to keep, so <see cref="Session"/> is set only when
/// <see cref="State"/> is <see cref="SessionState.Current"/>. An access token stored by <c>auth login --token</c> is a stored session.
/// </remarks>
internal sealed record SessionLookup(SessionState State, StoredToken? Session)
{
    /// <summary>Whether this is the access token in <c>PROTOSTAR_TOKEN</c> rather than a stored session.</summary>
    public bool FromEnvironment { get; init; }

    /// <summary>Whether the session is an access token, from <c>PROTOSTAR_TOKEN</c> or stored by <c>auth login --token</c>.</summary>
    public bool IsAccessToken => FromEnvironment || Session is { IsAccessToken: true };

    /// <summary>What the access token in use is, when it can be used.</summary>
    public AccessTokenInfo? Token { get; init; }

    /// <summary>
    /// Why the access token in use cannot be used, or why the credential store could not be read, for people; <c>null</c> for a
    /// browser sign-in, whose commands have their own words.
    /// </summary>
    public string? Problem { get; init; }

    /// <summary>Whether the registry refuses everything that would change something, so a push must not try.</summary>
    public bool ReadOnly => Token is { ReadOnly: true };
}
