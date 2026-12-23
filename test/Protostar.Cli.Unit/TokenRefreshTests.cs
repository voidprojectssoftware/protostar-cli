using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// A refresh of the stored sign-in against a registry that rotates refresh tokens (cli#415): it waits for a slow answer, a hook
/// never sends one, and two at once send one request.
/// </summary>
/// <remarks>
/// Each test runs over <see cref="FakeTokenEndpoint"/> and the real <see cref="TokenStore"/> in a folder of its own
/// (<c>PROTOSTAR_CONFIG_DIR</c>), so the lock is the real file lock. Waits are scaled down: <see cref="RegistryWakeUp"/>'s first wait
/// is 200 ms here, against 15 s for real, and the token endpoint answers well after it.
/// </remarks>
[Collection("ProtostarConfigDir")]
public sealed class TokenRefreshTests : IDisposable
{
    private static readonly TimeSpan FirstWait = TimeSpan.FromMilliseconds(200);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "protostar-refresh-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previous = Environment.GetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar);
    private readonly IDisposable _handler;

    public TokenRefreshTests()
    {
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _dir);

        // A wake-up handler of the tests' own, so the first contact waits FirstWait and no other test's state is shared.
        var state = new WakeUpState();
        _handler = OidcClientFactory.SendingThrough(() => new RegistryWakeUp(new SocketsHttpHandler(), state, FirstWait, TimeSpan.FromMilliseconds(10)));
    }

    public void Dispose()
    {
        _handler.Dispose();
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _previous);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* best effort */ }
    }

    [Fact]
    public void A_token_request_waits_at_least_a_minute_for_a_waking_registry()
    {
        // The registry took 32 s to answer the refresh that signed the owner out; RegistryWakeUp.Patience is 30 s.
        Assert.True(TokenRefresh.Wait >= TimeSpan.FromSeconds(60));
        Assert.True(TokenRefresh.Wait > RegistryWakeUp.Patience);
        Assert.True(TokenRefresh.LockWait > TokenRefresh.Wait + OidcClientFactory.DiscoveryWait);
    }

    [Fact]
    public async Task The_sign_in_client_gives_the_token_request_the_full_wait()
    {
        using var registry = new FakeTokenEndpoint();

        var (oidc, error) = await OidcClientFactory.CreateAsync(registry.Registry, browser: null, CancellationToken.None);

        Assert.True(oidc is not null, error);
        Assert.Equal(TokenRefresh.Wait, oidc.Options.BackchannelTimeout);
    }

    // The issue's central claim: a refresh the registry answers after the first wait is still kept, so the rotated token is saved.
    [Fact]
    public async Task A_refresh_answered_after_the_first_wait_saves_the_new_refresh_token()
    {
        using var registry = new FakeTokenEndpoint("refresh-0") { Delay = FirstWait * 6 };
        var store = Signed(registry, "refresh-0");
        using var wait = TokenRefresh.Waiting(TimeSpan.FromSeconds(20));

        var lookup = await Provider(store).GetSessionAsync(registry.Registry, CancellationToken.None);

        Assert.Equal(SessionState.Current, lookup.State);
        Assert.Equal(1, registry.TokenRequests);
        Assert.Equal(registry.Issued, store.Load(registry.Registry)!.RefreshToken);
        Assert.Equal("refresh-1", registry.Issued);

        // And the next refresh, with the token saved, is not taken for replay.
        store.Save(store.Load(registry.Registry)! with { ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(-1) });
        Assert.Equal(SessionState.Current, (await Provider(store).GetSessionAsync(registry.Registry, CancellationToken.None)).State);
        Assert.Equal("refresh-2", store.Load(registry.Registry)!.RefreshToken);
    }

    // What RegistryWakeUp keeps: a token request that timed out may have been done, so it is never sent again.
    [Fact]
    public async Task A_token_request_that_outlasts_its_wait_is_not_sent_again()
    {
        using var registry = new FakeTokenEndpoint("refresh-0") { Delay = TimeSpan.FromSeconds(2) };
        var store = Signed(registry, "refresh-0");
        using var wait = TokenRefresh.Waiting(TimeSpan.FromMilliseconds(500));

        var lookup = await Provider(store).GetSessionAsync(registry.Registry, CancellationToken.None);

        Assert.Equal(SessionState.RegistryUnreachable, lookup.State);
        Assert.Equal(1, registry.TokenRequests);
    }

    [Fact]
    public async Task A_refresh_the_registry_refuses_with_invalid_grant_is_expired()
    {
        using var registry = new FakeTokenEndpoint();
        var store = Signed(registry, "redeemed-already");

        var lookup = await Provider(store).GetSessionAsync(registry.Registry, CancellationToken.None);

        // Expired is what every command words as "Your session ... has expired. Run `protostar auth login` again."
        Assert.Equal(SessionState.Expired, lookup.State);
        Assert.Equal(1, registry.TokenRequests);
    }

    [Fact]
    public async Task A_hook_with_an_expired_token_skips_without_asking_the_registry()
    {
        using var registry = new FakeTokenEndpoint("refresh-0");
        var store = Signed(registry, "refresh-0");
        var capabilities = new MetaOnlyRegistry();

        SessionLookup lookup;
        using (HookRun.Enter())
            lookup = await new AccessTokenProvider(store, EnvironmentTokens.None, AccessTokenChecks.Unused, new RegistryCapabilities(capabilities))
                .GetSessionAsync(registry.Registry, CancellationToken.None);

        Assert.Equal(SessionState.RegistryUnreachable, lookup.State);
        Assert.Empty(registry.Requests);
        Assert.Equal(0, capabilities.MetaCalls);
        Assert.Equal("refresh-0", store.Load(registry.Registry)!.RefreshToken);
    }

    [Fact]
    public async Task A_hook_never_refreshes_the_token_for_the_mcp_endpoint_or_the_administrators()
    {
        using var registry = new FakeTokenEndpoint("refresh-0", "mcp-refresh", "admin-refresh");
        var store = new TokenStore();
        var expired = DateTimeOffset.UtcNow.AddHours(-1);
        store.Save(new StoredToken
        {
            Registry = RegistryEndpoint.CredentialKey(registry.Registry),
            AccessToken = "access-0",
            RefreshToken = "refresh-0",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            Mcp = new McpSignIn { AccessToken = "mcp", RefreshToken = "mcp-refresh", ExpiresAtUtc = expired },
            Administrator = new AdministratorSignIn { AccessToken = "admin", RefreshToken = "admin-refresh", ExpiresAtUtc = expired },
        });

        McpTokenLookup mcp;
        AdministratorToken admin;
        using (HookRun.Enter())
        {
            mcp = await new McpTokenProvider(Provider(store), store).GetAsync(registry.Registry, CancellationToken.None);
            admin = await new AdministratorSession(store).GetAsync(registry.Registry, signIn: null, fresh: false, CancellationToken.None);
        }

        Assert.Null(mcp.Token);
        Assert.Equal(AdministratorSignInFailure.RegistryUnreachable, admin.Failure);
        Assert.Empty(registry.Requests);
    }

    [Fact]
    public async Task Two_refreshes_at_once_send_one_token_request_and_both_end_with_the_new_token()
    {
        using var registry = new FakeTokenEndpoint("refresh-0") { Delay = TimeSpan.FromMilliseconds(500) };
        Signed(registry, "refresh-0");
        using var wait = TokenRefresh.Waiting(TimeSpan.FromSeconds(20));

        // Two stores and two providers, as two protostar processes have; only the file and its lock are shared.
        var lookups = await Task.WhenAll(
            Task.Run(() => Provider(new TokenStore()).GetSessionAsync(registry.Registry, CancellationToken.None)),
            Task.Run(() => Provider(new TokenStore()).GetSessionAsync(registry.Registry, CancellationToken.None)));

        Assert.Equal(1, registry.TokenRequests);
        Assert.All(lookups, l => Assert.Equal(SessionState.Current, l.State));
        Assert.All(lookups, l => Assert.Equal("access-1", l.Session!.AccessToken));
        Assert.Equal("refresh-1", new TokenStore().Load(registry.Registry)!.RefreshToken);
    }

    [Fact]
    public async Task The_lock_is_not_given_twice_and_a_wait_for_it_ends()
    {
        var store = new TokenStore();
        using var held = await store.LockAsync(TimeSpan.Zero, CancellationToken.None);
        Assert.NotNull(held);

        Assert.Null(await new TokenStore().LockAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None));

        held!.Dispose();
        using var next = await new TokenStore().LockAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.NotNull(next);
    }

    private static TokenStore Signed(FakeTokenEndpoint registry, string refreshToken)
    {
        var store = new TokenStore();
        Assert.True(store.Save(new StoredToken
        {
            Registry = RegistryEndpoint.CredentialKey(registry.Registry),
            AccessToken = "access-0",
            RefreshToken = refreshToken,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(-1),
            Login = "octocat",
        }));
        return store;
    }

    private static AccessTokenProvider Provider(ITokenStore store) =>
        new(store, EnvironmentTokens.None, AccessTokenChecks.Unused, new RegistryCapabilities(new MetaOnlyRegistry()));
}
