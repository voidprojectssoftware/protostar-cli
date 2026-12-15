namespace Protostar.Cli.Memory;

/// <summary>A memory file's id as typed: the whole id (registry ADR 0009), or its start, at least <see cref="ShortLength"/> characters.</summary>
/// <remarks>
/// Sessions are named by the first 8 characters of their key, and a whole UUID to copy for memory was the odd one out
/// (council wave 6). Tables and search print the short form; the registry is asked for the files whose id starts with it.
/// </remarks>
internal readonly record struct MemoryFileId
{
    /// <summary>How many characters the short form has, and the fewest a start may have.</summary>
    public const int ShortLength = 8;

    private MemoryFileId(string text) => Text = text.ToLowerInvariant();

    /// <summary>The id or its start, lowercase, as typed.</summary>
    public string Text { get; }

    /// <summary>The whole id when one was given; <c>null</c> for a start, which the registry's list resolves.</summary>
    public Guid? Whole => Guid.TryParse(Text, out var id) ? id : null;

    /// <summary>Whether <paramref name="text"/> is a whole id or the start of one, and that id.</summary>
    public static bool TryParse(string? text, out MemoryFileId id)
    {
        id = default;
        if (text is null)
            return false;
        var trimmed = text.Trim();
        if (Guid.TryParse(trimmed, out _)
            || (trimmed.Count(Uri.IsHexDigit) >= ShortLength && trimmed.Length <= 36 && trimmed.All(c => Uri.IsHexDigit(c) || c == '-') && Uri.IsHexDigit(trimmed[0])))
        {
            id = new MemoryFileId(trimmed);
            return true;
        }

        return false;
    }

    /// <summary>The short form of <paramref name="id"/>, its first 8 characters, as tables and search print it.</summary>
    public static string Short(Guid id) => id.ToString()[..ShortLength];

    /// <summary>Whether <paramref name="id"/> starts with this.</summary>
    public bool Matches(Guid id) => id.ToString().StartsWith(Text, StringComparison.Ordinal);

    public static implicit operator MemoryFileId(Guid id) => new(id.ToString());

    public override string ToString() => Text;
}
