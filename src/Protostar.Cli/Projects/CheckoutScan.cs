namespace Protostar.Cli.Projects;

/// <summary>Finds git checkouts at a fixed depth below a folder, without crawling the disk.</summary>
/// <remarks>
/// A checkout is a folder with a <c>.git</c> folder, or a <c>.git</c> file as a worktree or submodule has. Only the
/// folder itself and the levels below it that <c>depth</c> allows are looked at, so a search is a few directory listings,
/// never a walk of the disk. A folder that cannot be listed is passed over.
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

    private static void Look(string folder, int depth, List<string> found)
    {
        if (!Directory.Exists(folder))
            return;
        if (IsCheckout(folder))
            found.Add(folder);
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

        foreach (var child in children)
            Look(child, depth - 1, found);
    }

    private static bool IsCheckout(string folder) =>
        Directory.Exists(Path.Combine(folder, ".git")) || File.Exists(Path.Combine(folder, ".git"));
}
