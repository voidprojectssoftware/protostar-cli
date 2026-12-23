using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Administration;

/// <summary>Administers a registry for <c>protostar registry</c>: who am I, invites, accounts, administrators and recovery links (registry ADR 0021).</summary>
/// <remarks>
/// <para>
/// Who am I asks with the everyday sign-in, which any token may. Everything else is sent with the administrator's sign-in from
/// <see cref="IAdministratorSession"/> and never with the everyday one; a refusal for want of the scope, or of a token the registry no longer
/// takes, signs in again once and asks again. A registry that does not list <c>administration</c> is refused before anything is sent.
/// </para>
/// <para>Returns data only; <see cref="AdministrationPresenter"/> writes the console.</para>
/// </remarks>
internal interface IAdministrationService
{
    /// <summary>The signed-in account, whether it administers the registry, and whether an administrator's sign-in is kept.</summary>
    Task<AdministrationOutcome<AccountStanding>> StatusAsync(string? registry, CancellationToken cancellationToken);

    /// <summary>The account this machine's sign-in belongs to, or <c>null</c> when it cannot be asked (a registry without <c>administration</c>, no sign-in, no answer).</summary>
    /// <remarks>For the words after a sign-in, which say nothing about administering rather than fail.</remarks>
    Task<RegistryAccount?> SignedInAccountAsync(Uri registry, CancellationToken cancellationToken);

    /// <summary>Signs in as the administrator through the browser now, for <c>auth login --admin</c>, and keeps it beside the everyday sign-in.</summary>
    /// <returns>The account, asked with the new sign-in.</returns>
    Task<AdministrationOutcome<RegistryAccount>> SignInAsync(string? registry, SignInOptions options, CancellationToken cancellationToken);

    /// <summary>The invites that can still be used, and those of the last 30 days that cannot, newest first.</summary>
    Task<AdministrationOutcome<IReadOnlyList<RegistryInvite>>> ListInvitesAsync(AdministrationRequest request, CancellationToken cancellationToken);

    /// <summary>Makes an invite for one account, an administrator's with <paramref name="forAdministrator"/>.</summary>
    Task<AdministrationOutcome<CreatedInvite>> CreateInviteAsync(AdministrationRequest request, bool forAdministrator, CancellationToken cancellationToken);

    /// <summary>Revokes the invite whose id is, or starts with, <paramref name="id"/>.</summary>
    Task<AdministrationOutcome<RegistryInvite>> RevokeInviteAsync(AdministrationRequest request, string id, CancellationToken cancellationToken);

    /// <summary>Every account, oldest first.</summary>
    Task<AdministrationOutcome<IReadOnlyList<RegistryAccount>>> ListAccountsAsync(AdministrationRequest request, CancellationToken cancellationToken);

    /// <summary>Makes the account <paramref name="account"/> (a name, a GitHub login or an id) an administrator, or with <paramref name="administrator"/> false no longer one.</summary>
    Task<AdministrationOutcome<RegistryAccount>> SetAdministratorAsync(
        AdministrationRequest request, string account, bool administrator, CancellationToken cancellationToken);

    /// <summary>Closes the account <paramref name="account"/>, or with <paramref name="closed"/> false opens it again (registry ADR 0022).</summary>
    /// <remarks>A registry that does not list <c>account-closing</c> is refused before anything is sent.</remarks>
    Task<AdministrationOutcome<RegistryAccount>> SetClosedAsync(
        AdministrationRequest request, string account, bool closed, CancellationToken cancellationToken);

    /// <summary>Makes a link that signs in to the account <paramref name="account"/> once.</summary>
    Task<AdministrationOutcome<AccountRecovery>> RecoveryLinkAsync(
        AdministrationRequest request, string account, bool signOutEverywhere, CancellationToken cancellationToken);
}

/// <summary>Where and how an administration command runs.</summary>
/// <param name="Registry">The <c>--registry</c> option; <c>null</c> for the default.</param>
/// <param name="SignIn">How to sign in as the administrator when that is needed; <c>null</c> when no one is there to (<c>--json</c>, no terminal).</param>
internal sealed record AdministrationRequest(string? Registry, SignInOptions? SignIn);

