namespace Protostar.Cli.Auth;

/// <summary>
/// Reads and writes <see cref="StoredToken"/> sessions in the on-disk <see cref="CredentialFile"/>
/// (<c>~/.protostar/credentials.json</c>), one per registry. Degrades gracefully when the file
/// can't be written: <see cref="Save"/> and <see cref="Delete"/> return false rather than throwing.
/// </summary>
internal sealed class TokenStore : ITokenStore
{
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

    private static string Key(Uri registry) => RegistryEndpoint.CredentialKey(registry);
}
