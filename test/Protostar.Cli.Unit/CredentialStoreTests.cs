using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// In-process tests for the file-based credential store. Each test redirects
/// <c>PROTOSTAR_CONFIG_DIR</c> at a throwaway temp folder, so nothing touches the real
/// <c>~/.protostar</c>. Tests within a class run sequentially in xUnit, so the process-global env
/// var is safe here.
/// </summary>
[Collection("ProtostarConfigDir")]
public sealed class CredentialStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string? _previous;

    public CredentialStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "protostar-credtest-" + Guid.NewGuid().ToString("N"));
        _previous = Environment.GetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar);
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _dir);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _previous);
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Save_then_load_round_trips_a_large_token()
    {
        var store = new TokenStore();
        var registry = new Uri("https://localhost:7443");
        var token = new StoredToken
        {
            Registry = "https://localhost:7443",
            // Deliberately larger than the Windows Credential Manager blob limit (2560 bytes) that
            // the old OS-keychain store choked on.
            AccessToken = new string('a', 4000),
            RefreshToken = "refresh-xyz",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            Login = "alice",
            Name = "Alice",
            Subject = "user-1",
        };

        Assert.True(store.Save(token));

        var loaded = store.Load(registry);
        Assert.NotNull(loaded);
        Assert.Equal(token.AccessToken, loaded!.AccessToken);
        Assert.Equal("alice", loaded.Login);
        Assert.True(File.Exists(ProtostarPaths.CredentialsFile()));
    }

    [Fact]
    public void Delete_removes_the_session()
    {
        var store = new TokenStore();
        var registry = new Uri("https://localhost:7443");
        store.Save(new StoredToken
        {
            Registry = "https://localhost:7443",
            AccessToken = "t",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
        });

        Assert.True(store.Delete(registry));

        Assert.Null(store.Load(registry));
    }

    [Fact]
    public void Delete_with_nothing_stored_succeeds()
    {
        Assert.True(new TokenStore().Delete(new Uri("https://localhost:7443")));
    }

    [Fact]
    public void Delete_that_cannot_rewrite_the_file_says_so_and_keeps_the_session()
    {
        if (!OperatingSystem.IsWindows())
            return; // Elsewhere an open file never stops the replace, and nothing else makes it fail without root.

        var store = new TokenStore();
        var registry = new Uri("https://localhost:7443");
        store.Save(new StoredToken
        {
            Registry = "https://localhost:7443",
            AccessToken = "t",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
        });

        // Held open as a scanner or another protostar reading it would, without the FileShare.Delete a replace needs.
        using (new FileStream(ProtostarPaths.CredentialsFile(), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(store.Delete(registry));

        Assert.NotNull(store.Load(registry));
    }

    [Fact]
    public void Sessions_for_different_registries_are_independent()
    {
        var store = new TokenStore();
        store.Save(new StoredToken { Registry = "https://a.example", AccessToken = "ta", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1), Login = "a" });
        store.Save(new StoredToken { Registry = "https://b.example", AccessToken = "tb", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1), Login = "b" });

        Assert.Equal("a", store.Load(new Uri("https://a.example"))!.Login);
        Assert.Equal("b", store.Load(new Uri("https://b.example"))!.Login);
    }

    [Fact]
    public void Credentials_file_is_owner_only_on_unix()
    {
        if (OperatingSystem.IsWindows())
            return; // Windows relies on the per-user profile ACL, not Unix file modes.

        new TokenStore().Save(new StoredToken
        {
            Registry = "https://localhost:7443",
            AccessToken = "t",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
        });

        var mode = File.GetUnixFileMode(ProtostarPaths.CredentialsFile());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
    }

    // ── a file that cannot be read (#207) ────────────────────────────────────────

    private static StoredToken Token(string registry, string login) =>
        new() { Registry = registry, AccessToken = "t-" + login, ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1), Login = login };

    private static Func<string, string> Failing(Exception failure) => _ => throw failure;

    [Fact]
    public void A_save_whose_read_fails_keeps_the_other_registries_and_writes_nothing()
    {
        Assert.True(new TokenStore().Save(Token("https://a.example", "a")));
        var before = File.ReadAllBytes(ProtostarPaths.CredentialsFile());
        var reads = 0;
        var held = new TokenStore(_ =>
        {
            reads++;
            throw new IOException("The process cannot access the file because it is being used by another process.");
        });

        Assert.False(held.Save(Token("https://b.example", "b")));

        Assert.True(reads > 1, "the read is retried before the save gives up");
        Assert.Equal(before, File.ReadAllBytes(ProtostarPaths.CredentialsFile()));
        Assert.Equal("a", new TokenStore().Load(new Uri("https://a.example"))!.Login);
        Assert.Null(new TokenStore().Load(new Uri("https://b.example")));
        Assert.Equal(["credentials.json"], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void A_delete_whose_read_fails_removes_nothing()
    {
        new TokenStore().Save(Token("https://a.example", "a"));
        new TokenStore().Save(Token("https://b.example", "b"));
        var before = File.ReadAllBytes(ProtostarPaths.CredentialsFile());

        Assert.False(new TokenStore(Failing(new UnauthorizedAccessException("Access denied."))).Delete(new Uri("https://a.example")));

        Assert.Equal(before, File.ReadAllBytes(ProtostarPaths.CredentialsFile()));
    }

    [Fact]
    public void A_read_that_fails_for_a_moment_is_retried_and_the_save_keeps_every_session()
    {
        new TokenStore().Save(Token("https://a.example", "a"));
        var failures = 3;
        var flaky = new TokenStore(path => failures-- > 0 ? throw new IOException("Held for a moment.") : CredentialFile.ReadText(path));

        Assert.True(flaky.Save(Token("https://b.example", "b")));

        Assert.Equal("a", new TokenStore().Load(new Uri("https://a.example"))!.Login);
        Assert.Equal("b", new TokenStore().Load(new Uri("https://b.example"))!.Login);
    }

    [Fact]
    public void A_load_whose_read_fails_says_so_with_the_path_rather_than_finding_no_session()
    {
        new TokenStore().Save(Token("https://a.example", "a"));

        var error = Assert.Throws<CredentialsUnreadableException>(() =>
            new TokenStore(Failing(new IOException("The file is held by another process."))).Load(new Uri("https://a.example")));

        Assert.False(error.Corrupt);
        Assert.Equal(ProtostarPaths.CredentialsFile(), error.Path);
        Assert.Contains(ProtostarPaths.CredentialsFile(), error.Message);
        Assert.Contains("held by another process", error.Message);
    }

    [Fact]
    public void A_missing_file_is_still_no_session()
    {
        var store = new TokenStore();

        Assert.Null(store.Load(new Uri("https://a.example")));
        Assert.True(store.Delete(new Uri("https://a.example")));
        Assert.False(File.Exists(ProtostarPaths.CredentialsFile()));
    }

    [Fact]
    public void A_file_that_goes_while_it_is_read_is_no_session()
    {
        Assert.Null(new TokenStore(Failing(new FileNotFoundException("Gone."))).Load(new Uri("https://a.example")));
    }

    [Fact]
    public void A_corrupt_file_is_reported_and_kept_until_a_sign_in_replaces_it()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(ProtostarPaths.CredentialsFile(), "{ not json");
        var store = new TokenStore();

        var error = Assert.Throws<CredentialsUnreadableException>(() => store.Load(new Uri("https://a.example")));
        Assert.True(error.Corrupt);
        Assert.Contains("protostar auth login", error.Message);

        Assert.False(store.Save(Token("https://a.example", "refreshed")));
        Assert.False(store.Delete(new Uri("https://a.example")));
        Assert.Equal("{ not json", File.ReadAllText(ProtostarPaths.CredentialsFile()));

        Assert.True(store.Save(Token("https://a.example", "a"), replaceCorrupt: true));
        Assert.Equal("a", store.Load(new Uri("https://a.example"))!.Login);
    }

    [Fact]
    public void A_sign_in_never_replaces_a_file_that_could_not_be_read()
    {
        new TokenStore().Save(Token("https://a.example", "a"));
        var before = File.ReadAllBytes(ProtostarPaths.CredentialsFile());

        Assert.False(new TokenStore(Failing(new IOException("Held."))).Save(Token("https://b.example", "b"), replaceCorrupt: true));

        Assert.Equal(before, File.ReadAllBytes(ProtostarPaths.CredentialsFile()));
    }

    [Fact]
    public void A_file_held_open_on_windows_stops_the_save_and_keeps_every_session()
    {
        if (!OperatingSystem.IsWindows())
            return; // Elsewhere nothing stops another process reading a file it holds open.

        var store = new TokenStore();
        store.Save(Token("https://a.example", "a"));
        var before = File.ReadAllBytes(ProtostarPaths.CredentialsFile());

        // Held without sharing read, as a scanner or a backup tool may.
        using (new FileStream(ProtostarPaths.CredentialsFile(), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(store.Save(Token("https://b.example", "b")));
            Assert.Throws<CredentialsUnreadableException>(() => store.Load(new Uri("https://a.example")));
        }

        Assert.Equal(before, File.ReadAllBytes(ProtostarPaths.CredentialsFile()));
        Assert.Equal("a", store.Load(new Uri("https://a.example"))!.Login);
        Assert.Null(store.Load(new Uri("https://b.example")));
    }

    [Fact]
    public void A_file_held_open_on_windows_for_a_moment_is_waited_for_and_the_save_keeps_every_session()
    {
        if (!OperatingSystem.IsWindows())
            return; // Elsewhere nothing stops another process reading a file it holds open.

        var store = new TokenStore();
        store.Save(Token("https://a.example", "a"));

        // The holder lets go once the save has been refused, not after a timer: a timer raced the retries, and on a loaded
        // runner it fired after the last of them (#282).
        var holder = new FileStream(ProtostarPaths.CredentialsFile(), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var refusals = 0;
        using (FileRetry.OnRefused(() =>
        {
            refusals++;
            holder.Dispose();
        }))
        {
            try
            {
                Assert.True(store.Save(Token("https://b.example", "b")));
            }
            finally
            {
                holder.Dispose();
            }
        }

        Assert.Equal(1, refusals);

        Assert.Equal("a", store.Load(new Uri("https://a.example"))!.Login);
        Assert.Equal("b", store.Load(new Uri("https://b.example"))!.Login);
    }
}
