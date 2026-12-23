using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Auth;

/// <summary>
/// Reads and writes <see cref="StoredToken"/> sessions in the on-disk <see cref="CredentialFile"/>
/// (<c>~/.protostar/credentials.json</c>), one per registry. Degrades gracefully when the file
/// can't be written: <see cref="Save"/> and <see cref="Delete"/> return false rather than throwing.
/// </summary>
internal sealed class TokenStore : ITokenStore
{
    // How often a refresh waiting for another's asks for the lock again.
    private static readonly TimeSpan LockPause = TimeSpan.FromMilliseconds(100);

    private readonly Func<string, string> _readText;

    public TokenStore()
        : this(CredentialFile.ReadText)
    {
    }

    /// <summary>For tests: reads the credentials file through <paramref name="readText"/>, which may fail as a held file does.</summary>
    internal TokenStore(Func<string, string> readText) => _readText = readText;

    /// <inheritdoc />
    public bool Save(StoredToken token, bool replaceCorrupt = false)
    {
        try
        {
            CredentialFile file;
            try
            {
                file = CredentialFile.Read(_readText);
            }
            catch (CredentialsUnreadableException ex) when (ex.Corrupt && replaceCorrupt)
            {
                file = new CredentialFile();
            }

            file.Registries[Key(new Uri(token.Registry))] = token;
            file.Write();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or CredentialsUnreadableException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public StoredToken? Load(Uri registry) =>
        CredentialFile.Read(_readText).Registries.TryGetValue(Key(registry), out var token) ? token : null;

    /// <inheritdoc />
    public bool Delete(Uri registry)
    {
        try
        {
            var file = CredentialFile.Read(_readText);
            if (file.Registries.Remove(Key(registry)))
                file.Write();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or CredentialsUnreadableException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// A file beside the credentials, opened with <see cref="FileShare.None"/>: Windows refuses a second open outright, and .NET on
    /// Linux and macOS takes an exclusive <c>flock</c> on it, which every other protostar asks for too. The lock goes with the handle,
    /// so a process that dies lets go. The file is left in place: deleted on close, a process opening it as it went would lock a file
    /// no one else could see.
    /// </remarks>
    public async Task<IDisposable?> LockAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        var path = ProtostarPaths.CredentialsFile() + ".lock";
        var dir = ProtostarPaths.ConfigDir();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                Directory.CreateDirectory(dir);
                OwnerOnly.Restrict(dir, isDirectory: true);
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
            }
            catch (UnauthorizedAccessException)
            {
                // A folder this user cannot write in has no lock to share, and no new token could be saved there anyway: the
                // refresh goes on unlocked, as every refresh did before.
                return NoLock.Instance;
            }
            catch (IOException) when (waited.Elapsed < wait)
            {
                await Task.Delay(LockPause, cancellationToken);
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    private static string Key(Uri registry) => RegistryEndpoint.CredentialKey(registry);
}
