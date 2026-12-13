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
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.TrueColor,
            Out = new AnsiConsoleOutput(output),
        });
        var app = new CommandApp();
        app.Configure(config =>
        {
            config.SetApplicationName("protostar");
            config.Settings.Console = console;
            config.Settings.HelpProviderStyles = Theme.Help;
            config.AddBranch("skills", skills => skills.AddCommand<Nothing>("push").WithDescription("Back up local skills."));
        });

        Assert.Equal(0, app.Run(["skills", "--help"]));

        var accent = Style.Parse(Theme.Accent).Foreground;
        var text = output.ToString();
        Assert.Contains($"\u001b[38;2;{accent.R};{accent.G};{accent.B}mpush\u001b[0m", text);
        Assert.Contains("Back up local skills", text);
    }

    private sealed class Nothing : Command
    {
        protected override int Execute(CommandContext context, CancellationToken cancellation) => 0;
    }
}
