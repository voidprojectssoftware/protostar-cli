using Protostar.Cli.Infrastructure;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="Terminal"/>: what says never to ask, and what a question does when it cannot ask (cli#337).</summary>
public sealed class TerminalTests
{
    [Theory]
    [InlineData(true, null, null, "Option")]
    [InlineData(true, "true", "1", "Option")]
    [InlineData(false, "true", null, "Ci")]
    [InlineData(false, "TRUE", null, "Ci")]
    [InlineData(false, "1", "1", "Ci")]
    [InlineData(false, null, "1", "Variable")]
    [InlineData(false, "false", "true", "Variable")]
    public void The_option_CI_or_the_variable_says_never_to_ask(bool option, string? ci, string? variable, string expected) =>
        Assert.Equal(Enum.Parse<NoInputSource>(expected), Terminal.From(option, ci, variable));

    [Theory]
    [InlineData(null, null)]
    [InlineData("false", "0")]
    [InlineData("", "")]
    [InlineData("yes", "no")]
    public void Nothing_else_does(string? ci, string? variable) =>
        Assert.Null(Terminal.From(option: false, ci, variable));

    [Fact]
    public void The_option_is_taken_off_the_command_line_wherever_it_is()
    {
        Assert.Equal(["setup", "--yes"], Terminal.WithoutNoInputOption(["--no-input", "setup", "--yes"]));
        Assert.Equal(["setup", "--yes"], Terminal.WithoutNoInputOption(["setup", "--no-input", "--yes"]));
        Assert.Equal(["setup", "--no-inputs"], Terminal.WithoutNoInputOption(["setup", "--no-inputs"]));
    }

    [Theory]
    [InlineData("Option", "Back up now? No: the default, as --no-input was given.")]
    [InlineData("Ci", "Back up now? No: the default, as CI is set.")]
    [InlineData("Variable", "Back up now? No: the default, as PROTOSTAR_NO_INPUT is set.")]
    [InlineData(null, "Back up now? No: the default, as there is no terminal to ask on.")]
    public void A_question_it_cannot_ask_says_on_one_line_which_answer_it_took_and_why(string? source, string line) =>
        Assert.Equal(line, Terminal.TookDefault("Back up now?", answer: false, source is null ? null : Enum.Parse<NoInputSource>(source)));

    [Theory]
    [InlineData(false, "No")]
    [InlineData(true, "Yes")]
    public void Confirm_without_a_terminal_takes_the_safe_default_and_never_waits(bool safeDefault, string answer)
    {
        // The test runner's standard input is not a terminal, so Terminal.CanAsk is false, as in a script or a container.
        Assert.False(Terminal.CanAsk);
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output),
            Interactive = InteractionSupport.No,
        });
        console.Profile.Width = 200;

        bool taken;
        using (FlowConsole.Capture(console))
            taken = Terminal.Confirm("Install these 2 here?", safeDefault);

        Assert.Equal(safeDefault, taken);
        Assert.Equal($"Install these 2 here? {answer}: the default, as there is no terminal to ask on.", output.ToString().Trim());
    }

    [Fact]
    public void A_styled_question_without_a_terminal_takes_its_own_default()
    {
        Assert.False(Terminal.CanAsk);
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output),
            Interactive = InteractionSupport.No,
        });
        console.Profile.Width = 200;

        bool taken;
        using (FlowConsole.Capture(console))
            taken = Terminal.Confirm(new ConfirmationPrompt("? Go ahead?") { DefaultValue = true }, "Go ahead?");

        Assert.True(taken);
        Assert.Equal("Go ahead? Yes: the default, as there is no terminal to ask on.", output.ToString().Trim());
    }
}
