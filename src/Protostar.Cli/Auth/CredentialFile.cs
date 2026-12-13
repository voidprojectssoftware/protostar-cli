using System.Text.Json;
using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Auth;

/// <summary>
/// The on-disk credential store: a single JSON file under <see cref="ProtostarPaths.ConfigDir"/>,
/// holding one session per registry (keyed by registry authority). Written atomically (temp file +
/// move) and locked down to the owner (0600 file, 0700 dir) on Unix; on Windows it relies on the
/// per-user profile ACL. Tokens are plaintext at rest, protected by filesystem permissions.
/// </summary>
internal sealed class CredentialFile
{
    public Dictionary<string, StoredToken> Registries { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Reads the store; a file that does not exist is one with no sessions.</summary>
    /// <param name="readText">Reads the text of the file at a path: <see cref="ReadText"/>, or in tests one that fails as a held file does.</param>
    /// <remarks>
    /// Every save reads the file, changes one registry and writes the whole file back, so a read that failed must never
    /// pass for an empty store: the write would drop every other registry's session. A read that fails is retried as
    /// <see cref="FileRetry"/> retries a move, since on Windows a replace in progress or a scanner holding the file
    /// refuses it for a moment.
    /// </remarks>
    /// <exception cref="CredentialsUnreadableException">The file exists but could not be read, or is not a credential store.</exception>
    public static CredentialFile Read(Func<string, string> readText)
    {
        var path = ProtostarPaths.CredentialsFile();
        var json = string.Empty;
        try
        {
            FileRetry.Run(path, () => json = readText(path));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new CredentialFile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CredentialsUnreadableException(path, corrupt: false, ex);
        }

        try
        {
            return JsonSerializer.Deserialize<CredentialFile>(json, AuthJson.Default)
                ?? throw new JsonException("The file holds null rather than a credential store.");
        }
        catch (JsonException ex)
        {
            throw new CredentialsUnreadableException(path, corrupt: true, ex);
        }
    }

    /// <summary>The text of the file at <paramref name="path"/>.</summary>
    /// <remarks>Shares write and delete, so that holding the file to read it never stops another protostar replacing it.</remarks>
    internal static string ReadText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public void Write()
    {
        var dir = ProtostarPaths.ConfigDir();
        Directory.CreateDirectory(dir);
        RestrictToOwner(dir, isDirectory: true);

        var path = ProtostarPaths.CredentialsFile();
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");

        File.WriteAllText(temp, JsonSerializer.Serialize(this, AuthJson.Default));
        RestrictToOwner(temp, isDirectory: false);

        // Atomic replace so a crash mid-write can never leave a corrupt store.
        FileRetry.Replace(temp, path);
    }

    private static void RestrictToOwner(string path, bool isDirectory)
    {
        if (OperatingSystem.IsWindows())
            return; // Protected by the per-user profile ACL.

        var mode = isDirectory
            ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            : UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(path, mode);
    }
}

/// <summary>The credential store exists but could not be read, so whether this machine is signed in is not known.</summary>
/// <remarks>
/// Not an <see cref="IOException"/>, so that nothing which treats those as best effort mistakes it for "no sessions". The
/// message names the file and what to do, for people.
/// </remarks>
internal sealed class CredentialsUnreadableException : Exception
{
    public CredentialsUnreadableException(string path, bool corrupt, Exception inner)
        : base(corrupt
            ? $"The sign-ins in {path} could not be read: it is not a valid credentials file ({inner.Message}). Run `protostar auth login` to sign in again, which replaces it."
            : $"The sign-ins in {path} could not be read: {inner.Message} Check that you can read it and that nothing else holds it, then try again.",
            inner)
    {
        Path = path;
        Corrupt = corrupt;
    }

    /// <summary>The credentials file.</summary>
    public string Path { get; }

    /// <summary>Whether the file was read but is not a credential store, rather than not read at all.</summary>
    /// <remarks>Only signing in again on purpose may replace a corrupt file; nothing may write over one that was not read.</remarks>
    public bool Corrupt { get; }
}
