using System.Net;
using System.Text;
using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Tests for signing a machine in with an access token (<c>auth login --token</c>) and for the token once stored, against the
/// registry's answers as HTTP.
/// </summary>
public sealed class StoredAccessTokenTests
{
    private const string Value = "protostar_pat_Zx9Kq2Lm4N";
    private const string Meta = """{"apiMajors":[1],"capabilities":["access-tokens"]}""";
    private const string Current =
        """{"accessToken":{"id":"00000000-0000-0000-0000-000000000001","name":"council-2","readOnly":true,"machineId":"00000000-0000-0000-0000-000000000002","createdAt":"2026-12-01T00:00:00Z","expiresAt":"2027-03-01T00:00:00Z"},"login":"alice"}""";

    private static readonly Uri Registry = new("https://registry.test");
    private static readonly Guid TokenMachine = Guid.Parse("00000000-0000-0000-0000-000000000002");

    [Fact]
    public async Task Signing_in_stores_the_token_as_this_registrys_session_and_makes_it_the_default()
    {
        var (store, defaults) = (new Store(), new Defaults());

        var result = await SignIn(new Stub(_ => (HttpStatusCode.OK, Current)), store, defaults).SignInWithTokenAsync(Registry, Value, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(("alice", "council-2"), (result.Login, result.Token!.Name));
        var saved = Assert.Single(store.Saved);
        Assert.Equal((Value, true, "https://registry.test", "alice"), (saved.AccessToken, saved.IsAccessToken, saved.Registry, saved.Login));
        Assert.Null(saved.RefreshToken);
        Assert.Equal(Registry, Assert.Single(defaults.Saved));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, (int)SignInFailure.Rejected)]
    [InlineData(HttpStatusCode.BadGateway, (int)SignInFailure.RegistryUnreachable)]
    public async Task A_refused_token_or_a_failing_registry_saves_nothing_and_never_quotes_the_value(HttpStatusCode status, int failure)
    {
        var (store, defaults) = (new Store(), new Defaults());

        var result = await SignIn(new Stub(_ => (status, """{"title":"The access token is not valid."}""")), store, defaults)
            .SignInWithTokenAsync(Registry, Value, CancellationToken.None);

        Assert.Equal((SignInFailure)failure, result.Failure);
        Assert.DoesNotContain(Value, result.Detail ?? "");
        Assert.Empty(store.Saved);
        Assert.Empty(defaults.Saved);
    }

    [Fact]
    public async Task A_registry_that_does_not_answer_saves_nothing()
    {
        var store = new Store();

        // Nothing listens on port 1.
        var result = await SignIn(null, store, new Defaults()).SignInWithTokenAsync(new Uri("https://127.0.0.1:1"), Value, CancellationToken.None);

        Assert.Equal(SignInFailure.RegistryUnreachable, result.Failure);
        Assert.Empty(store.Saved);
    }

