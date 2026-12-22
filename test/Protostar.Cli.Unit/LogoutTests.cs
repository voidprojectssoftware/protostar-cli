using Microsoft.Extensions.DependencyInjection;
using Protostar.Cli.Auth;
using Protostar.Cli.Commands.Auth;
using Protostar.Cli.Infrastructure;
using Spectre.Console;
using Spectre.Console.Cli;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary><c>auth logout</c> when the stored sign-in can and cannot be removed (issue #204).</summary>
/// <remarks>
/// Drives the command through Spectre with a store whose removal fails as a file another handle holds open on Windows
/// would, and captures what it prints. In the config-dir collection because the message names the credentials file,
/// which this points at a throwaway folder.
/// </remarks>
[Collection("ProtostarConfigDir")]
public sealed class LogoutTests : IDisposable
{
    private const string Registry = "https://registry.example";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "protostar-logout-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previous = Environment.GetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar);

    public LogoutTests() => Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _dir);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _previous);
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sign_in_that_cannot_be_removed_is_reported_with_its_file_and_fails(bool accessToken)
    {
        var store = new Store(Session(accessToken), removes: false);

        var (exit, output) = Logout(store);

        Assert.Equal(1, exit);
        Assert.Contains("Not signed out", output);
        Assert.Contains(ProtostarPaths.CredentialsFile(), output);
        Assert.Contains("still signed in", output);
        Assert.DoesNotContain("Signed out", output);
        Assert.DoesNotContain("was removed from this machine", output);
        Assert.Equal(1, store.Deletes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sign_in_that_is_removed_signs_out(bool accessToken)
    {
        var store = new Store(Session(accessToken), removes: true);

        var (exit, output) = Logout(store);

        Assert.Equal(0, exit);
        Assert.Contains("Signed out", output);
        Assert.DoesNotContain(ProtostarPaths.CredentialsFile(), output);
        Assert.Equal(accessToken, output.Contains("was removed from this machine", StringComparison.Ordinal));
    }

    [Fact]
    public void Signing_out_removes_the_administrators_sign_in_kept_beside_the_everyday_one()
    {
        var store = new TokenStore();
        Assert.True(store.Save(Session(accessToken: false) with
        {
            Administrator = new AdministratorSignIn { AccessToken = "admin-access", RefreshToken = "admin-refresh", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) },
        }));
        Assert.Contains("admin-refresh", File.ReadAllText(ProtostarPaths.CredentialsFile()));

        var (exit, output) = Logout(store);

        Assert.Equal(0, exit);
        Assert.Contains("the administrator's sign-in included", output);
        Assert.Null(store.Load(new Uri(Registry)));
        Assert.DoesNotContain("admin-", File.ReadAllText(ProtostarPaths.CredentialsFile()));
    }

    [Fact]
    public void Nothing_stored_is_not_logged_in_and_removes_nothing()
    {
        var store = new Store(null, removes: false);

        var (exit, output) = Logout(store);

        Assert.Equal(0, exit);
        Assert.Contains("Not signed in", output);
        Assert.Equal(0, store.Deletes);
    }

    [Fact]
    public void A_credentials_file_that_cannot_be_read_is_reported_with_its_file_and_left_alone()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(ProtostarPaths.CredentialsFile(), """{"registries":{"https://registry.example":{"registry":"https://registry.example","accessToken":"t"}}}""");
        var before = File.ReadAllText(ProtostarPaths.CredentialsFile());

        var (exit, output) = Logout(new TokenStore(_ => throw new IOException("The file is held by another process.")));

        Assert.Equal(1, exit);
        Assert.Contains("Not signed out", output);
        Assert.Contains(ProtostarPaths.CredentialsFile(), output);
        Assert.Contains("held by another process", output);
        Assert.DoesNotContain("Not signed in", output);
        Assert.Equal(before, File.ReadAllText(ProtostarPaths.CredentialsFile()));
    }

    private static StoredToken Session(bool accessToken) => new()
    {
        Registry = Registry,
        AccessToken = "t",
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
        IsAccessToken = accessToken,
    };

    private static (int Exit, string Output) Logout(ITokenStore store)
    {
        var services = new ServiceCollection();
        services.AddSingleton(store);
        services.AddSingleton<IEnvironmentToken>(new NoEnvironmentToken());
        var app = new CommandApp(new TypeRegistrar(services));
        app.Configure(config => config.AddBranch("auth", auth => auth.AddCommand<LogoutCommand>("logout")));

        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output),
            Interactive = InteractionSupport.No,
        });
        console.Profile.Width = 1000;
        using (FlowConsole.Capture(console))
            return (app.Run(["auth", "logout", "--registry", Registry]), output.ToString());
    }

    private sealed class Store(StoredToken? stored, bool removes) : ITokenStore
    {
        public int Deletes { get; private set; }

        public bool Save(StoredToken token, bool replaceCorrupt = false) => throw new NotSupportedException();

        public StoredToken? Load(Uri registry) => stored;

        public bool Delete(Uri registry)
        {
            Deletes++;
            return removes;
        }
    }

    private sealed class NoEnvironmentToken : IEnvironmentToken
    {
        public bool IsSet => false;

        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
