using System.Globalization;
using System.Text.RegularExpressions;

namespace Protostar.Cli.Infrastructure;

/// <summary>How a name or path is written into a command printed for a person to paste into bash, zsh or PowerShell.</summary>
/// <remarks>
/// <para>
/// A value made only of ASCII letters, digits and <c>. _ - / : =</c> is printed bare: no shell gives those a meaning. Anything
/// else goes in single quotes, which every one of those shells takes literally, so <c>$</c>, a backtick, a space or a
/// semicolon in a name stays part of the name. A double quote would not do: bash expands <c>$</c> and backticks inside it,
/// and PowerShell expands <c>$</c>.
/// </para>
/// <para>
/// Some text cannot be carried that way. A single quote ends the quoting, and PowerShell treats the typographic single quotes
/// as one too. A newline or other control character would run the rest of a pasted line as a new command, and an invisible
/// formatting character makes the command look like something it is not. For such a value there is no command to print, and
/// <see cref="Inline"/> says in words what to run.
/// </para>
/// <para>
/// Commands are written as interpolated strings: the literal text is the command, and every interpolated string is a value to
/// quote, as is every string in an interpolated list. Numbers, ids and other non-string values are printed as they are.
/// </para>
/// </remarks>
internal static partial class ShellWord
{
    /// <summary><paramref name="value"/> as one shell word, bare or in single quotes; null when no quoting is safe in every shell.</summary>
    public static string? Quote(string value)
    {
        if (value.Length > 0 && value.All(IsBare))
            return value;
        return value.Any(IsUnquotable) ? null : $"'{value}'";
    }

    /// <summary>The command line with every value quoted; null when a value cannot be quoted safely.</summary>
    public static string? Line(FormattableString command)
    {
        var unquotable = false;
        var line = Render(command, _ =>
        {
            unquotable = true;
            return "";
        });
        return unquotable ? null : line;
    }

    /// <summary>The command in backticks, for a sentence; or, when a value cannot be quoted, what to run in words.</summary>
    public static string Inline(FormattableString command) => Line(command) is { } line ? $"`{line}`" : Words(command);

    /// <summary>What <paramref name="command"/> runs, in words, for a value no pasted command can carry.</summary>
    /// <remarks>
    /// The subcommand and the rest are given apart, with <c>NAME</c> where each such value goes, so no part of them is the
    /// command and nothing runs if one is pasted: "the <c>skills push</c> command with <c>NAME --force</c>, typing the name
    /// for NAME by hand".
    /// </remarks>
    public static string Words(FormattableString command)
    {
        // Each unquotable value becomes a marker first, so no NAME already in the command is mistaken for one. A kind written
        // before the name, as in skill:NAME, is kept: it is what tells two such commands apart.
        var count = 0;
        var marked = Render(command, value => $"{Kind().Match(value).Value}\u0001{count++}\u0002");
        var placeholders = Enumerable.Range(0, count).Select(i => count == 1 ? "NAME" : $"NAME{i + 1}").ToList();
        var text = placeholders.Select((p, i) => (p, i)).Aggregate(marked, (t, x) => t.Replace($"\u0001{x.i}\u0002", x.p));

        // The subcommand is the literal words the command starts with, as written before any value.
        var before = command.Format.Split('{')[0];
        var literal = before.Split(' ', StringSplitOptions.RemoveEmptyEntries).SkipLast(before.EndsWith(' ') ? 0 : 1).ToList();
        var subcommand = literal.SkipWhile(w => w == "protostar").TakeWhile(w => !w.StartsWith('-')).ToList();
        var skipped = literal.TakeWhile(w => w == "protostar").Count() + subcommand.Count;
        var rest = string.Join(' ', text.Split(' ').Skip(skipped));

        var which = placeholders.Count == 1 ? "the name for NAME" : $"the names for {string.Join(" and ", placeholders)}";
        const string Why = "(a quote or control character in it means no command is printed to paste)";
        return subcommand.Count > 0
            ? $"the `{string.Join(' ', subcommand)}` command with `{rest}`, typing {which} by hand {Why}"
            : $"the command by hand, with {(placeholders.Count == 1 ? "the name" : "the names")} typed in {Why}";
    }

    // The command with each value quoted, or what unquotable gives for a value that cannot be.
    private static string Render(FormattableString command, Func<string, string> unquotable)
    {
        string Text(string value) => Quote(value) ?? unquotable(value);
        var words = command.GetArguments().Select(argument => argument switch
        {
            string text => Text(text),
            IEnumerable<string> texts => string.Join(' ', texts.Select(Text)),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => argument?.ToString(),
        }).ToArray<object?>();
        return string.Format(CultureInfo.InvariantCulture, command.Format, words);
    }

    [GeneratedRegex("^[a-z]+:")]
    private static partial Regex Kind();

    private static bool IsBare(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or ':' or '=';

    private static bool IsUnquotable(char c) =>
        c is '\'' or '‘' or '’' or '‚' or '‛' ||
        char.IsControl(c) ||
        CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Format;
}
