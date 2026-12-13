using System.Globalization;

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
/// quote. Numbers, ids and other non-string values are printed as they are.
/// </para>
/// </remarks>
internal static class ShellWord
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
        var words = new object?[command.ArgumentCount];
        for (var i = 0; i < words.Length; i++)
        {
            if (Word(command.GetArgument(i)) is not { } word)
                return null;
            words[i] = word;
        }

        return string.Format(CultureInfo.InvariantCulture, command.Format, words);
    }

    /// <summary>The command in backticks, for a sentence; or, when a value cannot be quoted, what to run in words.</summary>
    /// <remarks>
    /// The words name the subcommand and the options but never a whole command, so nothing in them runs if pasted:
    /// "the <c>skills push</c> command with the name typed by hand and <c>--force</c>".
    /// </remarks>
    public static string Inline(FormattableString command) => Line(command) is { } line ? $"`{line}`" : Words(command);

    /// <summary>What <paramref name="command"/> runs, in words, for a value no pasted command can carry.</summary>
    public static string Words(FormattableString command)
    {
        const string Value = "\u0001";
        var tokens = string.Format(CultureInfo.InvariantCulture, command.Format, Enumerable.Repeat<object>(Value, command.ArgumentCount).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .SkipWhile(t => t == "protostar" || t.Contains('=') && t.Contains(Value))
            .ToList();
        var subcommand = tokens.TakeWhile(t => !t.Contains(Value) && !t.StartsWith('-')).ToList();
        var options = tokens.Skip(subcommand.Count).Where(t => !t.Contains(Value)).ToList();
        var names = tokens.Count(t => t.Contains(Value)) == 1 ? "the name" : "the names";

        return $"the `{string.Join(' ', subcommand)}` command with {names} typed by hand" +
            (options.Count > 0 ? $" and `{string.Join(' ', options)}`" : "") +
            " (a quote or control character in a name means no command is printed to paste)";
    }

    private static string? Word(object? argument) => argument switch
    {
        string text => Quote(text),
        IEnumerable<string> texts => texts.Select(Quote).ToList() is var quoted && quoted.All(q => q is not null) ? string.Join(' ', quoted) : null,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => argument?.ToString(),
    };

    private static bool IsBare(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or ':' or '=';

    private static bool IsUnquotable(char c) =>
        c is '\'' or '‘' or '’' or '‚' or '‛' ||
        char.IsControl(c) ||
        CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Format;
}
