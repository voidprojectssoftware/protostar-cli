using System.Globalization;
using System.Text;
using Spectre.Console;

namespace Protostar.Cli;

/// <summary>How a <see cref="CliTable"/> column gives way when the table is too wide for the output.</summary>
internal enum CellFit
{
    /// <summary>Never shortened or wrapped: names, ids, versions, dates, counts and short states.</summary>
    Whole,

    /// <summary>Free text, such as a title or a description: cut at the end with an ellipsis.</summary>
    Text,

    /// <summary>A path, or a project name read from its end: cut at the start, so the end stays.</summary>
    Path,
}

/// <summary>A cell of a <see cref="CliTable"/>: markup, and how it gives way when it is too wide.</summary>
/// <param name="Markup">The cell's content, as Spectre markup. A <c>\n</c> starts another line.</param>
/// <param name="Fit">How it is shortened; <c>null</c> for its column's way.</param>
internal readonly record struct CliCell(string Markup, CellFit? Fit = null)
{
    public static implicit operator CliCell(string markup) => new(markup);

    /// <summary>A path in a column that is not a path column, shortened from the start like one.</summary>
    public static CliCell Path(string markup) => new(markup, CellFit.Path);
}

/// <summary>A table laid out for the output's width that never splits a name, an id or a path: the CLI's one table policy.</summary>
/// <remarks>
/// <para>
/// Spectre on its own fits a table to the width by wrapping every cell, a letter at a time when a column is narrow, so a
/// session id came out as <c>27df0</c> over <c>36a</c> (#255). Here no cell wraps. While the table is too wide: the
/// <see cref="CellFit.Text"/> and <see cref="CellFit.Path"/> columns that have a drop rank are shortened to their minimum,
/// lowest rank first; then the column with the lowest drop rank is left out and the layout starts again; and once no column
/// is left to leave out, the other text and path columns are shortened, the widest first. A table that still does not
/// fit is printed wider than the output, rather than splitting an id. The rules are in docs/process/cli-style.md.
/// </para>
/// <para>
/// Long explanations do not go in cells: <see cref="Note"/> returns a marker such as <c>¹</c> for the cell, and the note
/// is printed under the table, numbered. The same note on several rows is printed once.
/// </para>
/// </remarks>
internal sealed class CliTable
{
    /// <summary>The width for output that is not a terminal and has no <c>COLUMNS</c>.</summary>
    /// <remarks>
    /// Redirected output is read by a script, a log or an agent (Claude Code captures every command it runs), none of
    /// which wrap. 160 holds the widest list, <c>sessions list</c>, with full titles and projects, leaving out at most the
    /// harness, and is about what a wide terminal, a CI log or an editor pane shows without scrolling.
    /// </remarks>
    public const int RedirectedWidth = 160;

    private const string Ellipsis = "…";

    private readonly List<ColumnSpec> _columns = [];
    private readonly List<CliCell[]> _rows = [];
    private readonly List<string> _notes = [];

    /// <summary>How wide output is: <c>COLUMNS</c> when it holds a width, else <see cref="RedirectedWidth"/> when output is not a terminal, else the terminal's width.</summary>
    /// <param name="columns">The <c>COLUMNS</c> environment variable.</param>
    /// <param name="redirected">Whether standard output is not a terminal.</param>
    /// <param name="terminal">The terminal's width, as Spectre found it.</param>
    public static int OutputWidth(string? columns, bool redirected, int terminal) =>
        int.TryParse(columns, NumberStyles.None, CultureInfo.InvariantCulture, out var width) && width > 0 ? width
        : redirected ? RedirectedWidth
        : terminal;

