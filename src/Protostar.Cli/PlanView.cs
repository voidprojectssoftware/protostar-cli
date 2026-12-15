using Protostar.Cli.Infrastructure;
using Spectre.Console;

namespace Protostar.Cli;

/// <summary>What a command is about to do, shown before it does it: a headline, groups of lines with counts and where each goes, then one question.</summary>
/// <remarks>
/// Every place the CLI says what it is about to write or delete uses it: setup's plan, the question about new items, the
/// settings preview and the delete confirmations, so they read as one product with the milestone block. The rules are in
/// docs/process/cli-style.md, Plans. On a terminal with colour the headline opens with the star and a muted rail runs down
/// to the question; piped or with <c>NO_COLOR</c> the same lines print as plain, indented text.
/// </remarks>
internal sealed class PlanView
{
    // A destination longer than this is cut at its start, from a separator, so a deep checkout still fits beside its count.
    private const int PathWidth = 56;

    // The widest first column the asides line up after; a longer one is followed by two spaces only.
    private const int AlignUpTo = 28;

    private readonly string _headline;
    private readonly List<(string? Heading, List<PlanItem> Items, int Depth)> _groups = [];
    private readonly List<string> _notes = [];

    /// <param name="headline">Markup: one short sentence saying what is about to happen.</param>
    public PlanView(string headline) => _headline = headline;

    /// <summary>Whether anything is listed under the headline.</summary>
    public bool IsEmpty => _groups.All(g => g.Items.Count == 0);

    /// <summary>Adds a group of lines under <paramref name="heading"/>, markup; <c>null</c> for lines without one. A group with no lines is left out.</summary>
    /// <param name="heading">The group's heading.</param>
    /// <param name="items">Its lines.</param>
    /// <param name="depth">1 sets it under the group before, as the entries of settings sit under the settings they come from.</param>
    public PlanView Group(string? heading, IEnumerable<PlanItem> items, int depth = 0)
    {
        var list = items.ToList();
        if (list.Count > 0)
            _groups.Add((heading, list, depth));
        return this;
    }

    /// <inheritdoc cref="Group(string?, IEnumerable{PlanItem})"/>
    public PlanView Group(string? heading, params PlanItem[] items) => Group(heading, (IEnumerable<PlanItem>)items);

    /// <summary>Adds a muted line after the groups: what the plan leaves alone, or what follows.</summary>
    public PlanView Note(string markup)
    {
        _notes.Add(markup);
        return this;
    }

    /// <summary>A destination as the plan shows it, escaped: the home folder as <c>~</c>, and a long one cut at its start.</summary>
    public static string Path(string path) =>
        CliTable.Shorten(Markup.Escape(CliTable.FromHome(path)), CellFit.Path, PathWidth);

    /// <summary>Prints the plan, then <paramref name="closing"/> (markup) where a question would go; used when nothing is asked.</summary>
    public void Print(string? closing = null)
    {
        foreach (var line in Lines(Theme.Decorated, Theme.Glyphs))
            Theme.Line(line);
        if (closing is not null)
            Theme.Line(Closing(closing, Theme.Decorated, Theme.Glyphs));
    }

    /// <summary>Prints the plan and asks <paramref name="question"/> (markup) under it; only on a terminal, never with <c>--yes</c> or <c>--json</c>.</summary>
    /// <param name="question">One question, such as "Go ahead?".</param>
    /// <param name="yesByDefault">The answer Enter gives: yes for a plan the person started, no for a delete or another machine's settings.</param>
    /// <remarks>
    /// It asks through <see cref="Terminal.Confirm(ConfirmationPrompt, string)"/>, so with <c>--no-input</c>, <c>CI=true</c>
    /// or no terminal it never waits: it takes <paramref name="yesByDefault"/> and says so under the plan, on one line.
    /// </remarks>
    public bool Ask(string question, bool yesByDefault)
    {
        using var paused = Waiting.Pause();
        Print();
        return Terminal.Confirm(Question(question, yesByDefault), question);
    }

