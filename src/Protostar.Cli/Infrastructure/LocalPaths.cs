namespace Protostar.Cli.Infrastructure;

/// <summary>Questions about where a path on this machine is.</summary>
internal static class LocalPaths
{
    /// <summary>Whether <paramref name="path"/> is inside <paramref name="folder"/>, below it at any depth; the folder itself is not.</summary>
    /// <remarks>Both are made full first. Case counts on Linux only, as the file systems of Windows and macOS ignore it by default.</remarks>
    public static bool IsUnder(string folder, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return Path.GetFullPath(path).StartsWith(root, comparison);
    }
}
