using Spectre.Console;

namespace Protostar.Cli;

/// <summary>The CLI's colours and status symbols. The rules for using them are in docs/process/cli-style.md.</summary>
/// <remarks>
/// The colours are Spectre style names, used as <c>$"[{Theme.Ok}]done[/]"</c>. Violet and amber are mid tones, about
/// 4.5:1 against both white and black, because the terminal's background is not known.
/// </remarks>
internal static class Theme
{
    /// <summary>The brand violet: names, and commands to copy. Plain magenta where there are only 16 colours, whose nearest violet is grey.</summary>
    public static string Accent { get; } = AnsiConsole.Profile.Capabilities.ColorSystem < ColorSystem.EightBit ? "purple" : "#875fd7";

    public const string Ok = "green";
    public const string Warn = "#af5f00";
    public const string Fail = "red";
    public const string Muted = "grey";

    /// <summary>Whether output may carry symbols and the mark: a terminal with colour on, so never a pipe, a hook run or <c>NO_COLOR</c>.</summary>
    public static bool Decorated { get; } =
        !Console.IsOutputRedirected && AnsiConsole.Profile.Capabilities is { Ansi: true, ColorSystem: not ColorSystem.NoColors };

    /// <summary>Whether the terminal can show braille and check marks, not only encode them: conhost and the Linux console have no glyphs for them.</summary>
    public static bool Glyphs { get; } = AnsiConsole.Profile.Capabilities.Unicode &&
        (OperatingSystem.IsWindows()
            ? Environment.GetEnvironmentVariable("WT_SESSION") is not null || Environment.GetEnvironmentVariable("TERM_PROGRAM") is not null
            : Environment.GetEnvironmentVariable("TERM") != "linux");

    public static string Done => Symbol(Ok, "✓", "+");
    public static string Warning => Symbol(Warn, "!", "!");
    public static string Decision => Symbol(Warn, "?", "?");
    public static string NothingYet => Symbol(Muted, "-", "-");
    public static string Failed => Symbol(Fail, "✗", "x");

    /// <summary>The counts above zero as "1 installed, 2 updated", each in its style if it has one; <c>null</c> when all are zero.</summary>
    public static string? Counts(params (int N, string What, string? Style)[] counts)
    {
        var parts = counts.Where(c => c.N > 0).Select(c => c.Style is null ? $"{c.N} {c.What}" : $"[{c.Style}]{c.N} {c.What}[/]").ToList();
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>Writes one line of markup without wrapping it, so a command or path in it can be copied whole.</summary>
    public static void Line(string markup)
    {
        var profile = AnsiConsole.Profile;
        var width = profile.Width;
        profile.Width = int.MaxValue / 2;
        try
        {
            AnsiConsole.MarkupLine(markup);
        }
        finally
        {
            profile.Width = width;
        }
    }

    // With its trailing space, so undecorated output has neither.
    private static string Symbol(string style, string glyph, string ascii) => Decorated ? $"[{style}]{(Glyphs ? glyph : ascii)}[/] " : "";
}
