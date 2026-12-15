using Spectre.Console;
using Spectre.Console.Rendering;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Which lines <see cref="ErrorLines"/> sends to standard error: errors and warnings, never data or a question.</summary>
public sealed class ErrorLinesTests
{
    [Theory]
    [InlineData("[red]PROTOSTAR_TOKEN does not hold a protostar access token.[/] [grey]Showing only the skills on this machine.[/]")]
    [InlineData("[red]✗[/] [red]Not sent:[/] the registry refused it.")]
    [InlineData("[#af5f00]![/] [#af5f00]Skipped:[/] no claude command.")]
    [InlineData("  [bold red]Failed[/] to reach the registry.")]
    public void A_line_that_opens_in_the_failure_or_warning_colour_goes_to_standard_error(string markup) =>
        Assert.Equal(ErrorLines.Line.Error, ErrorLines.Classify(new Markup(markup), Options()));

    [Theory]
    [InlineData("Skills: done. [#af5f00]1 kept[/].")]
    [InlineData("[green]✓[/] Nothing to do.")]
    [InlineData("[#af5f00]?[/] Go ahead? [[y/n]]")]
    [InlineData("[grey]No skills on this machine.[/]")]
    [InlineData("")]
    public void Data_a_report_or_a_question_stays_on_standard_output(string markup) =>
        Assert.NotEqual(ErrorLines.Line.Error, ErrorLines.Classify(new Markup(markup), Options()));

    [Fact]
    public void A_table_with_a_failed_cell_is_data()
    {
        var table = new Table().AddColumn("State");
        table.AddRow("[red]failed[/]");

        Assert.Equal(ErrorLines.Line.Layout, ErrorLines.Classify(table, Options()));
    }

    [Fact]
    public void Each_line_is_written_where_it_belongs()
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var console = new ErrorLines(Plain(output), Plain(errors));

        console.MarkupLine("[green]✓[/] Pushed 1 skill.");
        console.MarkupLine("[red]Not signed in.[/] Run `protostar setup`.");

        Assert.Equal("✓ Pushed 1 skill.", output.ToString().Trim());
        Assert.Equal("Not signed in. Run `protostar setup`.", errors.ToString().Trim());
    }

    [Fact]
    public void The_lines_that_carry_an_error_on_go_with_it_and_the_next_line_of_text_does_not()
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var console = new ErrorLines(Plain(output), Plain(errors));

        console.MarkupLine("[red]Not found:[/] no machine is named laptop. Name one by its id:");
        console.MarkupLine("  old-laptop  [grey]3b0ea196[/]");
        console.MarkupLine("[grey]Nothing was sent.[/]");
        console.MarkupLine("Skills: done.");
        console.MarkupLine("  money-math");

        Assert.Equal(["Not found: no machine is named laptop. Name one by its id:", "  old-laptop  3b0ea196", "Nothing was sent."], Lines(errors));
        Assert.Equal(["Skills: done.", "  money-math"], Lines(output));
    }

    private static string[] Lines(StringWriter writer) => writer.ToString().Replace("\r", "").TrimEnd('\n').Split('\n');

    private static RenderOptions Options()
    {
        var console = Plain(new StringWriter());
        return RenderOptions.Create(console, console.Profile.Capabilities);
    }

    private static IAnsiConsole Plain(TextWriter writer) => AnsiConsole.Create(new AnsiConsoleSettings
    {
        Ansi = AnsiSupport.No,
        ColorSystem = ColorSystemSupport.NoColors,
        Out = new AnsiConsoleOutput(writer),
    });
}
