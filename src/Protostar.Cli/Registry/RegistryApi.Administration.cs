using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Protostar.Cli.Auth;

namespace Protostar.Cli.Registry;

internal sealed partial class RegistryApi : IAdministrationApi
{
    /// <inheritdoc />
    public Task<AdministrationResult<RegistryAccount>> GetAccountAsync(Uri registry, string accessToken, CancellationToken cancellationToken) =>
        AdministerAsync(HttpMethod.Get, registry, "/v1/account", accessToken, null, ReadAccountAsync, cancellationToken);

    /// <inheritdoc />
    public Task<AdministrationResult<IReadOnlyList<RegistryAccount>>> ListAccountsAsync(Uri registry, string adminToken, CancellationToken cancellationToken) =>
        AdministerAsync<IReadOnlyList<RegistryAccount>>(HttpMethod.Get, registry, "/v1/accounts", adminToken, null,
            async (response, token) => (await response.Content.ReadFromJsonAsync<AccountsBody>(TranscriptJson.Options, token))?.Accounts
                ?? throw new JsonException("the registry sent an unreadable list of accounts."),
            cancellationToken);

    /// <inheritdoc />
    public Task<AdministrationResult<RegistryAccount>> SetAdministratorAsync(
        Uri registry, string adminToken, Guid accountId, bool administrator, CancellationToken cancellationToken) =>
        AdministerAsync(administrator ? HttpMethod.Put : HttpMethod.Delete, registry, $"/v1/accounts/{accountId}/administrator", adminToken, null,
            ReadAccountAsync, cancellationToken);

    /// <inheritdoc />
    public Task<AdministrationResult<RegistryAccount>> SetClosedAsync(
        Uri registry, string adminToken, Guid accountId, bool closed, CancellationToken cancellationToken) =>
        AdministerAsync(closed ? HttpMethod.Put : HttpMethod.Delete, registry, $"/v1/accounts/{accountId}/closed", adminToken, null,
            ReadAccountAsync, cancellationToken);

    /// <inheritdoc />
    public Task<AdministrationResult<RecoveryLink>> CreateRecoveryLinkAsync(
        Uri registry, string adminToken, Guid accountId, bool signOutEverywhere, CancellationToken cancellationToken) =>
        AdministerAsync(HttpMethod.Post, registry, $"/v1/accounts/{accountId}/recovery-link", adminToken, new { signOutEverywhere },
            async (response, token) => await response.Content.ReadFromJsonAsync<RecoveryLink>(TranscriptJson.Options, token) is { Link.Length: > 0 } link
                ? link
                : throw new JsonException("the registry sent an unreadable recovery link."),
            cancellationToken);

    /// <inheritdoc />
    public Task<AdministrationResult<IReadOnlyList<RegistryInvite>>> ListInvitesAsync(Uri registry, string adminToken, CancellationToken cancellationToken) =>
        AdministerAsync<IReadOnlyList<RegistryInvite>>(HttpMethod.Get, registry, "/v1/invites", adminToken, null,
            async (response, token) => (await response.Content.ReadFromJsonAsync<InvitesBody>(TranscriptJson.Options, token))?.Invites
                ?? throw new JsonException("the registry sent an unreadable list of invites."),
            cancellationToken);

    /// <inheritdoc />
    public Task<AdministrationResult<CreatedInvite>> CreateInviteAsync(Uri registry, string adminToken, bool forAdministrator, CancellationToken cancellationToken) =>
        AdministerAsync(HttpMethod.Post, registry, "/v1/invites", adminToken, new { forAdministrator },
            async (response, token) => await response.Content.ReadFromJsonAsync<CreatedInvite>(TranscriptJson.Options, token) is { Link.Length: > 0 } invite
                ? invite
                : throw new JsonException("the registry sent an unreadable invite."),
            cancellationToken);

    /// <inheritdoc />
    public Task<AdministrationResult<bool>> RevokeInviteAsync(Uri registry, string adminToken, Guid inviteId, CancellationToken cancellationToken) =>
        AdministerAsync(HttpMethod.Delete, registry, $"/v1/invites/{inviteId}", adminToken, null, (_, _) => Task.FromResult(true), cancellationToken);

    private static async Task<RegistryAccount> ReadAccountAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync<RegistryAccount>(TranscriptJson.Options, cancellationToken) is { Id: var id } account && id != Guid.Empty
            ? account
            : throw new JsonException("the registry sent an unreadable account.");

    // Every refusal is read by its problem type (registry ADR 0021), never by its title, which is only shown.
    private async Task<AdministrationResult<T>> AdministerAsync<T>(
        HttpMethod method, Uri registry, string path, string token, object? body,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        using var request = Request(method, registry, path, token);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: TranscriptJson.Options);
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
                return AdministrationResult<T>.Success(await read(response, cancellationToken));

            var problem = await ReadProblemAsync(response, cancellationToken);
            var refusal = (response.StatusCode, problem?.Type) switch
            {
                (HttpStatusCode.Unauthorized, _) => AdministrationRefusal.Unauthorized,
                (HttpStatusCode.Forbidden, AdminScopeRequiredType) => AdministrationRefusal.AdminScopeRequired,
                (HttpStatusCode.Forbidden, NotAnAdministratorType) => AdministrationRefusal.NotAnAdministrator,
                (HttpStatusCode.Forbidden, SignInRequiredType or ReadOnlyAccessTokenType) => AdministrationRefusal.SignInRequired,
                (HttpStatusCode.NotFound, UnknownAccountType) => AdministrationRefusal.UnknownAccount,
                (HttpStatusCode.NotFound, UnknownInviteType) => AdministrationRefusal.UnknownInvite,
                (HttpStatusCode.Conflict, LastAdministratorType) => AdministrationRefusal.LastAdministrator,
                (HttpStatusCode.Conflict, InviteOverType) => AdministrationRefusal.InviteOver,
                (HttpStatusCode.Conflict, AccountClosedType) => AdministrationRefusal.AccountClosed,
                (HttpStatusCode.Conflict, RecoveryNotOfferedType) => AdministrationRefusal.RecoveryNotOffered,
                (HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, null) => AdministrationRefusal.MissingRoute,
                _ => AdministrationRefusal.Other,
            };
            return AdministrationResult<T>.Fail(refusal, refusal == AdministrationRefusal.MissingRoute
                ? ApiCompatibility.TooOld(RegistryCapability.Administration)
                : problem?.Title ?? Describe(response.StatusCode));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, request.RequestUri!);
            return AdministrationResult<T>.Fail(ex is JsonException ? AdministrationRefusal.Other : AdministrationRefusal.Unreachable,
                ex is JsonException ? $"The registry sent an answer this protostar cannot read: {ex.Message}" : $"Could not reach the registry: {ex.Message}");
        }
    }

    private const string Problems = "https://protostar.dev/problems/";
    private const string AdminScopeRequiredType = Problems + "admin-scope-required";
    private const string NotAnAdministratorType = Problems + "not-an-administrator";
    private const string SignInRequiredType = Problems + "sign-in-required";
    private const string ReadOnlyAccessTokenType = Problems + "read-only-access-token";
    private const string UnknownAccountType = Problems + "unknown-account";
    private const string UnknownInviteType = Problems + "unknown-invite";
    private const string LastAdministratorType = Problems + "last-administrator";
    private const string InviteOverType = Problems + "invite-over";
    private const string AccountClosedType = Problems + "account-closed";
    private const string RecoveryNotOfferedType = Problems + "recovery-not-offered";

    private sealed record AccountsBody(List<RegistryAccount>? Accounts);

    private sealed record InvitesBody(List<RegistryInvite>? Invites);
}
