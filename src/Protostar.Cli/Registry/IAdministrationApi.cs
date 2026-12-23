using System.Text.Json.Serialization;

namespace Protostar.Cli.Registry;

/// <summary>The registry's administration endpoints (registry ADR 0021, capability <c>administration</c>), as the CLI uses them.</summary>
/// <remarks>
/// <para>
/// <see cref="GetAccountAsync"/> takes any token, the everyday sign-in included. Every other call needs the administrator's sign-in, made
/// with the scope <c>registry:admin</c>: the everyday one is answered <see cref="AdministrationRefusal.AdminScopeRequired"/>.
/// </para>
/// <para>
/// Never throws for an unreachable registry or a refused request; those come back as a <see cref="AdministrationResult{T}"/> whose
/// <see cref="AdministrationResult{T}.Refusal"/> says which. The links in <see cref="CreatedInvite"/> and <see cref="RecoveryLink"/> are
/// secrets that sign someone in once: nothing here logs, traces or keeps them.
/// </para>
/// </remarks>
internal interface IAdministrationApi
{
    /// <summary><c>GET /v1/account</c>: the account the token belongs to, and whether it administers the registry.</summary>
    Task<AdministrationResult<RegistryAccount>> GetAccountAsync(Uri registry, string accessToken, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/accounts</c>: every account, oldest first.</summary>
    Task<AdministrationResult<IReadOnlyList<RegistryAccount>>> ListAccountsAsync(Uri registry, string adminToken, CancellationToken cancellationToken);

    /// <summary><c>PUT</c> (<paramref name="administrator"/>) or <c>DELETE /v1/accounts/{id}/administrator</c>: the account as it is now.</summary>
    Task<AdministrationResult<RegistryAccount>> SetAdministratorAsync(
        Uri registry, string adminToken, Guid accountId, bool administrator, CancellationToken cancellationToken);

    /// <summary><c>PUT</c> (<paramref name="closed"/>) or <c>DELETE /v1/accounts/{id}/closed</c>: the account as it is now (capability <c>account-closing</c>).</summary>
    /// <remarks>Closing ends everything the account holds and nothing signs in to it until it is opened again; its data stays (registry ADR 0022).</remarks>
    Task<AdministrationResult<RegistryAccount>> SetClosedAsync(
        Uri registry, string adminToken, Guid accountId, bool closed, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/accounts/{id}/recovery-link</c>: a link that signs in to the account once.</summary>
    Task<AdministrationResult<RecoveryLink>> CreateRecoveryLinkAsync(
        Uri registry, string adminToken, Guid accountId, bool signOutEverywhere, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/invites</c>: the invites that can still be used and those of the last 30 days that cannot, newest first.</summary>
    Task<AdministrationResult<IReadOnlyList<RegistryInvite>>> ListInvitesAsync(Uri registry, string adminToken, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/invites</c>: a new invite, with its link, shown this once.</summary>
    Task<AdministrationResult<CreatedInvite>> CreateInviteAsync(Uri registry, string adminToken, bool forAdministrator, CancellationToken cancellationToken);

    /// <summary><c>DELETE /v1/invites/{id}</c>.</summary>
    Task<AdministrationResult<bool>> RevokeInviteAsync(Uri registry, string adminToken, Guid inviteId, CancellationToken cancellationToken);
}

/// <summary>Why the registry did not do an administration request, by its problem type.</summary>
internal enum AdministrationRefusal
{
    /// <summary>It was done.</summary>
    None,

    /// <summary>The registry did not answer.</summary>
    Unreachable,

    /// <summary><c>401</c>: no token, or one the registry refuses (expired, revoked).</summary>
    Unauthorized,

    /// <summary><c>403 admin-scope-required</c>: a sign-in without <c>registry:admin</c>.</summary>
    AdminScopeRequired,

    /// <summary><c>403 not-an-administrator</c>: the account does not administer the registry (any more).</summary>
    NotAnAdministrator,

    /// <summary><c>403 sign-in-required</c> or <c>read-only-access-token</c>: an access token, which can never administer.</summary>
    SignInRequired,

    /// <summary><c>404 unknown-account</c>.</summary>
    UnknownAccount,

    /// <summary><c>404 unknown-invite</c>.</summary>
    UnknownInvite,

    /// <summary><c>409 last-administrator</c>: the registry always keeps one administrator.</summary>
    LastAdministrator,

    /// <summary><c>409 invite-over</c>: the invite was used or revoked already.</summary>
    InviteOver,

    /// <summary><c>409 account-closed</c>: the account is closed, so nothing signs in to it (a recovery link for it, say).</summary>
    AccountClosed,

    /// <summary><c>409 recovery-not-offered</c>: the registry offers neither passkeys nor a password.</summary>
    RecoveryNotOffered,

    /// <summary>A bare <c>404</c> or <c>405</c>: a registry from before the endpoint.</summary>
    MissingRoute,

    /// <summary>Not the registry's: what was typed names more than one account or invite, so nothing was sent.</summary>
    Ambiguous,

    /// <summary>Anything else; <see cref="AdministrationResult{T}.Error"/> says what.</summary>
    Other,
}

/// <summary>The outcome of an administration request.</summary>
/// <param name="Value">The answer; <c>null</c> when refused.</param>
/// <param name="Refusal">Why it was not done, or <see cref="AdministrationRefusal.None"/>.</param>
/// <param name="Error">The registry's title for a refusal, or what went wrong, for people.</param>
internal sealed record AdministrationResult<T>(T? Value, AdministrationRefusal Refusal, string? Error)
{
    public bool Ok => Refusal == AdministrationRefusal.None;

    public static AdministrationResult<T> Success(T value) => new(value, AdministrationRefusal.None, null);

    public static AdministrationResult<T> Fail(AdministrationRefusal refusal, string? error) => new(default, refusal, error);

    /// <summary>This refusal as a result of another type.</summary>
    public AdministrationResult<TOther> As<TOther>() => new(default, Refusal, Error);
}

/// <summary>An account, as <c>/v1/account</c> and <c>/v1/accounts</c> describe it.</summary>
internal sealed record RegistryAccount
{
    [JsonPropertyName("id")] public Guid Id { get; init; }

    /// <summary>The name the account is known by.</summary>
    [JsonPropertyName("name")] public string Name { get; init; } = "";

    /// <summary>Its GitHub login; <c>null</c> for an account without GitHub.</summary>
    [JsonPropertyName("gitHubLogin")] public string? GitHubLogin { get; init; }

    [JsonPropertyName("isAdministrator")] public bool IsAdministrator { get; init; }

    [JsonPropertyName("joinedAt")] public DateTimeOffset JoinedAt { get; init; }

    /// <summary>When an administrator closed it; <c>null</c> for an open account, and from a registry without <c>account-closing</c>.</summary>
    [JsonPropertyName("closedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ClosedAt { get; init; }

    /// <summary>Whether the account is closed, so nothing signs in to it.</summary>
    [JsonIgnore] public bool IsClosed => ClosedAt is not null;
}

/// <summary>An invite, never with its code.</summary>
internal sealed record RegistryInvite
{
    [JsonPropertyName("id")] public Guid Id { get; init; }

    /// <summary>Whether the account it makes administers the registry.</summary>
    [JsonPropertyName("forAdministrator")] public bool ForAdministrator { get; init; }

    [JsonPropertyName("createdAt")] public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Who made it; <c>null</c> for one an operator's command made on the server.</summary>
    [JsonPropertyName("createdBy")] public string? CreatedBy { get; init; }

    [JsonPropertyName("expiresAt")] public DateTimeOffset ExpiresAt { get; init; }

    /// <summary><c>open</c>, <c>used</c>, <c>revoked</c> or <c>expired</c>.</summary>
    [JsonPropertyName("state")] public string State { get; init; } = "";

    /// <summary>The account it made, once used.</summary>
    [JsonPropertyName("usedBy")] public string? UsedBy { get; init; }
}

/// <summary>An invite just made, with its link: a secret, shown this once.</summary>
internal sealed record CreatedInvite
{
    [JsonPropertyName("id")] public Guid Id { get; init; }

    [JsonPropertyName("forAdministrator")] public bool ForAdministrator { get; init; }

    [JsonPropertyName("expiresAt")] public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>The link that makes one account. Never written anywhere but the terminal.</summary>
    [JsonPropertyName("link")] public string Link { get; init; } = "";
}

/// <summary>A recovery link just made: a secret that signs in to the account once, shown this once.</summary>
internal sealed record RecoveryLink
{
    [JsonPropertyName("accountId")] public Guid AccountId { get; init; }

    /// <summary>The link. Never written anywhere but the terminal.</summary>
    [JsonPropertyName("link")] public string Link { get; init; } = "";

    [JsonPropertyName("expiresAt")] public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>What was ended with <c>signOutEverywhere</c>; <c>null</c> without it.</summary>
    [JsonPropertyName("signedOut")] public SignedOutCounts? SignedOut { get; init; }
}

/// <summary>How many of an account's sign-ins a recovery link ended.</summary>
internal sealed record SignedOutCounts
{
    [JsonPropertyName("accessTokens")] public int AccessTokens { get; init; }

    [JsonPropertyName("clientSignIns")] public int ClientSignIns { get; init; }

    [JsonPropertyName("clientTokens")] public int ClientTokens { get; init; }
}
