using Protostar.Cli.Infrastructure;
using Spectre.Console;
using Spectre.Console.Cli;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="GroupedHelp"/>: the root help lists commands under headings, subcommand help is Spectre's.</summary>
public sealed class GroupedHelpTests
{
    [Fact]
    public void Root_help_lists_commands_under_their_headings_in_the_given_order()
    {
        var text = Help([]);

        var setup = text.IndexOf("START:", StringComparison.Ordinal);
        var resources = text.IndexOf("RESOURCES:", StringComparison.Ordinal);
        Assert.True(setup >= 0 && resources > setup);
        Assert.True(text.IndexOf("setup", setup, StringComparison.Ordinal) < resources);
        Assert.True(text.IndexOf("skills", resources, StringComparison.Ordinal) > resources);
    }

    [Fact]
    public void A_command_no_group_names_is_listed_under_other_and_hidden_ones_are_left_out()
    {
        var text = Help([]);

        Assert.Contains("OTHER:", text);
        Assert.Contains("stray", text);
        Assert.DoesNotContain("capture", text);
        Assert.DoesNotMatch(@"(?m)^\s+skill\s", text);
    }

    [Fact]
    public void Root_help_opens_with_the_tagline_and_the_command_to_start_with()
    {
        var text = Help([]);

        Assert.StartsWith("Backs up things.", text.TrimStart());
        Assert.True(text.IndexOf("Start here: protostar setup", StringComparison.Ordinal) < text.IndexOf("USAGE:", StringComparison.Ordinal));
    }

    [Fact]
    public void Subcommand_help_keeps_spectres_flat_list()
    {
        var text = Help(["skills", "--help"]);

        Assert.Contains("COMMANDS:", text);
        Assert.Contains("push", text);
        Assert.DoesNotContain("START:", text);
        Assert.DoesNotContain("ENVIRONMENT:", text);
        Assert.DoesNotContain("Start here", text);
    }

    [Fact]
    public void Root_help_lists_each_command_by_its_summary_and_the_command_help_keeps_the_description()
    {
        var text = Help([]);

        Assert.Matches(@"(?m)^\s+setup\s+Set up in a word\. *$", text);
        Assert.DoesNotContain("Set up this machine at length.", text);
        Assert.Contains("Set up this machine at length.", Help(["setup", "--help"]));
    }

    [Fact]
    public void The_short_root_help_names_the_whole_one_on_its_last_line_instead_of_the_variables_and_exit_codes()
    {
        var text = Help([]);

        Assert.DoesNotContain("ENVIRONMENT:", text);
        Assert.DoesNotContain("EXIT CODES:", text);
        Assert.Equal("protostar --help --all adds environment variables and exit codes.", text.TrimEnd().Split('\n')[^1].Trim());
    }

    [Theory]
    [InlineData("--help", "--all")]
    [InlineData("--all", "--help")]
    [InlineData("-h", "--all")]
    public void Help_with_all_asks_for_the_whole_root_help_and_spectre_never_sees_the_option(string first, string second)
    {
        var (all, args) = GroupedHelp.TakeAll([first, second]);

        Assert.True(all);
        Assert.DoesNotContain("--all", args);
    }

    [Theory]
    [InlineData("sync", "--all")]
    [InlineData("--all")]
    [InlineData("sync", "--all", "--help")]
    public void All_without_root_help_is_left_for_the_command(params string[] given)
    {
        var (all, args) = GroupedHelp.TakeAll(given);

        Assert.False(all);
        Assert.Equal(given, args);
    }

    [Fact]
    public void A_subcommand_ends_with_its_sections_by_its_whole_path()
    {
        var text = Help(["skills", "push", "--help"]);

        Assert.Contains("CONFLICTS:", text);
        Assert.Contains("Keep mine.", text);
        Assert.Contains("    --force", text);
        Assert.DoesNotContain("CONFLICTS:", Help(["setup", "--help"]));
    }

    [Fact]
    public void Root_help_ends_with_the_environment_variables()
    {
        var text = Help([], all: true);

        var environment = text.IndexOf("ENVIRONMENT:", StringComparison.Ordinal);
        Assert.True(environment > text.IndexOf("OTHER:", StringComparison.Ordinal));
        Assert.Contains("PROTOSTAR_TOKEN", text[environment..]);
        Assert.Contains("An access token.", text[environment..]);
    }

    [Fact]
    public void Root_help_ends_with_the_exit_codes_after_the_environment()
    {
        var text = Help([], all: true);

        var codes = text.IndexOf("EXIT CODES:", StringComparison.Ordinal);
        Assert.True(codes > text.IndexOf("ENVIRONMENT:", StringComparison.Ordinal));
        Assert.Matches(@"(?m)^\s+100\s+A newer version\.", text[codes..]);
        Assert.DoesNotContain("EXIT CODES:", Help(["skills", "--help"]));
    }

    private static string Help(string[] args, bool all = false)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output),
        });
        var app = new CommandApp();
        app.Configure(config =>
        {
            config.SetApplicationName("protostar");
            config.Settings.Console = console;
            config.SetHelpProvider(new GroupedHelp(
                config.Settings, [new("Start", [new("setup", "Set up in a word.")]), new("Resources", [new("skills", "Skills.")])], [new("PROTOSTAR_TOKEN", "An access token.")])
            {
                Tagline = "Backs up things.",
                StartHere = "protostar setup",
                ExitCodes = [new("0", "Success."), new("100", "A newer version.")],
                Sections = new Dictionary<string, IReadOnlyList<HelpSection>> { ["skills push"] = [new("Conflicts", "Keep mine.", ["--force"])] },
                All = all,
            });
            config.AddCommand<Nothing>("setup").WithDescription("Set up this machine at length.");
            config.AddCommand<Nothing>("stray").WithDescription("In no group.");
            config.AddCommand<Nothing>("capture").IsHidden();
            config.AddBranch("skills", skills => skills.AddCommand<Nothing>("push").WithDescription("Back up.")).WithAlias("skill");
        });

        Assert.Equal(0, app.Run(args.Length == 0 ? ["--help"] : args));
        return output.ToString();
    }

    private sealed class Nothing : Command
    {
        protected override int Execute(CommandContext context, CancellationToken cancellation) => 0;
    }
}
