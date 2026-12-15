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
        Assert.True(ErrorLines.IsErrorLine(new Markup(markup), Options()));

    [Theory]
    [InlineData("Skills: done. [#af5f00]1 kept[/].")]
    [InlineData("[green]✓[/] Nothing to do.")]
    [InlineData("[#af5f00]?[/] Go ahead? [[y/n]]")]
    [InlineData("[grey]No skills on this machine.[/]")]
    [InlineData("")]
    public void Data_a_report_or_a_question_stays_on_standard_output(string markup) =>
        Assert.False(ErrorLines.IsErrorLine(new Markup(markup), Options()));

    [Fact]
    public void A_table_with_a_failed_cell_is_data()
    {
        var table = new Table().AddColumn("State");
        table.AddRow("[red]failed[/]");

        Assert.False(ErrorLines.IsErrorLine(table, Options()));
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
