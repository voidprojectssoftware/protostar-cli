namespace Protostar.Cli.Projects;

/// <summary>Finds git checkouts at a fixed depth below a folder, without crawling the disk.</summary>
/// <remarks>
/// A checkout is a folder with a <c>.git</c> folder, or a <c>.git</c> file as a worktree or submodule has. Only the
/// folder itself and the levels below it that <c>depth</c> allows are looked at, so a search is a few directory listings,
/// never a walk of the disk. A folder that cannot be listed is passed over, and so are hidden folders (<c>.git</c>,
/// <c>.cache</c>) and <c>node_modules</c>, which hold no checkout of their own but can be huge. Nothing below a checkout
/// is looked in: the first checkout on a path is the one found (cli#346).
/// </remarks>
internal static class CheckoutScan
{
    /// <summary>The checkouts at <paramref name="folder"/> and up to <paramref name="depth"/> levels below it, in path order.</summary>
    /// <param name="folder">Where to start; a missing folder has none.</param>
    /// <param name="depth">How many levels of subfolders to look in: 1 for its direct subfolders, 0 for the folder alone.</param>
    public static IReadOnlyList<string> Under(string folder, int depth)
    {
        var found = new List<string>();
        Look(Path.GetFullPath(folder), depth, found);
        return found;
    }

    /// <summary>Whether <paramref name="path"/> is inside <paramref name="folder"/>, not the folder itself.</summary>
    /// <remarks>
    /// Compared as full paths the way this system does: either separator on Windows, and ignoring case there, as its file
    /// system does. A plain prefix test with one separator and exact case would miss a checkout on Windows.
    /// </remarks>
    public static bool Holds(string folder, string path)
    {
        // GetFullPath turns either separator into the system's own; only the comparison's case rule is left to choose.
        var inside = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(inside, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static void Look(string folder, int depth, List<string> found)
    {
        if (!Directory.Exists(folder))
            return;
        if (IsCheckout(folder))
        {
            found.Add(folder);
            return;
        }

        if (depth == 0)
            return;

        IEnumerable<string> children;
        try
        {
            children = Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var child in children.Where(c => !Skipped(Path.GetFileName(c))))
            Look(child, depth - 1, found);
    }

    private static bool Skipped(string name) => name.StartsWith('.') || name == "node_modules";

    private static bool IsCheckout(string folder) =>
        Directory.Exists(Path.Combine(folder, ".git")) || File.Exists(Path.Combine(folder, ".git"));
}
