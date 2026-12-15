using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Lines of text wrap at spaces, and a path is never split across two (cli#348).</summary>
public sealed class WholeWordsTests
{
    private const string LongPath = "/home/sofia/source/repos/void-projects/acme-web/.claude/agents/sofia-sql-reviewer.md";

    private static (IAnsiConsole Console, StringWriter Output) At(int width, bool ansi)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = ansi ? AnsiSupport.Yes : AnsiSupport.No, ColorSystem = ansi ? ColorSystemSupport.EightBit : ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.No,
        });
        console.Profile.Width = width;
        return (new WholeWordsConsole(console), output);
    }

    private static string[] Lines(StringWriter output) =>
        System.Text.RegularExpressions.Regex.Replace(output.ToString(), "\u001b\\[[0-9;]*m", "").Replace("\r\n", "\n").TrimEnd('\n').Split('\n').Select(l => l.TrimEnd()).ToArray();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_path_wider_than_80_columns_stays_on_one_line(bool ansi)
    {
        var (console, output) = At(80, ansi);

        console.MarkupLine($"Local copy renamed: [grey]{Markup.Escape(LongPath)}[/]. The registry remembers the old name, so other machines do not push it back.");

        var lines = Lines(output);
        Assert.Contains(lines, l => l.Contains(LongPath + ".", StringComparison.Ordinal));
        Assert.Equal("Local copy renamed:", lines[0]);
        Assert.All(lines.Where(l => !l.Contains(LongPath, StringComparison.Ordinal)), l => Assert.True(l.Length <= 80, l));
    }

    [Fact]
    public void A_path_that_fits_moves_to_the_next_line_whole()
    {
        var (console, output) = At(40, ansi: false);

        console.MarkupLine("Kept ~/repos/acme-web/.claude/skills/money-math: it has changes.");

        Assert.Equal(["Kept", "~/repos/acme-web/.claude/skills/money-math:", "it has changes."], Lines(output));
    }

    [Fact]
    public void An_indented_path_wider_than_the_line_keeps_its_indent()
    {
        var (console, output) = At(80, ansi: false);

        console.MarkupLine($"      {LongPath}");

        Assert.Equal([$"      {LongPath}"], Lines(output));
    }

    [Fact]
    public void Text_that_fits_is_written_as_it_is()
    {
        var (console, output) = At(80, ansi: false);

        console.MarkupLine("one line\n  two, indented");

        Assert.Equal(["one line", "  two, indented"], Lines(output));
    }
}
