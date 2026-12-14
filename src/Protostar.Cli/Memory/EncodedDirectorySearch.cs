using System.Security;

namespace Protostar.Cli.Memory;

/// <summary>Finds the directories on disk whose harness folder name is a given one, by encoding real paths forward.</summary>
/// <remarks>
/// What a memory folder with no transcript and no record falls back on (cli#218): Claude Code deletes old transcripts but
/// never memory. The name is never decoded into a path (ADR 0002: '-' stands for many characters). The search lists one
/// directory at a time from each root, keeps only the children whose own encoding the name could continue, and accepts a
/// directory whose encoding is the whole name. A child that cannot match is never listed, so a search costs about one
/// listing per level of the path, plus one per sibling the name cannot tell apart (<c>my-repo</c> and <c>my</c>).
/// </remarks>
internal interface IEncodedDirectorySearch
{
    /// <summary>Every existing directory whose encoding by <paramref name="encode"/> is <paramref name="name"/>.</summary>
    EncodedDirectoryMatches Find(string name, Func<string, string> encode);
}

/// <summary>What a search found.</summary>
/// <param name="Directories">The directories whose encoding is the name, in the order they were found.</param>
/// <param name="Exhausted">Whether it stopped at its limit of directories listed, so there may be more.</param>
internal sealed record EncodedDirectoryMatches(IReadOnlyList<string> Directories, bool Exhausted)
{
    /// <summary>The one directory found, when the search finished and found exactly one; otherwise <c>null</c>.</summary>
    public string? Only => !Exhausted && Directories.Count == 1 ? Directories[0] : null;
}

/// <summary>Production <see cref="IEncodedDirectorySearch"/>, over the file system from each drive root.</summary>
internal sealed class EncodedDirectorySearch : IEncodedDirectorySearch
{
    /// <summary>The most directories one search lists before it gives up.</summary>
    /// <remarks>A path ten levels deep with a few look-alike siblings at each level lists a few dozen.</remarks>
    internal const int MaxListed = 1000;

    private readonly IReadOnlyList<string> _roots;
    private readonly Func<string, IEnumerable<string>> _children;
    private readonly int _maxListed;

    /// <summary>A search of the whole file system: every drive root on Windows, <c>/</c> elsewhere.</summary>
    public EncodedDirectorySearch()
        : this(OperatingSystem.IsWindows() ? Directory.GetLogicalDrives() : ["/"], Directory.EnumerateDirectories, MaxListed)
    {
    }

    /// <summary>A search from <paramref name="roots"/>, listing a directory's children with <paramref name="children"/>.</summary>
    /// <param name="children">The full paths of a directory's subdirectories, as the file system names them.</param>
    public EncodedDirectorySearch(IReadOnlyList<string> roots, Func<string, IEnumerable<string>> children, int maxListed = MaxListed)
    {
        _roots = roots;
        _children = children;
        _maxListed = maxListed;
    }

    /// <inheritdoc />
    public EncodedDirectoryMatches Find(string name, Func<string, string> encode)
    {
        var found = new List<string>();
        var listed = 0;
        // The paths are only ever the ones the listing returned, so each separator is the platform's and the case is
        // the directory's own, which the ordinal comparison below needs on a file system that ignores case.
        var pending = new Stack<string>(_roots.Where(r => CouldContain(encode(r), name)).Reverse());
        foreach (var root in _roots.Where(r => encode(r) == name))
            found.Add(root);

        while (pending.TryPop(out var directory))
        {
            if (listed++ == _maxListed)
                return new EncodedDirectoryMatches(found, Exhausted: true);

            foreach (var child in Children(directory).Order(StringComparer.Ordinal).Reverse())
            {
                var encoded = encode(child);
                if (encoded == name)
                    found.Add(child);
                else if (CouldContain(encoded, name))
                    pending.Push(child);
            }
        }

        return new EncodedDirectoryMatches(found, Exhausted: false);
    }

    // A directory whose encoding is `encoded` can hold one encoding to `name` only when the name goes on past it with a
    // separator. A root's own encoding already ends in one ("-" for "/", "C--" for "C:\"), so it needs only the prefix.
    private static bool CouldContain(string encoded, string name) =>
        name.Length > encoded.Length && name.StartsWith(encoded, StringComparison.Ordinal) &&
        (encoded.EndsWith('-') || name[encoded.Length] == '-');

    private List<string> Children(string directory)
    {
        try
        {
            return [.. _children(directory)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Windows junctions such as "Application Data" refuse a listing; a directory we cannot read holds no match we could confirm.
            return [];
        }
    }
}
