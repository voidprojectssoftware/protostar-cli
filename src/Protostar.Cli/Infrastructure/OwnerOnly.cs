namespace Protostar.Cli.Infrastructure;

/// <summary>Restricts a file or folder in protostar's folder to the user who owns it.</summary>
/// <remarks>
/// On Unix, 0600 for a file and 0700 for a folder. On Windows the per-user profile's ACL already keeps others out, so
/// nothing is changed. Used for every file that may hold a secret: the credential store, and <c>config.json</c>, which can
/// hold a collector's API key in <c>telemetry.headers</c>.
/// </remarks>
internal static class OwnerOnly
{
    /// <summary>Makes <paramref name="path"/> readable and writable by its owner alone.</summary>
    public static void Restrict(string path, bool isDirectory)
    {
        if (OperatingSystem.IsWindows())
            return;

        var mode = isDirectory
            ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            : UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(path, mode);
    }
}