/// <summary>The signed-in account on a registry.</summary>
/// <param name="Account">The account.</param>
/// <param name="Version">The registry's version, from <c>/v1/meta</c>.</param>
/// <param name="AdministratorSignIn">Whether this machine keeps an administrator's sign-in for it.</param>
internal sealed record AccountStanding(RegistryAccount Account, string? Version, bool AdministratorSignIn);

/// <summary>A recovery link and the account it signs in to.</summary>
internal sealed record AccountRecovery(RegistryAccount Account, RecoveryLink Link);

/// <summary>The outcome of an administration command.</summary>
/// <param name="Value">The result; <c>null</c> when <paramref name="Code"/> is set.</param>
/// <param name="Code">The stable <c>--json</c> error code.</param>
/// <param name="Error">What went wrong, for people.</param>
/// <param name="Registry">The registry asked; <c>null</c> when the URL was invalid.</param>
internal sealed record AdministrationOutcome<T>(T? Value, string? Code, string? Error, Uri? Registry)
    where T : class
{
    /// <summary>More for the <c>--json</c> error object: the accounts a name could mean.</summary>
    public JsonObject? Extra { get; init; }

    /// <summary>A warning to show beside a result: an administrator's sign-in that could not be kept.</summary>
    public string? Note { get; init; }
}

/// <summary>Production <see cref="IAdministrationService"/>.</summary>
internal sealed class AdministrationService : IAdministrationService
{
    /// <summary>The <c>--json</c> error code for an account that does not administer the registry.</summary>
    public const string NotAnAdministrator = "not_an_administrator";

    /// <summary>The <c>--json</c> error code for an administration command that needs a browser sign-in no one is there to make.</summary>
    public const string SignInNeeded = "admin_sign_in_needed";

    /// <summary>The <c>--json</c> error code for removing or closing the registry's last administrator.</summary>
    public const string LastAdministrator = "last_administrator";

    /// <summary>The <c>--json</c> error code for a closed account where an open one is needed.</summary>
    public const string AccountClosed = "account_closed";

    private readonly IAccessTokenProvider _sessions;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IAdministratorSession _administrator;
    private readonly IAdministrationApi _api;
    private readonly ITokenStore _tokens;

    public AdministrationService(
        IAccessTokenProvider sessions, IRegistryCapabilities capabilities, IAdministratorSession administrator, IAdministrationApi api, ITokenStore tokens)
    {
        _sessions = sessions;
        _capabilities = capabilities;
        _administrator = administrator;
        _api = api;
        _tokens = tokens;
    }

    /// <inheritdoc />
    public async Task<AdministrationOutcome<AccountStanding>> StatusAsync(string? registryOption, CancellationToken cancellationToken)
    {
        if (!TryResolve(registryOption, out var registry, out var invalid))
            return new AdministrationOutcome<AccountStanding>(null, SessionsJson.InvalidRegistry, invalid, null);

        var session = await EverydayAsync<AccountStanding>(registry, cancellationToken);
        if (session.Failed is { } failed)
            return failed;

        // Any token may ask who it is, an access token too.
        var account = await _api.GetAccountAsync(registry, session.Token!, cancellationToken);
        if (!account.Ok)
            return Refused(registry, account.As<AccountStanding>());

        return Done(registry, new AccountStanding(account.Value!, session.Version, !session.AccessToken && Kept(registry)));
    }

    /// <inheritdoc />
    public async Task<RegistryAccount?> SignedInAccountAsync(Uri registry, CancellationToken cancellationToken)
    {
        var session = await EverydayAsync<AccountStanding>(registry, cancellationToken);
        return session.Failed is null ? (await _api.GetAccountAsync(registry, session.Token!, cancellationToken)).Value : null;
    }

