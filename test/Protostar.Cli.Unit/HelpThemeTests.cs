using Spectre.Console;
using Spectre.Console.Cli;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="Theme.Help"/>: Spectre renders help with it, and command names take the accent.</summary>
public sealed class HelpThemeTests
{
    [Fact]
    public void Help_renders_with_the_theme_and_names_commands_in_the_accent()
    {
        var output = new StringWriter();
        var console = TrueColor(output);
        var app = new CommandApp();
        app.Configure(config =>
        {
            config.SetApplicationName("protostar");
            config.Settings.Console = console;
            config.Settings.HelpProviderStyles = Theme.Help;
            config.AddBranch("skills", skills => skills.AddCommand<Nothing>("push").WithDescription("Back up local skills."));
        });

        Assert.Equal(0, app.Run(["skills", "--help"]));

        // The accent is "purple" or "#875fd7", decided once from whichever console was global when Theme was first read,
        // and another test may have swapped in a console without colour by then. So the expected bytes are the name
        // written in the accent by the same kind of console, rather than a true-colour code for one of the two (#282).
        var accent = new StringWriter();
        TrueColor(accent).Write(new Text("push", Style.Parse(Theme.Accent)));
        var text = output.ToString();
        Assert.Contains(accent.ToString(), text);
        Assert.Contains("Back up local skills", text);
    }

    private static IAnsiConsole TrueColor(StringWriter output) => AnsiConsole.Create(new AnsiConsoleSettings
    {
        Ansi = AnsiSupport.Yes,
        ColorSystem = ColorSystemSupport.TrueColor,
        Out = new AnsiConsoleOutput(output),
    });

    private sealed class Nothing : Command
    {
        protected override int Execute(CommandContext context, CancellationToken cancellation) => 0;
    }
}