    /// <summary>A path with the home folder written <c>~</c>, which is shorter and the same on every machine.</summary>
    public static string FromHome(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0 || !path.StartsWith(home, StringComparison.Ordinal))
            return path;
        return path.Length == home.Length ? "~"
            : path[home.Length] is '/' or '\\' ? "~" + path[home.Length..]
            : path;
    }

    /// <summary>Adds a column.</summary>
    /// <param name="header">Its heading, plain text. It is never shortened: the column is at least this wide.</param>
    /// <param name="fit">How its cells give way.</param>
    /// <param name="drop">
    /// Its drop rank: when shortening is not enough, the column with the lowest rank is left out first. <c>null</c> keeps
    /// it always: give that to what identifies a row and to what the command is for.
    /// </param>
    /// <param name="min">The narrowest a <see cref="CellFit.Text"/> or <see cref="CellFit.Path"/> column is shortened to.</param>
    /// <param name="max">The widest it is ever drawn, however much room there is.</param>
    /// <param name="right">Right-aligned, for numbers and sizes.</param>
    /// <param name="shortenAfter">
    /// For a <see cref="CellFit.Text"/> or <see cref="CellFit.Path"/> column with no drop rank: it gives way, down to
    /// <paramref name="min"/>, once every column ranked up to this is left out, rather than only once no column is left to
    /// leave out. So a title is cut before the machine is left out, but never to keep the harness.
    /// </param>
    public CliTable Column(string header, CellFit fit = CellFit.Whole, int? drop = null, int min = 12, int? max = null, bool right = false, int? shortenAfter = null)
    {
        _columns.Add(new ColumnSpec(header, fit, drop, Math.Max(min, header.Length), max, right, shortenAfter));
        return this;
    }

    /// <summary>Adds a row, one cell per column.</summary>
    public void AddRow(params CliCell[] cells)
    {
        if (cells.Length != _columns.Count)
            throw new ArgumentException($"A row needs {_columns.Count} cells; it has {cells.Length}.", nameof(cells));
        _rows.Add(cells);
    }

    /// <summary>Files a note to print under the table and returns its marker, with a space before it, to end a cell with.</summary>
    /// <param name="markup">The note, as markup. The same note again gets the same number.</param>
    public string Note(string markup)
    {
        var index = _notes.IndexOf(markup);
        if (index < 0)
        {
            _notes.Add(markup);
            index = _notes.Count - 1;
        }
        return " " + Marker(index + 1);
    }

    /// <summary>Writes the table, laid out for the output's width, and its notes under it.</summary>
    public void Write()
    {
        var available = AnsiConsole.Profile.Width;
        var widths = Fit(available);
        var table = new Table().Border(TableBorder.Rounded);
        var shown = Enumerable.Range(0, _columns.Count).Where(i => widths[i] is not null).ToList();
        foreach (var i in shown)
        {
            var column = new TableColumn(Markup.Escape(_columns[i].Header)) { Width = widths[i], NoWrap = true };
            table.AddColumn(column.Alignment(_columns[i].Right ? Justify.Right : Justify.Left));
        }
        foreach (var row in _rows)
            table.AddRow(shown.Select(i => Shorten(row[i].Markup, row[i].Fit ?? _columns[i].Fit, widths[i]!.Value)).ToArray());

        // A table that cannot fit is drawn wider than the output, rather than letting Spectre fold a name or an id.
        var profile = AnsiConsole.Profile;
        var width = profile.Width;
        profile.Width = Math.Max(width, Total(shown.Select(i => widths[i]!.Value)));
        try
        {
            AnsiConsole.Write(table);
        }
        finally
        {
            profile.Width = width;
        }

        // A note is one line, never wrapped, as it may hold a command to copy (cli-style.md). One whose markers are all in
        // columns left out explains nothing shown, so it is left out with them.
        foreach (var (index, note) in _notes.Index())
        {
            if (_rows.Any(row => shown.Any(i => Mentions(row[i].Markup, index + 1))))
                Theme.Line($"{Marker(index + 1)} {note}");
        }
    }

    /// <summary>
    /// One sentence naming the columns <see cref="Write"/> leaves out at the output's width and the width that shows them all,
    /// ending with <paramref name="more"/>; <c>null</c> when every column fits.
    /// </summary>
    /// <remarks>For a table whose left-out columns a reader would miss (council wave 6: `machines` at 80 columns).</remarks>
    public string? LeftOut(string more)
    {
        var available = AnsiConsole.Profile.Width;
        var widths = Fit(available);
        var left = Enumerable.Range(0, _columns.Count).Where(i => widths[i] is null).Select(i => _columns[i].Header).ToList();
        if (left.Count == 0)
            return null;
        var needs = Total(Fit(int.MaxValue / 2).Select(w => w!.Value));
        var names = left.Count == 1 ? left[0] : $"{string.Join(", ", left[..^1])} and {left[^1]}";
        return $"{names} {(left.Count == 1 ? "is" : "are")} left out at {available} columns; {needs} columns show {(left.Count == 1 ? "it" : "them")}, {more}";
    }

    /// <summary>Each column's width once the table fits <paramref name="available"/> columns of output, or <c>null</c> for a column left out.</summary>
    internal int?[] Fit(int available)
    {
        var natural = _columns.Select((column, i) =>
        {
            var widest = _rows.Select(row => Width(row[i].Markup)).DefaultIfEmpty(0).Max();
            widest = Math.Max(widest, column.Header.Length);
            return column.Max is { } max && column.Fit != CellFit.Whole ? Math.Min(widest, Math.Max(max, column.Header.Length)) : widest;
        }).ToArray();

        var shown = Enumerable.Range(0, _columns.Count).ToList();
        while (true)
        {
            var widths = new int?[_columns.Count];
            foreach (var i in shown)
                widths[i] = natural[i];

            // One character at a time, least important first. A column that always stays gives way only once there is no
            // column left to leave out, or none ranked up to its shortenAfter, so a title is not cut to keep the harness's
            // name; then the widest gives first.
            var dropsLeft = shown.Any(i => _columns[i].Drop is not null);
            bool Gives(ColumnSpec column) =>
                column.Drop is not null || !dropsLeft || column.ShortenAfter is { } after && !shown.Any(j => _columns[j].Drop <= after);
            while (Total(shown.Select(i => widths[i]!.Value)) > available)
            {
                var give = shown
                    .Where(i => _columns[i].Fit != CellFit.Whole && widths[i] > _columns[i].Min && Gives(_columns[i]))
                    .OrderBy(i => _columns[i].Drop ?? int.MaxValue)
                    .ThenByDescending(i => widths[i])
                    .Select(i => (int?)i)
                    .FirstOrDefault();
                if (give is not { } g)
                    break;
                widths[g]--;
            }

            if (Total(shown.Select(i => widths[i]!.Value)) <= available)
                return widths;
            var drop = shown.Where(i => _columns[i].Drop is not null).OrderBy(i => _columns[i].Drop).Select(i => (int?)i).FirstOrDefault();
            if (drop is not { } d)
                return widths;
            shown.Remove(d);
        }
    }

    // What a rounded border and one space of padding each side add: "│ a │ b │".
    private static int Total(IEnumerable<int> widths)
    {
        var list = widths.ToList();
        return list.Sum() + 3 * list.Count + 1;
    }

    // Whether a cell ends a word with note n's marker, and not with a longer one that starts the same (¹ in ¹⁰).
    private static bool Mentions(string markup, int n)
    {
        var marker = " " + Marker(n);
        for (var at = markup.IndexOf(marker, StringComparison.Ordinal); at >= 0; at = markup.IndexOf(marker, at + 1, StringComparison.Ordinal))
        {
            var next = at + marker.Length;
            if (next == markup.Length || !"⁰¹²³⁴⁵⁶⁷⁸⁹".Contains(markup[next], StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string Marker(int n) => Theme.Glyphs
        ? string.Concat(n.ToString(CultureInfo.InvariantCulture).Select(d => "⁰¹²³⁴⁵⁶⁷⁸⁹"[d - '0']))
        : $"[[{n}]]";

    /// <summary>The widest line of <paramref name="markup"/>, in characters as printed.</summary>
    internal static int Width(string markup) => Lines(markup).Select(line => line.Sum(run => run.Text.Length)).DefaultIfEmpty(0).Max();

    /// <summary>Shortens each line of <paramref name="markup"/> to <paramref name="width"/>: at the end for text, at the start for a path.</summary>
    internal static string Shorten(string markup, CellFit fit, int width)
    {
        if (fit == CellFit.Whole || Width(markup) <= width)
            return markup;
        return string.Join('\n', Lines(markup).Select(line => Write(
            line.Sum(run => run.Text.Length) <= width ? line : fit == CellFit.Path ? CutStart(line, width) : CutEnd(line, width))));
    }

    // A line as runs of text, each with the styles it is in, outermost first.
    private readonly record struct Run(string Text, IReadOnlyList<string> Styles);

    // Spectre markup: "[style]" opens, "[/]" closes, "[[" and "]]" are brackets.
    private static List<List<Run>> Lines(string markup)
    {
        var lines = new List<List<Run>> { new() };
        var styles = new List<string>();
        var text = new StringBuilder();

        void Flush()
        {
            if (text.Length > 0)
                lines[^1].Add(new Run(text.ToString(), styles.ToArray()));
            text.Clear();
        }

        for (var i = 0; i < markup.Length; i++)
        {
            var c = markup[i];
            if (c == '[' && i + 1 < markup.Length && markup[i + 1] == '[' || c == ']' && i + 1 < markup.Length && markup[i + 1] == ']')
            {
                text.Append(c);
                i++;
            }
            else if (c == '[' && markup.IndexOf(']', i) is var end and > 0)
            {
                Flush();
                var tag = markup[(i + 1)..end];
                if (tag == "/")
                {
                    if (styles.Count > 0)
                        styles.RemoveAt(styles.Count - 1);
                }
                else
                {
                    styles.Add(tag);
                }
                i = end;
            }
            else if (c == '\n')
            {
                Flush();
                lines.Add([]);
            }
            else
            {
                text.Append(c);
            }
        }
        Flush();
        return lines;
    }

    private static List<Run> CutEnd(List<Run> line, int width)
    {
        var room = Math.Max(0, width - Ellipsis.Length);
        var kept = new List<Run>();
        foreach (var run in line)
        {
            if (room == 0)
                break;
            var take = Math.Min(room, run.Text.Length);
            kept.Add(run with { Text = run.Text[..take] });
            room -= take;
        }
        // "on Node …" reads worse than "on Node…".
        if (kept.Count > 0)
            kept[^1] = kept[^1] with { Text = kept[^1].Text.TrimEnd() };
        kept.Add(new Run(Ellipsis, kept.Count > 0 ? kept[^1].Styles : []));
        return kept;
    }

    // Keeps the end, from a folder separator where there is one: "…/acme-web/.claude/skills/x".
    private static List<Run> CutStart(List<Run> line, int width)
    {
        var plain = string.Concat(line.Select(run => run.Text));
        var keep = Math.Max(0, width - Ellipsis.Length);
        var start = plain.Length - keep;
        var separator = plain.IndexOfAny(['/', '\\'], start);
        if (separator > start && separator < plain.Length - 1)
            start = separator;

        var kept = new List<Run>();
        var position = 0;
        foreach (var run in line)
        {
            var from = Math.Max(start - position, 0);
            if (from < run.Text.Length)
                kept.Add(run with { Text = run.Text[from..] });
            position += run.Text.Length;
        }
        kept.Insert(0, new Run(Ellipsis, kept.Count > 0 ? kept[0].Styles : []));
        return kept;
    }

    private static string Write(List<Run> line)
    {
        var markup = new StringBuilder();
        // The ellipsis is a run of its own; one with the same styles as its neighbour joins it.
        var joined = new List<Run>();
        foreach (var run in line)
        {
            if (joined.Count > 0 && joined[^1].Styles.SequenceEqual(run.Styles))
                joined[^1] = joined[^1] with { Text = joined[^1].Text + run.Text };
            else
                joined.Add(run);
        }
        foreach (var run in joined)
        {
            foreach (var style in run.Styles)
                markup.Append('[').Append(style).Append(']');
            markup.Append(Markup.Escape(run.Text));
            markup.Append(string.Concat(Enumerable.Repeat("[/]", run.Styles.Count)));
        }
        return markup.ToString();
    }

    private sealed record ColumnSpec(string Header, CellFit Fit, int? Drop, int Min, int? Max, bool Right, int? ShortenAfter);
}
