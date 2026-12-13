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
}