    /// <summary>Prints the plan and asks <paramref name="question"/> with a third answer beside yes and no: <paramref name="also"/>, yes with what the plan lists as off turned on.</summary>
    /// <param name="question">One question, such as "Go ahead?".</param>
    /// <param name="also">The third answer, one letter the plan's notes explain, such as <c>s</c> for "and bring the settings too".</param>
    /// <remarks>
    /// Still one question (council wave 5): what is off is a line of the plan, and this answer turns it on, rather than a
    /// second question after the first. Yes by default, for a plan the person started. Without a person to ask it takes yes,
    /// as <see cref="Ask"/> does, and what is off stays off.
    /// </remarks>
    public PlanAnswer Ask(string question, string also)
    {
        using var paused = Waiting.Pause();
        Print();
        if (!Terminal.CanAsk)
            return Terminal.Confirm(Question(question, yesByDefault: true), question) ? PlanAnswer.Yes : PlanAnswer.No;
        return Terminal.Choose($"{Theme.Decision}{question}", ["y", also, "n"], "y", Style.Parse(Theme.Muted), Style.Parse(Theme.Accent)) switch
        {
            "y" => PlanAnswer.Yes,
            "n" => PlanAnswer.No,
            _ => PlanAnswer.Also,
        };
    }

    /// <summary>The question as Spectre asks it: the decision mark, the words, and the answers in the palette.</summary>
    internal static ConfirmationPrompt Question(string question, bool yesByDefault) =>
        new($"{Theme.Decision}{question}")
        {
            DefaultValue = yesByDefault,
            ChoicesStyle = Style.Parse(Theme.Muted),
            DefaultValueStyle = Style.Parse(Theme.Accent),
        };

    /// <summary>The plan as lines of markup: decorated, with the star and the rail, or plain, with neither and no styles.</summary>
    /// <param name="decorated">A terminal with colour on (<see cref="Theme.Decorated"/>).</param>
    /// <param name="glyphs">The terminal can show the star and the rail (<see cref="Theme.Glyphs"/>); otherwise ASCII stands in.</param>
    internal string[] Lines(bool decorated, bool glyphs)
    {
        string Style(string style, string markup) => decorated ? $"[{style}]{markup}[/]" : Markup.Remove(markup).Replace("[", "[[").Replace("]", "]]");
        var rail = decorated ? $"[{Theme.Muted}]{(glyphs ? "│" : "|")}[/] " : "  ";
        var star = decorated ? $"[{Theme.Accent}]{(glyphs ? "✦" : "*")}[/] " : "";

        var asides = _groups.SelectMany(g => g.Items.Select(i => (Item: i, g.Depth))).Where(x => x.Item.Aside is not null).Select(x => Width(x.Item.What) + 2 * x.Depth).ToList();
        var column = asides.Where(w => w <= AlignUpTo).DefaultIfEmpty(0).Max();

        var lines = new List<string> { $"{star}{Style("bold", _headline)}" };
        foreach (var (heading, items, depth) in _groups)
        {
            var nested = new string(' ', 2 * depth);
            if (heading is not null)
                lines.Add($"{rail}{nested}{Style("bold", heading)}");
            var indent = nested + (heading is null ? "" : "  ");
            foreach (var item in items)
            {
                var what = decorated ? item.What : Style("", item.What);
                lines.Add(item.Aside is { } aside
                    ? $"{rail}{indent}{what}{new string(' ', Math.Max(2, column - Width(item.What) - nested.Length + 2))}{Style(Theme.Muted, aside)}"
                    : $"{rail}{indent}{what}");
                lines.AddRange(item.Details.Select(d => $"{rail}{indent}  {(decorated ? d : Style("", d))}"));
            }
        }

        lines.AddRange(_notes.Select(n => $"{rail}{Style(Theme.Muted, n)}"));
        return [.. lines];
    }

    /// <summary>The line that ends a plan nothing is asked about, where the question would be.</summary>
    internal static string Closing(string closing, bool decorated, bool glyphs) =>
        decorated ? $"[{Theme.Muted}]{(glyphs ? "╰" : "`")}[/] {closing}" : Markup.Remove(closing).Replace("[", "[[").Replace("]", "]]");

    private static int Width(string markup) => Markup.Remove(markup).Length;
}

/// <summary>The answer to a plan's question that has a third answer (<see cref="PlanView.Ask(string, string)"/>).</summary>
internal enum PlanAnswer
{
    /// <summary>Stop: nothing is written.</summary>
    No,

    /// <summary>Go ahead with what the plan lists as on.</summary>
    Yes,

    /// <summary>Go ahead, and with what the plan lists as off too.</summary>
    Also,
}

/// <summary>One line of a <see cref="PlanView"/>: what, with a count, and beside it, muted, where it goes or what it means.</summary>
/// <param name="What">Markup: "5 skills", "settings/model".</param>
/// <param name="Aside">Markup, printed muted and lined up with the others: a destination (<see cref="PlanView.Path"/>) or a value; <c>null</c> for none.</param>
internal sealed record PlanItem(string What, string? Aside = null)
{
    /// <summary>Lines of markup under it, indented further: a diff, or what an entry is tied to.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];
}
