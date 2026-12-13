using Protostar.Cli.Update;

namespace Protostar.Cli.Install;

/// <summary>Which files and folders in an install folder are protostar's, so an uninstall removes those and nothing else.</summary>
/// <remarks>
/// The install folder is often shared (<c>~/.local/bin</c> also holds <c>claude</c>, pipx and uv tools), so ownership is
/// decided file by file, never by the folder's name or location. A folder goes only when it is empty afterwards.
/// </remarks>
internal static class InstalledFiles
{
    /// <summary>
    /// Lists the files a framework-dependent install copied besides the launcher, one path per line relative to the
    /// install folder. A single-file install has no list: its files have fixed names.
    /// </summary>
    public static string ListName => Path.GetFileNameWithoutExtension(InstallLocations.ExecutableName) + ".install-files";

    private static StringComparison Comparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Records <paramref name="relativePaths"/> as protostar's, adding to what an earlier install recorded.</summary>
    public static void Record(string dir, IEnumerable<string> relativePaths)
    {
        var listPath = Path.Combine(dir, ListName);
        var known = File.Exists(listPath) ? File.ReadAllLines(listPath) : [];
        var all = known.Concat(relativePaths.Select(p => p.Replace('\\', '/')))
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.FromComparison(Comparison));
        File.WriteAllLines(listPath, all);
    }

    /// <summary>The files of protostar's that exist in <paramref name="dir"/>.</summary>
    /// <remarks>A launcher that is a symbolic link counts as the link: what it points at is someone else's.</remarks>
    public static IReadOnlyList<string> Files(string dir)
    {
        var name = Path.GetFileNameWithoutExtension(InstallLocations.ExecutableName);
        var exe = Path.Combine(dir, InstallLocations.ExecutableName);
        var files = new List<string>();
        // Before the launcher, which the caller deletes and whose name finds these.
        files.AddRange(new InstalledBinary(exe, followLink: false).Leftovers());
        files.Add(exe);
        files.AddRange(new[] { ".dll", ".deps.json", ".runtimeconfig.json", ".pdb" }.Select(ext => Path.Combine(dir, name + ext)));
        files.AddRange(Listed(dir));
        files.Add(Path.Combine(dir, ListName));
        return files
            .Where(f => File.Exists(f) || IsLink(f))
            .Distinct(StringComparer.FromComparison(Comparison))
            .ToList();
    }

    /// <summary>
    /// The folders to remove, deepest first, each only if it is empty by then: the subfolders the install list names,
    /// then <paramref name="dir"/> itself unless it is a link, a root, the home folder or the current folder.
    /// </summary>
    public static IReadOnlyList<string> Folders(string dir)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        var folders = Listed(dir)
            .SelectMany(Ancestors)
            .Distinct(StringComparer.FromComparison(Comparison))
            .Where(f => Directory.Exists(f) && !IsLink(f))
            .OrderByDescending(f => f.Length)
            .ToList();
        if (MayRemove(full))
            folders.Add(full);
        return folders;

        // Every folder between a listed file and the install folder, exclusive of the install folder.
        IEnumerable<string> Ancestors(string file)
        {
            for (var parent = Path.GetDirectoryName(file); parent is not null && IsInside(full, parent); parent = Path.GetDirectoryName(parent))
                yield return parent;
        }
    }

    /// <summary>True when <paramref name="dir"/> directly holds something besides <paramref name="files"/> and <paramref name="folders"/>.</summary>
    public static bool HoldsOthers(string dir, IReadOnlyCollection<string> files, IReadOnlyCollection<string> folders)
    {
        if (!Directory.Exists(dir))
            return false;
        var ours = new HashSet<string>(files.Concat(folders).Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))),
            StringComparer.FromComparison(Comparison));
        return Directory.EnumerateFileSystemEntries(dir)
            .Any(entry => !ours.Contains(Path.GetFullPath(entry)));
    }

    /// <summary>Removes the folders from <see cref="Folders"/> that are empty, and leaves the rest.</summary>
    public static void RemoveEmptyFolders(IEnumerable<string> folders)
    {
        foreach (var folder in folders)
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Something still uses it; an empty folder left behind does no harm.
            }
        }
    }

    // The files the install list names that lie inside the folder. A line that leads outside it is ignored, so a
    // damaged or edited list cannot make an uninstall delete anything elsewhere.
    private static IEnumerable<string> Listed(string dir)
    {
        var listPath = Path.Combine(dir, ListName);
        if (!File.Exists(listPath))
            return [];
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        return File.ReadAllLines(listPath)
            .Where(line => line.Length > 0 && !Path.IsPathRooted(line))
            .Select(line => Path.GetFullPath(Path.Combine(full, line)))
            .Where(path => IsInside(full, path))
            .ToList();
    }

    private static bool IsInside(string folder, string path) =>
        path.StartsWith(folder + Path.DirectorySeparatorChar, Comparison);

    private static bool MayRemove(string folder)
    {
        if (IsLink(folder) || Path.GetPathRoot(folder) is { } root && Same(root, folder))
            return false;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return !(home.Length > 0 && Same(home, folder)) && !Same(Directory.GetCurrentDirectory(), folder);
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), Comparison);

    // A symbolic link or, on Windows, a junction: removing one removes the link and leaves what it points at.
    private static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;
}