    /// <inheritdoc />
    public async Task<AdministrationOutcome<RegistryAccount>> SignInAsync(string? registryOption, SignInOptions options, CancellationToken cancellationToken)
    {
        if (!TryResolve(registryOption, out var registry, out var invalid))
            return new AdministrationOutcome<RegistryAccount>(null, SessionsJson.InvalidRegistry, invalid, null);

        var session = await EverydayAsync<RegistryAccount>(registry, cancellationToken);
        if (session.Failed is { } failed)
            return failed;
        if (session.AccessToken)
            return Fail<RegistryAccount>(registry, SessionsJson.AccessTokenInUse, AdministrationPresenter.AccessTokenCannot(Authority(registry)));

        var token = await _administrator.GetAsync(registry, options, fresh: true, cancellationToken);
        if (!token.Ok)
            return SignInFailed<RegistryAccount>(registry, token);

        var account = await _api.GetAccountAsync(registry, token.AccessToken!, cancellationToken);
        return (account.Ok ? Done(registry, account.Value!) : Refused(registry, account)) with { Note = token.Detail };
    }

    /// <inheritdoc />
    public Task<AdministrationOutcome<IReadOnlyList<RegistryInvite>>> ListInvitesAsync(AdministrationRequest request, CancellationToken cancellationToken) =>
        AdministerAsync(request, (registry, token) => _api.ListInvitesAsync(registry, token, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<AdministrationOutcome<CreatedInvite>> CreateInviteAsync(AdministrationRequest request, bool forAdministrator, CancellationToken cancellationToken) =>
        AdministerAsync(request, (registry, token) => _api.CreateInviteAsync(registry, token, forAdministrator, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<AdministrationOutcome<RegistryInvite>> RevokeInviteAsync(AdministrationRequest request, string id, CancellationToken cancellationToken) =>
        AdministerAsync(request, async (registry, token) =>
        {
            var listed = await _api.ListInvitesAsync(registry, token, cancellationToken);
            if (!listed.Ok)
                return listed.As<RegistryInvite>();

            var typed = id.Trim();
            var matches = listed.Value!.Where(i => i.Id.ToString().StartsWith(typed, StringComparison.OrdinalIgnoreCase)).ToList();
            if (typed.Length == 0 || matches.Count == 0)
            {
                return AdministrationResult<RegistryInvite>.Fail(AdministrationRefusal.UnknownInvite,
                    $"No invite's id starts with '{typed}'. `protostar registry invites list` shows them.");
            }

            if (matches.Count > 1)
            {
                return AdministrationResult<RegistryInvite>.Fail(AdministrationRefusal.Ambiguous,
                    $"More than one invite's id starts with '{typed}': {string.Join(", ", matches.Select(i => i.Id))}. Give more of it.");
            }

            var revoked = await _api.RevokeInviteAsync(registry, token, matches[0].Id, cancellationToken);
            return revoked.Ok ? AdministrationResult<RegistryInvite>.Success(matches[0] with { State = "revoked" }) : revoked.As<RegistryInvite>();
        }, cancellationToken);

    /// <inheritdoc />
    public Task<AdministrationOutcome<IReadOnlyList<RegistryAccount>>> ListAccountsAsync(AdministrationRequest request, CancellationToken cancellationToken) =>
        AdministerAsync(request, (registry, token) => _api.ListAccountsAsync(registry, token, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public async Task<AdministrationOutcome<RegistryAccount>> SetAdministratorAsync(
        AdministrationRequest request, string account, bool administrator, CancellationToken cancellationToken)
    {
        JsonObject? candidates = null;
        var outcome = await AdministerAsync(request, async (registry, token) =>
        {
            var found = await FindAccountAsync(registry, token, account, cancellationToken);
            candidates = found.Candidates;
            return found.Account is { } target
                ? await _api.SetAdministratorAsync(registry, token, target.Id, administrator, cancellationToken)
                : found.Refused!;
        }, cancellationToken);
        return outcome with { Extra = candidates };
    }

    /// <inheritdoc />
    public async Task<AdministrationOutcome<RegistryAccount>> SetClosedAsync(
        AdministrationRequest request, string account, bool closed, CancellationToken cancellationToken)
    {
        JsonObject? candidates = null;
        var outcome = await AdministerAsync(request, async (registry, token) =>
        {
            var found = await FindAccountAsync(registry, token, account, cancellationToken);
            candidates = found.Candidates;
            return found.Account is { } target
                ? await _api.SetClosedAsync(registry, token, target.Id, closed, cancellationToken)
                : found.Refused!;
        }, cancellationToken, RegistryCapability.AccountClosing);
        return outcome with { Extra = candidates };
    }

    /// <inheritdoc />
    public async Task<AdministrationOutcome<AccountRecovery>> RecoveryLinkAsync(
        AdministrationRequest request, string account, bool signOutEverywhere, CancellationToken cancellationToken)
    {
        JsonObject? candidates = null;
        var outcome = await AdministerAsync(request, async (registry, token) =>
        {
            var found = await FindAccountAsync(registry, token, account, cancellationToken);
            candidates = found.Candidates;
            if (found.Account is not { } target)
                return found.Refused!.As<AccountRecovery>();
            var link = await _api.CreateRecoveryLinkAsync(registry, token, target.Id, signOutEverywhere, cancellationToken);
            return link.Ok ? AdministrationResult<AccountRecovery>.Success(new AccountRecovery(target, link.Value!)) : link.As<AccountRecovery>();
        }, cancellationToken);
        return outcome with { Extra = candidates };
    }

    // The account a person typed: its id, or else its name or GitHub login, or else the start of its id. The API takes ids only, since a name
    // can be two accounts' (registry ADR 0021), so the accounts are listed and the one meant is looked up here.
    private async Task<FoundAccount> FindAccountAsync(Uri registry, string token, string typed, CancellationToken cancellationToken)
    {
        var listed = await _api.ListAccountsAsync(registry, token, cancellationToken);
        if (!listed.Ok)
            return new FoundAccount(null, listed.As<RegistryAccount>(), null);

        var accounts = listed.Value!;
        var text = typed.Trim();
        var isId = Guid.TryParse(text, out var id);
        var matches = isId
            ? accounts.Where(a => a.Id == id).ToList()
            : accounts.Where(a => string.Equals(a.Name, text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.GitHubLogin, text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0 && !isId && text.Length >= 4)
            matches = accounts.Where(a => a.Id.ToString().StartsWith(text, StringComparison.OrdinalIgnoreCase)).ToList();

        if (matches.Count == 1)
            return new FoundAccount(matches[0], null, null);
        if (matches.Count == 0)
        {
            return new FoundAccount(null, AdministrationResult<RegistryAccount>.Fail(AdministrationRefusal.UnknownAccount,
                $"No account is named '{text}'. `protostar registry accounts list` shows them."), null);
        }

        var candidates = new JsonObject
        {
            ["candidates"] = new JsonArray([.. matches.Select(a => (JsonNode)AdministrationPresenter.AccountRecord(a))]),
        };
        return new FoundAccount(null, AdministrationResult<RegistryAccount>.Fail(AdministrationRefusal.Ambiguous,
            $"'{text}' names more than one account: {string.Join(", ", matches.Select(a => a.Id))}. Give the id of the one you mean."), candidates);
    }

    private sealed record FoundAccount(RegistryAccount? Account, AdministrationResult<RegistryAccount>? Refused, JsonObject? Candidates);

    // Everything but who am I: sent with the administrator's sign-in only, never the everyday one.
    private async Task<AdministrationOutcome<T>> AdministerAsync<T>(
        AdministrationRequest request, Func<Uri, string, Task<AdministrationResult<T>>> call, CancellationToken cancellationToken,
        string? requires = null)
        where T : class
    {
        if (!TryResolve(request.Registry, out var registry, out var invalid))
            return new AdministrationOutcome<T>(null, SessionsJson.InvalidRegistry, invalid, null);

        // The everyday sign-in is checked, never sent: it says whether this machine is signed in at all, and the registry is checked with it.
        var session = await EverydayAsync<T>(registry, cancellationToken, requires);
        if (session.Failed is { } failed)
            return failed;
        if (session.AccessToken)
            return Fail<T>(registry, SessionsJson.AccessTokenInUse, AdministrationPresenter.AccessTokenCannot(Authority(registry)));

        var token = await _administrator.GetAsync(registry, request.SignIn, fresh: false, cancellationToken);
        if (!token.Ok)
            return SignInFailed<T>(registry, token);

        var result = await call(registry, token.AccessToken!);
        // A token the registry no longer takes, or one without the scope: sign in as the administrator once more, and ask again.
        if (result.Refusal is AdministrationRefusal.Unauthorized or AdministrationRefusal.AdminScopeRequired && !token.SignedIn)
        {
            token = await _administrator.GetAsync(registry, request.SignIn, fresh: true, cancellationToken);
            if (!token.Ok)
                return SignInFailed<T>(registry, token);
            result = await call(registry, token.AccessToken!);
        }

        // Registry ADR 0021: the account stopped administering, so its administrator's sign-in is no use any more.
        if (result.Refusal == AdministrationRefusal.NotAnAdministrator)
            _administrator.Forget(registry);

        var outcome = result.Ok ? Done(registry, result.Value!) : Refused(registry, result);
        return outcome with { Note = token.Detail };
    }

    private static AdministrationOutcome<T> SignInFailed<T>(Uri registry, AdministratorToken token)
        where T : class
    {
        var authority = Authority(registry);
        return token.Failure switch
        {
            AdministratorSignInFailure.NotSignedIn => Fail<T>(registry, SessionsJson.NotSignedIn, SignInPresenter.NotSignedIn(authority)),
            AdministratorSignInFailure.AccessToken => Fail<T>(registry, SessionsJson.AccessTokenInUse, AdministrationPresenter.AccessTokenCannot(authority)),
            AdministratorSignInFailure.Credentials => Fail<T>(registry, SignInPresenter.CredentialsUnusable, token.Detail!),
            AdministratorSignInFailure.SignInNeeded => Fail<T>(registry, SignInNeeded, AdministrationPresenter.SignInNeeded(authority)),
            AdministratorSignInFailure.NotAnAdministrator => Fail<T>(registry, NotAnAdministrator, AdministrationPresenter.NotAnAdministrator(authority)),
            AdministratorSignInFailure.OtherAccount => Fail<T>(registry, NotAnAdministrator, AdministrationPresenter.OtherAccount(authority, token.Detail)),
            AdministratorSignInFailure.RegistryUnreachable => Fail<T>(registry, SessionsJson.RegistryUnreachable, $"Could not reach the registry at {authority}."),
            AdministratorSignInFailure.TimedOut => Fail<T>(registry, "timed_out", "The administrator's sign-in was not finished in the browser in time. Run the command again."),
            _ => Fail<T>(registry, "refused", $"The registry refused the administrator's sign-in: {token.Detail}"),
        };
    }

    private static AdministrationOutcome<T> Refused<T>(Uri registry, AdministrationResult<T> result)
        where T : class
    {
        var authority = Authority(registry);
        return result.Refusal switch
        {
            AdministrationRefusal.Unreachable => Fail<T>(registry, SessionsJson.RegistryUnreachable, $"Could not reach the registry at {authority}."),
            AdministrationRefusal.Unauthorized => Fail<T>(registry, SessionsJson.SessionExpired, $"The registry at {authority} no longer takes this sign-in. Run `protostar auth login` again."),
            AdministrationRefusal.AdminScopeRequired => Fail<T>(registry, SignInNeeded, AdministrationPresenter.SignInNeeded(authority)),
            AdministrationRefusal.NotAnAdministrator => Fail<T>(registry, NotAnAdministrator, AdministrationPresenter.NotAnAdministrator(authority)),
            AdministrationRefusal.SignInRequired => Fail<T>(registry, SessionsJson.AccessTokenInUse, AdministrationPresenter.AccessTokenCannot(authority)),
            AdministrationRefusal.MissingRoute => Fail<T>(registry, SessionsJson.RegistryIncompatible, result.Error!),
            AdministrationRefusal.UnknownAccount or AdministrationRefusal.UnknownInvite => Fail<T>(registry, SessionsJson.NotFound, result.Error!),
            AdministrationRefusal.Ambiguous => Fail<T>(registry, "ambiguous", result.Error!),
            AdministrationRefusal.LastAdministrator => Fail<T>(registry, LastAdministrator, AdministrationPresenter.LastAdministratorWords),
            AdministrationRefusal.InviteOver => Fail<T>(registry, "invite_over", "That invite was used or revoked already, so there is nothing to revoke."),
            AdministrationRefusal.AccountClosed => Fail<T>(registry, AccountClosed, AdministrationPresenter.AccountClosedWords),
            AdministrationRefusal.RecoveryNotOffered => Fail<T>(registry, "recovery_not_offered", AdministrationPresenter.RecoveryNotOffered),
            _ => Fail<T>(registry, "refused", result.Error ?? "The registry refused the request."),
        };
    }

    // The everyday sign-in, checked and refreshed, and the registry, checked for the administration API, before anything is sent.
    private async Task<Everyday<T>> EverydayAsync<T>(Uri registry, CancellationToken cancellationToken, string? requires = null)
        where T : class
    {
        var authority = Authority(registry);
        var lookup = await _sessions.GetSessionAsync(registry, cancellationToken);
        var failed = lookup.State switch
        {
            SessionState.None => Fail<T>(registry, SessionsJson.NotSignedIn, SignInPresenter.NotSignedIn(authority)),
            SessionState.Expired when lookup.IsAccessToken => Fail<T>(registry, SessionsJson.InvalidToken, lookup.Problem ?? $"The access token in use for {authority} cannot be used."),
            SessionState.Expired => Fail<T>(registry, SessionsJson.SessionExpired, $"Your session for {authority} has expired. Run `protostar auth login` again."),
            SessionState.RegistryUnreachable => Fail<T>(registry, SessionsJson.RegistryUnreachable, $"Could not reach the registry at {authority}."),
            SessionState.Unreadable => Fail<T>(registry, SessionsJson.SessionExpired, lookup.Problem!),
            _ => null,
        };
        if (failed is not null)
            return new Everyday<T>(null, false, null, failed);

        var check = await _capabilities.RequireAsync(registry, cancellationToken);
        if (check.Failure == RegistryCheckFailure.Unreachable)
            return new Everyday<T>(null, false, null, Fail<T>(registry, SessionsJson.RegistryUnreachable, $"Could not reach the registry at {authority}."));
        if (!check.Ok)
            return new Everyday<T>(null, false, null, Fail<T>(registry, SessionsJson.RegistryIncompatible, check.Detail!));
        if (check.Supports(RegistryCapability.Administration) != CapabilitySupport.Listed)
            return new Everyday<T>(null, false, null, Fail<T>(registry, SessionsJson.RegistryIncompatible, ApiCompatibility.TooOld(RegistryCapability.Administration)));
        // A command newer than the administration API itself, such as closing an account, needs its own capability too.
        if (requires is not null && check.Supports(requires) != CapabilitySupport.Listed)
            return new Everyday<T>(null, false, null, Fail<T>(registry, SessionsJson.RegistryIncompatible, ApiCompatibility.TooOld(requires)));

        return new Everyday<T>(lookup.Session!.AccessToken, lookup.IsAccessToken, check.Meta?.Version, null);
    }

    private sealed record Everyday<T>(string? Token, bool AccessToken, string? Version, AdministrationOutcome<T>? Failed)
        where T : class;

    private bool Kept(Uri registry)
    {
        try
        {
            return _tokens.Load(registry)?.Administrator is not null;
        }
        catch (CredentialsUnreadableException)
        {
            return false;
        }
    }

    private static bool TryResolve(string? option, out Uri registry, out string? problem)
    {
        try
        {
            registry = RegistryEndpoint.Resolve(option);
            problem = null;
            return true;
        }
        catch (FormatException ex)
        {
            registry = null!;
            problem = ex.Message;
            return false;
        }
    }

    private static AdministrationOutcome<T> Done<T>(Uri registry, T value)
        where T : class => new(value, null, null, registry);

    private static AdministrationOutcome<T> Fail<T>(Uri registry, string code, string error)
        where T : class => new(null, code, error, registry);

    private static string Authority(Uri registry) => RegistryEndpoint.CredentialKey(registry);
}