    [Theory]
    [InlineData("hunter2")]
    [InlineData("protostar_pat_\u00e9t\u00e9")]
    [InlineData("protostar_pat_a b")]
    public async Task A_value_that_is_not_a_token_is_never_sent_saved_or_quoted(string value)
    {
        var (stub, store) = (new Stub(_ => (HttpStatusCode.OK, Current)), new Store());

        var result = await SignIn(stub, store, new Defaults()).SignInWithTokenAsync(Registry, value, CancellationToken.None);

        Assert.Equal(SignInFailure.Rejected, result.Failure);
        Assert.Contains("not a protostar access token", result.Detail);
        Assert.DoesNotContain(value, result.Detail);
        Assert.Empty(stub.Paths);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task A_stored_token_is_described_by_the_registry_and_its_machine_is_the_tokens_named_after_the_host()
    {
        var check = Check(new Stub(_ => (HttpStatusCode.OK, Current)));
        var provider = new AccessTokenProvider(new Store(Stored()), EnvironmentTokens.None, check, MetaOnlyRegistry.Capabilities(null));

        var lookup = await provider.GetSessionAsync(Registry, CancellationToken.None);

        Assert.Equal((SessionState.Current, Value, "alice"), (lookup.State, lookup.Session!.AccessToken, lookup.Session.Login));
        Assert.True(lookup.IsAccessToken);
        Assert.False(lookup.FromEnvironment);
        Assert.True(lookup.ReadOnly);
        var machine = new MachineIdentity(EnvironmentTokens.None, check).Get();
        Assert.Equal((TokenMachine, Environment.MachineName), (machine.Id, machine.Name));
    }

    [Fact]
    public async Task A_stored_token_the_registry_refuses_says_how_to_sign_in_again_and_is_kept()
    {
        var store = new Store(Stored());
        var provider = new AccessTokenProvider(store, EnvironmentTokens.None, Check(new Stub(_ => (HttpStatusCode.Unauthorized, """{"title":"It was revoked."}"""))), MetaOnlyRegistry.Capabilities(null));

        var lookup = await provider.GetSessionAsync(Registry, CancellationToken.None);

        Assert.Equal(SessionState.Expired, lookup.State);
        Assert.StartsWith("It was revoked.", lookup.Problem);
        Assert.Contains("protostar auth login --token-stdin", lookup.Problem);
        Assert.DoesNotContain(Value, lookup.Problem);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task Auth_status_checks_a_stored_token_with_the_registry_and_names_it()
    {
        var store = new Store(Stored());
        var check = Check(new Stub(_ => (HttpStatusCode.OK, Current)));
        var signIn = new SignInService(store, new AccessTokenProvider(store, EnvironmentTokens.None, check, MetaOnlyRegistry.Capabilities(null)), new Defaults(), check, MetaOnlyRegistry.Capabilities(null));

        var session = await signIn.CheckAsync(Registry, CancellationToken.None);

        Assert.Equal((SessionVerification.Verified, "alice", "council-2"), (session.Verification, session.Login, session.Token!.Name));
        Assert.True(session.IsAccessToken);
        Assert.False(session.FromEnvironment);
    }

    [Fact]
    public async Task PROTOSTAR_TOKEN_wins_over_a_stored_token()
    {
        const string Other = "protostar_pat_Other1";
        var stub = new Stub(_ => (HttpStatusCode.OK, Current));
        var check = Check(stub);
        var provider = new AccessTokenProvider(new Store(Stored()), new EnvironmentToken(check, Other), check, MetaOnlyRegistry.Capabilities(null));

        var lookup = await provider.GetSessionAsync(Registry, CancellationToken.None);

        Assert.Equal(Other, lookup.Session!.AccessToken);
        Assert.True(lookup.FromEnvironment);
        Assert.Equal($"Bearer {Other}", stub.Authorization);
    }

    [Fact]
    public async Task A_machine_signed_in_with_a_token_cannot_manage_tokens()
    {
        var check = Check(new Stub(_ => (HttpStatusCode.OK, Current)));
        var api = new RegistryApi(new Stub(_ => throw new InvalidOperationException("Nothing is sent to manage tokens.")));
        var manager = new AccessTokenManager(EnvironmentTokens.None, new AccessTokenProvider(new Store(Stored()), EnvironmentTokens.None, check, MetaOnlyRegistry.Capabilities(null)), new RegistryCapabilities(api), api);

        var result = await manager.ListAsync(Registry.ToString(), CancellationToken.None);

        Assert.Equal("access_token_in_use", result.Code);
    }

    private static StoredToken Stored() => new()
    {
        Registry = RegistryEndpoint.CredentialKey(Registry),
        AccessToken = Value,
        ExpiresAtUtc = DateTimeOffset.Parse("2027-03-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        Login = "alice",
        IsAccessToken = true,
    };

    private static AccessTokenCheck Check(Stub? stub)
    {
        var api = stub is null ? new RegistryApi() : new RegistryApi(stub);
        return new AccessTokenCheck(new RegistryCapabilities(api), api);
    }

    private static SignInService SignIn(Stub? stub, Store store, Defaults defaults)
    {
        var check = Check(stub);
        return new SignInService(store, new AccessTokenProvider(store, EnvironmentTokens.None, check, MetaOnlyRegistry.Capabilities(null)), defaults, check, MetaOnlyRegistry.Capabilities(null));
    }

    private sealed class Stub(Func<HttpRequestMessage, (HttpStatusCode, string)> current) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        public string? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            Authorization ??= request.Headers.Authorization?.ToString();
            var (status, body) = request.RequestUri.AbsolutePath == "/v1/meta" ? (HttpStatusCode.OK, Meta) : current(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Store(StoredToken? stored = null) : ITokenStore
    {
        public List<StoredToken> Saved { get; } = [];

        public bool Save(StoredToken token, bool replaceCorrupt = false)
        {
            Saved.Add(token);
            return true;
        }

        public StoredToken? Load(Uri registry) => stored;

        public bool Delete(Uri registry) => throw new NotSupportedException();
    }

    private sealed class Defaults : IDefaultRegistryStore
    {
        public List<Uri> Saved { get; } = [];

        public bool Save(Uri registry)
        {
            Saved.Add(registry);
            return true;
        }
    }
}
