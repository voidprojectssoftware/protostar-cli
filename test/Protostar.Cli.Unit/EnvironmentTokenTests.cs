using System.Net;
using System.Text;
using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Stand-ins for <see cref="IEnvironmentToken"/>.</summary>
internal static class EnvironmentTokens
{
    /// <summary><c>PROTOSTAR_TOKEN</c> is not set.</summary>
    public static IEnvironmentToken None { get; } = new Fake(false);

    /// <summary>It is set.</summary>
    public static IEnvironmentToken Set() => new Fake(true);

    private sealed record Fake(bool IsSet) : IEnvironmentToken
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

/// <summary>Stand-ins for <see cref="IAccessTokenCheck"/>.</summary>
internal static class AccessTokenChecks
{
    /// <summary>No access token is in use, and none is ever checked.</summary>
    public static IAccessTokenCheck Unused { get; } = Described(null);

    /// <summary>The registry has described <paramref name="current"/> as the token in use; nothing more is checked.</summary>
    public static IAccessTokenCheck Described(AccessTokenInfo? current) => new Fake(current);

    private sealed record Fake(AccessTokenInfo? Current) : IAccessTokenCheck
    {
        public Task<TokenCheck> CheckAsync(Uri registry, string value, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

/// <summary>Tests for <see cref="EnvironmentToken"/>, against the registry's answers as HTTP, and for what follows from a token in use.</summary>
public sealed class EnvironmentTokenTests
{
    private const string Value = "protostar_pat_Zx9Kq2Lm4N";
    private const string Meta = """{"apiMajors":[1],"capabilities":["access-tokens"]}""";
    private const string Current =
        """{"accessToken":{"id":"00000000-0000-0000-0000-000000000001","name":"ci","readOnly":true,"machineId":"00000000-0000-0000-0000-000000000002","createdAt":"2026-12-01T00:00:00Z","expiresAt":"2027-03-01T00:00:00Z"},"login":"alice"}""";

    private static readonly Uri Registry = new("https://registry.test");

    [Fact]
    public async Task A_token_is_described_by_the_registry_once_and_used_as_it_is()
    {
        var stub = new Stub(_ => (HttpStatusCode.OK, Current));
        var token = Token(stub);

        var lookup = await token.GetSessionAsync(Registry, CancellationToken.None);
        await token.GetSessionAsync(Registry, CancellationToken.None);

        Assert.Equal((SessionState.Current, Value, "alice"), (lookup.State, lookup.Session!.AccessToken, lookup.Session.Login));
        Assert.True(lookup.ReadOnly);
        Assert.Equal(["/v1/meta", "/v1/access-tokens/current"], stub.Paths);
        Assert.Equal($"Bearer {Value}", stub.Authorization);
    }

    [Fact]
    public async Task It_wins_over_a_stored_session_and_is_never_saved()
    {
        var provider = new AccessTokenProvider(new NoStore(), Token(new Stub(_ => (HttpStatusCode.OK, Current))), AccessTokenChecks.Unused);

        Assert.Equal(Value, (await provider.GetSessionAsync(Registry, CancellationToken.None)).Session!.AccessToken);
    }

    [Fact]
    public async Task A_refused_token_gives_the_registrys_reason_and_the_way_out_and_never_its_value()
    {
        var lookup = await Token(new Stub(_ => (HttpStatusCode.Unauthorized, """{"title":"It was revoked."}"""))).GetSessionAsync(Registry, CancellationToken.None);

        Assert.Equal(SessionState.Expired, lookup.State);
        Assert.StartsWith("It was revoked.", lookup.Problem);
        Assert.Contains("protostar auth token create", lookup.Problem);
        Assert.DoesNotContain(Value, lookup.Problem);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task A_registry_that_fails_is_unreachable_rather_than_the_token_refused_and_is_asked_again(HttpStatusCode status)
    {
        var stub = new Stub(_ => (status, "{}"));
        var token = Token(stub);

        Assert.Equal(SessionState.RegistryUnreachable, (await token.GetSessionAsync(Registry, CancellationToken.None)).State);
        await token.GetSessionAsync(Registry, CancellationToken.None);

        Assert.Equal(2, stub.Paths.Count(p => p.EndsWith("/current", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("""{"apiMajors":[1],"capabilities":["skills"]}""")]
    [InlineData("""{"apiMajors":[1]}""")]
    public async Task An_older_registry_is_named_as_too_old_and_never_sent_the_token(string meta)
    {
        var stub = new Stub(_ => (HttpStatusCode.OK, Current), meta);

        var lookup = await Token(stub).GetSessionAsync(Registry, CancellationToken.None);

        Assert.Equal("This registry is too old for access tokens. Update the registry.", lookup.Problem);
        Assert.Null(stub.Authorization);
    }

    [Theory]
    [InlineData("secret")]
    [InlineData("protostar_pat_a b")]
    [InlineData("protostar_pat_a\nb")]
    public async Task A_value_that_is_not_a_token_is_refused_without_a_request_or_being_quoted(string value)
    {
        var stub = new Stub(_ => (HttpStatusCode.OK, Current));

        var lookup = await Token(stub, value).GetSessionAsync(Registry, CancellationToken.None);

        Assert.Equal(SessionState.Expired, lookup.State);
        Assert.DoesNotContain(value, lookup.Problem);
        Assert.Empty(stub.Paths);
    }

    [Theory]
    [InlineData("http://registry.test", false)]
    [InlineData("http://localhost:5000", true)]
    public async Task Plain_http_is_used_only_on_this_computer(string registry, bool sent)
    {
        var stub = new Stub(_ => (HttpStatusCode.OK, Current));

        await Token(stub).GetSessionAsync(new Uri(registry), CancellationToken.None);

        Assert.Equal(sent, stub.Authorization is not null);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("  ", false)]
    [InlineData(Value + "\n", true)]
    public void A_blank_value_counts_as_not_set(string? value, bool set) => Assert.Equal(set, Token(new Stub(_ => default), value).IsSet);

    [Fact]
    public void The_machine_is_the_tokens_and_registering_it_is_remembered_for_this_run()
    {
        var info = new AccessTokenInfo { Name = "ci", MachineId = Guid.NewGuid() };
        var machine = new MachineIdentity(EnvironmentTokens.Set(), AccessTokenChecks.Described(info));

        Assert.Equal((info.MachineId, "ci"), (machine.Get().Id, machine.Get().Name));
        Assert.False(machine.IsRegisteredWith(Registry));
        machine.MarkRegistered(Registry);
        Assert.True(machine.IsRegisteredWith(Registry));
        Assert.False(new MachineIdentity(EnvironmentTokens.Set(), AccessTokenChecks.Described(info)).IsRegisteredWith(Registry));
    }

    [Fact]
    public void Hooks_stay_quiet_with_a_read_only_token()
    {
        var (log, records) = (new List<string>(), new List<CaptureRecord>());

        var exits = new[]
        {
            CapturePresenter.Render("PostToolUse", new CaptureResult(CaptureAction.SkillBackedUp, "alpha",
                SkillPushRunResult.Fail(SkillPushRunFailure.ReadOnlyToken, AccessTokenPresenter.ReadOnly, Registry), null), TextWriter.Null, log.Add, records.Add),
            CapturePresenter.RenderBackgroundPush(SessionSyncResult.Fail(SessionSyncFailure.ReadOnlyToken, null, Registry), TextWriter.Null, log.Add, records.Add),
            CapturePresenter.RenderBackgroundAgentPush(AgentPushRunResult.Fail(AgentPushRunFailure.ReadOnlyToken, AccessTokenPresenter.ReadOnly, Registry), TextWriter.Null, log.Add, records.Add),
        };
        CapturePresenter.RenderBackgroundMemoryPush(MemoryPushResult.Fail(SessionSyncFailure.ReadOnlyToken, null, Registry), TextWriter.Null, log.Add, records.Add);

        Assert.All(exits, e => Assert.Equal(0, e));
        Assert.Empty(log);
        Assert.Empty(records);
    }

    private static EnvironmentToken Token(Stub stub, string? value = Value)
    {
        var api = new RegistryApi(stub);
        return new EnvironmentToken(new AccessTokenCheck(new RegistryCapabilities(api), api), value);
    }

    private sealed class Stub(Func<HttpRequestMessage, (HttpStatusCode, string)> current, string meta = Meta) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        public string? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            Authorization ??= request.Headers.Authorization?.ToString();
            var (status, body) = request.RequestUri.AbsolutePath == "/v1/meta" ? (HttpStatusCode.OK, meta) : current(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class NoStore : ITokenStore
    {
        public bool Save(StoredToken token, bool replaceCorrupt = false) => throw new InvalidOperationException("An access token is never saved.");

        public StoredToken? Load(Uri registry) => throw new InvalidOperationException("An access token is used instead of the stored session.");

        public bool Delete(Uri registry) => throw new NotSupportedException();
    }
}
