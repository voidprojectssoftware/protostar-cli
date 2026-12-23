namespace Protostar.Cli.Auth;

/// <summary>
/// Reads and writes <see cref="StoredToken"/> sessions in the on-disk credential store, one per
/// registry. Injected into the auth commands so they can be tested without touching the real
/// <c>~/.protostar/credentials.json</c>. See <see cref="TokenStore"/> for the production implementation.
/// </summary>
internal interface ITokenStore
{
    /// <summary>Persists the session. Returns false if the store can't be read or written.</summary>
    /// <param name="token">The session, kept beside every other registry's.</param>
    /// <param name="replaceCorrupt">
    /// Whether a store that is not a valid credentials file may be replaced by one holding only <paramref name="token"/>: for a
    /// sign-in the user asked for, which is how they recover from one. A store that could not be read at all is never written over.
    /// </param>
    bool Save(StoredToken token, bool replaceCorrupt = false);

    /// <summary>Loads the stored session for the registry, or null if there is none.</summary>
    /// <exception cref="CredentialsUnreadableException">The store exists but could not be read, so whether there is a session is not known.</exception>
    StoredToken? Load(Uri registry);

    /// <summary>Removes the stored session for the registry. Returns false if the store can't be read or written.</summary>
    /// <remarks>True when nothing was stored, since there is then nothing left to remove.</remarks>
    bool Delete(Uri registry);

    /// <summary>Takes the lock every protostar on this machine holds to refresh a stored sign-in, waiting up to <paramref name="wait"/>.</summary>
    /// <returns>The lock, released when disposed; <c>null</c> when another held it for all of <paramref name="wait"/>.</returns>
    /// <remarks>
    /// A refresh reads the stored token again once it holds this, since another protostar may have refreshed while it waited, and
    /// saves the new one before letting go (cli#415). A store that is not shared with other processes needs no lock, so by
    /// default there is none to wait for.
    /// </remarks>
    Task<IDisposable?> LockAsync(TimeSpan wait, CancellationToken cancellationToken) => Task.FromResult<IDisposable?>(NoLock.Instance);
}

/// <summary>The lock of a store no other process shares: nothing to hold.</summary>
internal sealed class NoLock : IDisposable
{
    public static readonly NoLock Instance = new();

    public void Dispose()
    {
    }
}
