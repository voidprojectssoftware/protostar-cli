using System.Net;
using System.Text;
using Protostar.Cli.Administration;
using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Tests for administering a registry from <c>protostar registry</c> (cli#402, registry ADR 0021): which sign-in each request carries, the
/// refusals people see, and the registry's answers as HTTP.
/// </summary>
/// <remarks>
/// The service runs over the real <see cref="AccessTokenProvider"/> and <see cref="AdministratorSession"/> on one in-memory credential store
/// holding both sign-ins, unexpired, so neither asks the network; only the administration API is a fake, which records the token of each call.
/// </remarks>
public sealed class AdministrationTests
{
    private const string Everyday = "everyday-token";
    private const string Admin = "admin-token";

    private static readonly Uri Registry = new("https://registry.test");
    private static readonly AdministrationRequest NoOneToAsk = new(Registry.ToString(), SignIn: null);

    private static readonly RegistryAccount Ada = new() { Id = Guid.Parse("6f0c3a52-2a3b-4a8e-9a43-3a1e0f6a1c11"), Name = "ada", GitHubLogin = "ada", IsAdministrator = true };
    private static readonly RegistryAccount Priya = new() { Id = Guid.Parse("8d1e4b63-3b4c-4b9f-8b54-4b2f1a7b2d22"), Name = "priya", GitHubLogin = "priya-gh" };

    private static StoredToken Stored(bool administrator = true, bool accessToken = false) => new()
    {
        Registry = RegistryEndpoint.CredentialKey(Registry),
        AccessToken = Everyday,
        RefreshToken = "everyday-refresh",
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
        Subject = "ada-subject",
        IsAccessToken = accessToken,
        Administrator = administrator
            ? new AdministratorSignIn { AccessToken = Admin, RefreshToken = "admin-refresh", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) }
            : null,
    };

    private static RegistryMeta WithAdministration => MetaOnlyRegistry.Current with
    {
        Capabilities = [.. MetaOnlyRegistry.Current.Capabilities!, RegistryCapability.Administration],
    };

    private static RegistryMeta WithAccountClosing => WithAdministration with
    {
        Capabilities = [.. WithAdministration.Capabilities!, RegistryCapability.AccountClosing],
    };

    private static (AdministrationService Service, Api Api, Store Store) Service(StoredToken? stored = null, RegistryMeta? meta = null, IAdministratorSession? session = null)
    {
        var store = new Store(stored ?? Stored());
        var capabilities = MetaOnlyRegistry.Capabilities(meta ?? WithAccountClosing);
        var api = new Api();
        var sessions = new AccessTokenProvider(store, EnvironmentTokens.None, new GoodToken(), capabilities);
        return (new AdministrationService(sessions, capabilities, session ?? new AdministratorSession(store), api, store), api, store);
    }

    [Fact]
    public async Task Every_administration_command_sends_the_administrators_sign_in_and_never_the_everyday_one()
    {
        var (service, api, _) = Service();

        Assert.NotNull((await service.ListInvitesAsync(NoOneToAsk, CancellationToken.None)).Value);
        Assert.NotNull((await service.CreateInviteAsync(NoOneToAsk, forAdministrator: true, CancellationToken.None)).Value);
        Assert.NotNull((await service.RevokeInviteAsync(NoOneToAsk, "11112222", CancellationToken.None)).Value);
        Assert.NotNull((await service.ListAccountsAsync(NoOneToAsk, CancellationToken.None)).Value);
        Assert.NotNull((await service.SetAdministratorAsync(NoOneToAsk, "priya", administrator: true, CancellationToken.None)).Value);
        Assert.NotNull((await service.SetAdministratorAsync(NoOneToAsk, "priya", administrator: false, CancellationToken.None)).Value);
        Assert.NotNull((await service.RecoveryLinkAsync(NoOneToAsk, "priya", signOutEverywhere: true, CancellationToken.None)).Value);
        Assert.NotNull((await service.SetClosedAsync(NoOneToAsk, "priya", closed: true, CancellationToken.None)).Value);
        Assert.NotNull((await service.SetClosedAsync(NoOneToAsk, "priya", closed: false, CancellationToken.None)).Value);

        Assert.Contains(api.Calls, c => c.Name == "CreateInvite");
        Assert.Contains(api.Calls, c => c.Name == "SetClosed");
        Assert.Contains(api.Calls, c => c.Name == "RecoveryLink");
        Assert.All(api.Calls, call => Assert.Equal(Admin, call.Token));
    }

    [Fact]
    public async Task Who_am_i_asks_with_the_everyday_sign_in_and_never_the_administrators()
    {
        var (service, api, _) = Service();

        var status = await service.StatusAsync(Registry.ToString(), CancellationToken.None);

        Assert.True(status.Value!.Account.IsAdministrator);
        Assert.True(status.Value.AdministratorSignIn);
        var call = Assert.Single(api.Calls);
        Assert.Equal(("GetAccount", Everyday), (call.Name, call.Token));
    }

    [Fact]
    public async Task The_words_after_a_sign_in_ask_with_the_everyday_sign_in()
    {
        var (service, api, _) = Service();

        var account = await service.SignedInAccountAsync(Registry, CancellationToken.None);

        Assert.Equal("ada", account!.Name);
        Assert.Equal(Everyday, Assert.Single(api.Calls).Token);
        Assert.Equal(4, AdministrationPresenter.SignedInLines(administrator: true).Count);
        Assert.Contains("You are this registry's administrator.", AdministrationPresenter.SignedInLines(administrator: true)[0]);
        Assert.Empty(AdministrationPresenter.SignedInLines(administrator: false));
    }

    [Fact]
    public async Task Ordinary_commands_get_the_everyday_sign_in_even_with_an_administrators_kept_beside_it()
    {
        var store = new Store(Stored() with { Mcp = new McpSignIn { AccessToken = "mcp-token", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) } });
        var sessions = new AccessTokenProvider(store, EnvironmentTokens.None, AccessTokenChecks.Unused, MetaOnlyRegistry.Capabilities(WithAdministration));

        var lookup = await sessions.GetSessionAsync(Registry, CancellationToken.None);
        var mcp = await new McpTokenProvider(sessions, store).GetAsync(Registry, CancellationToken.None);

        Assert.Equal(Everyday, lookup.Session!.AccessToken);
        Assert.Equal("mcp-token", mcp.Token);
    }

    [Fact]
    public async Task A_registry_without_the_administration_api_is_too_old_and_nothing_is_sent()
    {
        var (service, api, _) = Service(meta: MetaOnlyRegistry.Current);

        var listed = await service.ListAccountsAsync(NoOneToAsk, CancellationToken.None);
        var status = await service.StatusAsync(Registry.ToString(), CancellationToken.None);

        Assert.Equal(("registry_incompatible", "This registry is too old for administering it from protostar. Update the registry."), (listed.Code, listed.Error));
        Assert.Equal("registry_incompatible", status.Code);
        Assert.Null(await service.SignedInAccountAsync(Registry, CancellationToken.None));
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task Closing_an_account_names_it_like_the_other_commands_and_sends_its_id()
    {
        var (service, api, _) = Service();

        var closed = await service.SetClosedAsync(NoOneToAsk, "priya-gh", closed: true, CancellationToken.None);
        var reopened = await service.SetClosedAsync(NoOneToAsk, "8d1e4b63", closed: false, CancellationToken.None);

        Assert.True(closed.Value!.IsClosed);
        Assert.False(reopened.Value!.IsClosed);
        Assert.Equal([(Priya.Id, true), (Priya.Id, false)], api.Closed);
    }

    [Fact]
    public async Task A_registry_without_account_closing_is_too_old_for_it_and_nothing_is_sent()
    {
        var (service, api, _) = Service(meta: WithAdministration);

        var outcome = await service.SetClosedAsync(NoOneToAsk, "priya", closed: true, CancellationToken.None);

        Assert.Equal(("registry_incompatible", "This registry is too old for closing accounts. Update the registry."), (outcome.Code, outcome.Error));
        Assert.Empty(api.Calls);
        Assert.NotNull((await service.ListAccountsAsync(NoOneToAsk, CancellationToken.None)).Value);
    }

    [Fact]
    public async Task Closing_the_last_administrator_is_refused_in_words_that_say_what_to_do()
    {
        var (service, api, _) = Service();
        api.Refuse = (AdministrationRefusal.LastAdministrator, "It is the last administrator.");

        var outcome = await service.SetClosedAsync(NoOneToAsk, "ada", closed: true, CancellationToken.None);

        Assert.Equal(AdministrationService.LastAdministrator, outcome.Code);
        Assert.Contains("protostar registry admins add", outcome.Error);
    }

    [Fact]
    public async Task A_recovery_link_for_a_closed_account_is_refused_and_says_to_reopen_it()
    {
        var (service, api, _) = Service();
        api.Refuse = (AdministrationRefusal.AccountClosed, "That account is closed.");

        var outcome = await service.RecoveryLinkAsync(NoOneToAsk, "priya", signOutEverywhere: false, CancellationToken.None);

        Assert.Equal(AdministrationService.AccountClosed, outcome.Code);
        Assert.Contains("protostar registry accounts reopen", outcome.Error);
    }

    [Fact]
    public async Task An_account_that_stopped_administering_is_told_so_and_its_administrators_sign_in_is_dropped_but_not_the_everyday_one()
    {
        var (service, api, store) = Service();
        api.Refuse = (AdministrationRefusal.NotAnAdministrator, "You are not an administrator of this registry.");

        var outcome = await service.ListInvitesAsync(NoOneToAsk, CancellationToken.None);

        Assert.Equal(AdministrationService.NotAnAdministrator, outcome.Code);
        Assert.Contains("is not an administrator of https://registry.test", outcome.Error);
        Assert.Null(store.Current!.Administrator);
        Assert.Equal(Everyday, store.Current.AccessToken);
    }

    [Fact]
    public async Task Removing_the_last_administrator_is_refused_in_words_that_say_what_to_do()
    {
        var (service, api, _) = Service();
        api.Refuse = (AdministrationRefusal.LastAdministrator, "It is the last administrator.");

        var outcome = await service.SetAdministratorAsync(NoOneToAsk, "ada", administrator: false, CancellationToken.None);

        Assert.Equal(AdministrationService.LastAdministrator, outcome.Code);
        Assert.Contains("last administrator", outcome.Error);
        Assert.Contains("protostar registry admins add", outcome.Error);
    }

    [Fact]
    public async Task With_no_administrators_sign_in_kept_and_no_one_to_sign_in_nothing_is_sent_and_it_says_how()
    {
        var (service, api, _) = Service(Stored(administrator: false));

        var outcome = await service.CreateInviteAsync(NoOneToAsk, forAdministrator: false, CancellationToken.None);

        Assert.Equal(AdministrationService.SignInNeeded, outcome.Code);
        Assert.Contains("protostar auth login --admin", outcome.Error);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task A_refusal_for_want_of_the_scope_signs_in_as_the_administrator_once_more_and_asks_again()
    {
        var session = new Session(["kept-admin", "fresh-admin"]);
        var (service, api, _) = Service(session: session);
        api.RefuseToken = ("kept-admin", AdministrationRefusal.AdminScopeRequired);

        var outcome = await service.ListAccountsAsync(new AdministrationRequest(Registry.ToString(), new SignInOptions(null, true, TimeSpan.FromMinutes(1))), CancellationToken.None);

        Assert.NotNull(outcome.Value);
        Assert.Equal([false, true], session.Fresh);
        Assert.Equal(["kept-admin", "fresh-admin"], api.Calls.Select(c => c.Token));
    }

    [Fact]
    public async Task An_access_token_can_never_administer_and_nothing_is_sent()
    {
        var (service, api, _) = Service(Stored(administrator: false, accessToken: true));

        var outcome = await service.ListInvitesAsync(NoOneToAsk, CancellationToken.None);

        Assert.Equal("access_token_in_use", outcome.Code);
        Assert.Contains("access token can never administer", outcome.Error);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task Not_signed_in_says_so()
    {
        var (service, api, _) = Service();
        var empty = new Store(null);
        var capabilities = MetaOnlyRegistry.Capabilities(WithAdministration);
        service = new AdministrationService(new AccessTokenProvider(empty, EnvironmentTokens.None, AccessTokenChecks.Unused, capabilities), capabilities,
            new AdministratorSession(empty), api, empty);

        var outcome = await service.ListAccountsAsync(NoOneToAsk, CancellationToken.None);

        Assert.Equal("not_signed_in", outcome.Code);
        Assert.Empty(api.Calls);
    }

    [Theory]
    [InlineData("priya")]
    [InlineData("PRIYA-GH")]
    [InlineData("8d1e4b63-3b4c-4b9f-8b54-4b2f1a7b2d22")]
    [InlineData("8d1e4b63")]
    public async Task An_account_is_named_by_its_name_github_login_id_or_the_start_of_its_id(string typed)
    {
        var (service, api, _) = Service();

        var outcome = await service.SetAdministratorAsync(NoOneToAsk, typed, administrator: true, CancellationToken.None);

        Assert.Equal(Priya.Id, outcome.Value!.Id);
        Assert.Equal(("SetAdministrator", Priya.Id), (api.Calls[^1].Name, api.Calls[^1].Target));
    }

    [Fact]
    public async Task A_name_two_accounts_have_is_refused_with_both_and_nothing_is_changed()
    {
        var (service, api, _) = Service();
        api.Accounts = [Ada, Priya, Priya with { Id = Guid.NewGuid() }];

        var outcome = await service.RecoveryLinkAsync(NoOneToAsk, "priya", signOutEverywhere: false, CancellationToken.None);

        Assert.Equal("ambiguous", outcome.Code);
        Assert.Equal(2, outcome.Extra!["candidates"]!.AsArray().Count);
        Assert.DoesNotContain(api.Calls, c => c.Name == "RecoveryLink");
    }

    [Fact]
    public async Task An_unknown_account_or_invite_is_not_found()
    {
        var (service, _, _) = Service();

        Assert.Equal("not_found", (await service.SetAdministratorAsync(NoOneToAsk, "nobody", administrator: true, CancellationToken.None)).Code);
        Assert.Equal("not_found", (await service.RevokeInviteAsync(NoOneToAsk, "ffff", CancellationToken.None)).Code);
    }

    [Fact]
    public async Task Forgetting_the_administrators_sign_in_keeps_the_everyday_one()
    {
        var store = new Store(Stored());

        new AdministratorSession(store).Forget(Registry);

        Assert.Null(store.Current!.Administrator);
        Assert.Equal((Everyday, "everyday-refresh"), (store.Current.AccessToken, store.Current.RefreshToken));
        Assert.Equal(Admin, (await new AdministratorSession(new Store(Stored())).GetAsync(Registry, null, fresh: false, CancellationToken.None)).AccessToken);
    }

    [Fact]
    public async Task An_administrators_sign_in_is_never_kept_for_an_access_token()
    {
        var token = await new AdministratorSession(new Store(Stored(administrator: false, accessToken: true))).GetAsync(Registry, null, fresh: false, CancellationToken.None);

        Assert.Equal(AdministratorSignInFailure.AccessToken, token.Failure);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "admin-scope-required", (int)AdministrationRefusal.AdminScopeRequired)]
    [InlineData(HttpStatusCode.Forbidden, "not-an-administrator", (int)AdministrationRefusal.NotAnAdministrator)]
    [InlineData(HttpStatusCode.Forbidden, "sign-in-required", (int)AdministrationRefusal.SignInRequired)]
    [InlineData(HttpStatusCode.Forbidden, "read-only-access-token", (int)AdministrationRefusal.SignInRequired)]
    [InlineData(HttpStatusCode.NotFound, "unknown-account", (int)AdministrationRefusal.UnknownAccount)]
    [InlineData(HttpStatusCode.Conflict, "last-administrator", (int)AdministrationRefusal.LastAdministrator)]
    [InlineData(HttpStatusCode.Conflict, "recovery-not-offered", (int)AdministrationRefusal.RecoveryNotOffered)]
    [InlineData(HttpStatusCode.Conflict, "account-closed", (int)AdministrationRefusal.AccountClosed)]
    [InlineData(HttpStatusCode.Unauthorized, null, (int)AdministrationRefusal.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound, null, (int)AdministrationRefusal.MissingRoute)]
    public async Task The_registrys_refusals_are_read_by_their_problem_type(HttpStatusCode status, string? type, int refusal)
    {
        var body = type is null ? "" : $$"""{"type":"https://protostar.dev/problems/{{type}}","title":"Refused.","status":{{(int)status}}}""";
        var handler = new Handler(_ => (status, body, type is null ? "text/plain" : "application/problem+json"));

        var result = await new RegistryApi(handler).SetAdministratorAsync(Registry, Admin, Priya.Id, administrator: false, CancellationToken.None);

        Assert.Equal((AdministrationRefusal)refusal, result.Refusal);
        Assert.Equal((HttpMethod.Delete, $"/v1/accounts/{Priya.Id}/administrator", $"Bearer {Admin}"), handler.Seen.Single());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_and_reopening_are_a_put_and_a_delete_of_the_accounts_closed_with_the_account_read_back(bool close)
    {
        var body = $$"""{"id":"{{Priya.Id}}","name":"priya","isAdministrator":false,"joinedAt":"2026-12-22T10:15:00+00:00"{{(close ? ",\"closedAt\":\"2026-12-23T09:00:00+00:00\"" : "")}}}""";
        var handler = new Handler(_ => (HttpStatusCode.OK, body, "application/json"));

        var result = await new RegistryApi(handler).SetClosedAsync(Registry, Admin, Priya.Id, close, CancellationToken.None);

        Assert.Equal(close, result.Value!.IsClosed);
        Assert.Equal((close ? HttpMethod.Put : HttpMethod.Delete, $"/v1/accounts/{Priya.Id}/closed", $"Bearer {Admin}"), handler.Seen.Single());
    }

    [Fact]
    public async Task An_invite_and_its_link_are_read_from_the_registrys_answer()
    {
        var handler = new Handler(_ => (HttpStatusCode.Created,
            """{"id":"11112222-0000-0000-0000-000000000000","forAdministrator":true,"expiresAt":"2026-12-29T10:00:00+00:00","link":"https://registry.test/join#code"}""",
            "application/json"));

        var invite = await new RegistryApi(handler).CreateInviteAsync(Registry, Admin, forAdministrator: true, CancellationToken.None);

        Assert.Equal(("https://registry.test/join#code", true), (invite.Value!.Link, invite.Value.ForAdministrator));
        Assert.Equal((HttpMethod.Post, "/v1/invites", $"Bearer {Admin}"), handler.Seen.Single());
        Assert.Contains("\"forAdministrator\":true", handler.Bodies.Single());
    }

    [Fact]
    public void A_listed_invite_and_an_account_never_carry_a_link()
    {
        var invite = AdministrationPresenter.InviteRecord(new RegistryInvite { Id = Guid.NewGuid(), State = "open" });
        var account = AdministrationPresenter.AccountRecord(Ada);

        Assert.DoesNotContain("link", invite.ToJsonString());
        Assert.Equal(["id", "name", "gitHubLogin", "isAdministrator", "joinedAt"], account.Select(p => p.Key));
        Assert.Equal("closedAt", AdministrationPresenter.AccountRecord(Ada with { ClosedAt = DateTimeOffset.UnixEpoch }).Last().Key);
    }

    /// <summary>The registry's answer about a stored access token: a good one, of ada's.</summary>
    private sealed class GoodToken : IAccessTokenCheck
    {
        public AccessTokenInfo? Current => null;

        public Task<TokenCheck> CheckAsync(Uri registry, string value, CancellationToken cancellationToken) =>
            Task.FromResult(new TokenCheck(TokenCheckFailure.None, null, new AccessTokenInfo { Name = "ci" }, "ada"));
    }

    /// <summary>A credential store holding one registry's sign-in.</summary>
    internal sealed class Store(StoredToken? stored) : ITokenStore
    {
        public StoredToken? Current { get; private set; } = stored;

        public bool Save(StoredToken token, bool replaceCorrupt = false)
        {
            Current = token;
            return true;
        }

        public StoredToken? Load(Uri registry) => Current;

        public bool Delete(Uri registry)
        {
            Current = null;
            return true;
        }
    }

    /// <summary>An administrator's session that hands out the tokens given, in order, and records whether each was asked for fresh.</summary>
    private sealed class Session(string[] tokens) : IAdministratorSession
    {
        private int _next;

        public List<bool> Fresh { get; } = [];

        public Task<AdministratorToken> GetAsync(Uri registry, SignInOptions? signIn, bool fresh, CancellationToken cancellationToken)
        {
            Fresh.Add(fresh);
            return Task.FromResult(new AdministratorToken(tokens[_next++], AdministratorSignInFailure.None, null, SignedIn: fresh));
        }

        public void Forget(Uri registry)
        {
        }
    }

    /// <summary>The administration API, answering from memory and recording each call's name, token and target.</summary>
    private sealed class Api : IAdministrationApi
    {
        public List<(string Name, string Token, Guid? Target)> Calls { get; } = [];

        public (AdministrationRefusal Refusal, string Error)? Refuse { get; set; }

        public (string Token, AdministrationRefusal Refusal)? RefuseToken { get; set; }

        public List<RegistryAccount> Accounts { get; set; } = [Ada, Priya];

        public List<RegistryInvite> Invites { get; } =
            [new RegistryInvite { Id = Guid.Parse("11112222-0000-0000-0000-000000000000"), State = "open", CreatedBy = "ada" }];

        public Task<AdministrationResult<RegistryAccount>> GetAccountAsync(Uri registry, string accessToken, CancellationToken cancellationToken) =>
            Answer("GetAccount", accessToken, null, Ada);

        public Task<AdministrationResult<IReadOnlyList<RegistryAccount>>> ListAccountsAsync(Uri registry, string adminToken, CancellationToken cancellationToken) =>
            Answer<IReadOnlyList<RegistryAccount>>("ListAccounts", adminToken, null, Accounts);

        public Task<AdministrationResult<RegistryAccount>> SetAdministratorAsync(
            Uri registry, string adminToken, Guid accountId, bool administrator, CancellationToken cancellationToken) =>
            Answer("SetAdministrator", adminToken, accountId, Accounts.First(a => a.Id == accountId) with { IsAdministrator = administrator });

        public List<(Guid Account, bool Closed)> Closed { get; } = [];

        public Task<AdministrationResult<RegistryAccount>> SetClosedAsync(
            Uri registry, string adminToken, Guid accountId, bool closed, CancellationToken cancellationToken)
        {
            Closed.Add((accountId, closed));
            return Answer("SetClosed", adminToken, accountId, Accounts.First(a => a.Id == accountId) with { ClosedAt = closed ? DateTimeOffset.UtcNow : null });
        }

        public Task<AdministrationResult<RecoveryLink>> CreateRecoveryLinkAsync(
            Uri registry, string adminToken, Guid accountId, bool signOutEverywhere, CancellationToken cancellationToken) =>
            Answer("RecoveryLink", adminToken, accountId, new RecoveryLink { AccountId = accountId, Link = "https://registry.test/recover#code" });

        public Task<AdministrationResult<IReadOnlyList<RegistryInvite>>> ListInvitesAsync(Uri registry, string adminToken, CancellationToken cancellationToken) =>
            Answer<IReadOnlyList<RegistryInvite>>("ListInvites", adminToken, null, Invites);

        public Task<AdministrationResult<CreatedInvite>> CreateInviteAsync(Uri registry, string adminToken, bool forAdministrator, CancellationToken cancellationToken) =>
            Answer("CreateInvite", adminToken, null, new CreatedInvite { Id = Guid.NewGuid(), ForAdministrator = forAdministrator, Link = "https://registry.test/join#code" });

        public Task<AdministrationResult<bool>> RevokeInviteAsync(Uri registry, string adminToken, Guid inviteId, CancellationToken cancellationToken) =>
            Answer("RevokeInvite", adminToken, inviteId, true);

        private Task<AdministrationResult<T>> Answer<T>(string name, string token, Guid? target, T value)
        {
            Calls.Add((name, token, target));
            if (RefuseToken is { } byToken && byToken.Token == token)
                return Task.FromResult(AdministrationResult<T>.Fail(byToken.Refusal, "Refused."));
            return Task.FromResult(Refuse is { } refused && name != "GetAccount"
                ? AdministrationResult<T>.Fail(refused.Refusal, refused.Error)
                : AdministrationResult<T>.Success(value));
        }
    }

    /// <summary>Answers every request with what <paramref name="answer"/> gives, and records its method, path, authorization and body.</summary>
    private sealed class Handler(Func<HttpRequestMessage, (HttpStatusCode Status, string Body, string MediaType)> answer) : HttpMessageHandler
    {
        public List<(HttpMethod, string, string)> Seen { get; } = [];

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization!.ToString()));
            if (request.Content is not null)
                Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            var (status, body, mediaType) = answer(request);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
        }
    }
}
