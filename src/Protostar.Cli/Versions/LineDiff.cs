namespace Protostar.Cli.Versions;

/// <summary>A unified diff of two texts, line by line, as <c>diff -u</c> prints it.</summary>
/// <remarks>
/// The registry computes configuration diffs itself (<c>config-diff</c>), but a skill's or agent's versions are diffed here,
/// from two downloads, because the registry serves every version and nothing else needs the comparison. A longest common
/// subsequence is enough for files of a skill's size; past <see cref="MaxCells"/> line pairs the texts are only reported as
/// different.
/// </remarks>
internal static class LineDiff
{
    /// <summary>The most line pairs compared, about 4 MB of table: two files of 2,000 lines each.</summary>
    internal const long MaxCells = 4_000_000;

    /// <summary>The unified diff of <paramref name="before"/> and <paramref name="after"/>: hunk headers and lines starting with a space, <c>-</c> or <c>+</c>.</summary>
    /// <param name="before">The older text.</param>
    /// <param name="after">The newer text.</param>
    /// <param name="context">The unchanged lines kept around each change.</param>
    /// <returns>No lines when the texts are the same; <c>null</c> when they are too long to compare.</returns>
    /// <remarks>Line endings are not compared: <c>\r\n</c> and <c>\n</c> are the same line.</remarks>
    public static IReadOnlyList<string>? Unified(string before, string after, int context = 3)
    {
        var a = Lines(before);
        var b = Lines(after);
        if ((long)a.Length * b.Length > MaxCells)
            return null;

        var ops = Edits(a, b);
        var output = new List<string>();
        var i = 0;
        while (i < ops.Count)
        {
            if (ops[i].Kind == ' ')
            {
                i++;
                continue;
            }

            // A hunk runs from `context` lines before this change to `context` lines after the last change within reach.
            var start = Math.Max(0, i - context);
            var end = i;
            while (end < ops.Count)
            {
                if (ops[end].Kind != ' ')
                {
                    end++;
                    continue;
                }

                var run = end;
                while (run < ops.Count && ops[run].Kind == ' ')
                    run++;
                if (run == ops.Count || run - end > 2 * context)
                {
                    end = Math.Min(ops.Count, end + context);
                    break;
                }

                end = run;
            }

            var hunk = ops.GetRange(start, end - start);
            var oldStart = hunk.FirstOrDefault(o => o.Kind != '+').OldLine;
            var newStart = hunk.FirstOrDefault(o => o.Kind != '-').NewLine;
            var oldCount = hunk.Count(o => o.Kind != '+');
            var newCount = hunk.Count(o => o.Kind != '-');
            output.Add($"@@ -{Range(oldStart, oldCount, ops, start, '+')} +{Range(newStart, newCount, ops, start, '-')} @@");
            output.AddRange(hunk.Select(o => o.Kind + o.Text));
            i = end;
        }

        return output;
    }

    // diff -u numbers a hunk from 1, and an empty side by the line before it.
    private static string Range(int first, int count, List<Edit> ops, int start, char other)
    {
        if (count > 0)
            return count == 1 ? $"{first + 1}" : $"{first + 1},{count}";
        var before = ops.Take(start).Count(o => o.Kind != other);
        return $"{before},0";
    }

    private static string[] Lines(string text)
    {
        if (text.Length == 0)
            return [];
        var lines = text.Replace("\r\n", "\n").Split('\n');
        return text.EndsWith('\n') ? lines[..^1] : lines;
    }

    // The edit script from a longest common subsequence table, built from the end so the walk goes forwards; a removal
    // comes before the addition that replaces it, as diff -u prints them.
    private static List<Edit> Edits(string[] a, string[] b)
    {
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        }

        var ops = new List<Edit>(a.Length + b.Length);
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y])
                ops.Add(new Edit(' ', a[x], x++, y++));
            else if (x < a.Length && (y == b.Length || lcs[x + 1, y] >= lcs[x, y + 1]))
                ops.Add(new Edit('-', a[x], x++, y));
            else
                ops.Add(new Edit('+', b[y], x, y++));
        }

        return ops;
    }

    // One line of the edit script: kept (' '), removed ('-') or added ('+'), with its 0-based line in each text.
    private readonly record struct Edit(char Kind, string Text, int OldLine, int NewLine);
}
