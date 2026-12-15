using System.IO;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>How <c>configs pull</c> ends when entries were left: amber and exit 0 when only an optional tool is missing, red and 1 otherwise (cli#347).</summary>
public sealed class ConfigPullOutcomeTests
{
    private static async Task<(int Exit, string Text)> Pull(Func<string, ConfigurationWriteOutcome?> outcome)
    {
        var configurations = new FakeConfigurations { Outcome = outcome };
        configurations.Entries.Add(("mcp/fetch", ApplyStep.Add, false));
        configurations.Entries.Add(("settings/model", ApplyStep.Change, false));
        configurations.Entries.Add(("settings/statusLine", ApplyStep.Add, false));
        var plan = (await configurations.PlanPullAsync(null, null, ConfigSide.OfMachine("old-laptop"), CancellationToken.None)).Value!;
        var pulled = configurations.ApplyPull(plan, force: false, flagged: true);

        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output),
            Interactive = InteractionSupport.No,
        });
        console.Profile.Width = 1000;
        int exit;
        using (FlowConsole.Capture(console))
            exit = ConfigurationPresenter.RenderPulled(pulled);
        return (exit, output.ToString().ReplaceLineEndings("\n"));
    }

    private static ConfigurationWriteOutcome NoClaude(string key) =>
        new(key, false, [$"claude mcp add-json --scope user {key[4..]} '{{}}'"], "no claude command was found") { Optional = true };

    [Fact]
    public async Task Entries_that_wait_only_for_the_claude_command_are_skipped_and_the_pull_exits_0()
    {
        var (exit, text) = await Pull(key => key.StartsWith("mcp/", StringComparison.Ordinal) ? NoClaude(key) : null);

        Assert.Equal(0, exit);
        Assert.Contains("Pulled old-laptop's setup, version 3: 1 added, 1 changed.", text);
        Assert.Contains("Skipped: mcp/fetch: no claude command was found\n  To apply it by hand:\n    claude mcp add-json --scope user fetch '{}'", text);
        Assert.Contains(
            "2 entries written; 1 entry skipped, as it needs Claude Code's `claude` command. Install Claude Code, then run `protostar configs pull old-laptop` again: it writes only what is still missing.",
            text);
        Assert.DoesNotContain("Not applied", text);
        Assert.DoesNotContain("not applied", text);
    }

    [Fact]
    public async Task An_entry_that_failed_for_another_reason_still_exits_1()
    {
        var (exit, text) = await Pull(key => key switch
        {
            "mcp/fetch" => NoClaude(key),
            "settings/model" => new ConfigurationWriteOutcome(key, false, [], "Could not write settings.json: denied"),
            _ => null,
        });

        Assert.Equal(1, exit);
        Assert.Contains("Not applied: settings/model: Could not write settings.json: denied", text);
        Assert.Contains("1 of 2 entries not applied;", text);
        Assert.Contains("1 entry skipped, as it needs Claude Code's `claude` command.", text);
        Assert.DoesNotContain("written; 1 entry skipped", text);
    }

    [Fact]
    public void A_skipped_entry_is_amber_with_the_warning_symbol_and_a_failed_one_red()
    {
        var skipped = ConfigurationPresenter.NotApplied(NoClaude("mcp/fetch"));
        var failed = ConfigurationPresenter.NotApplied(new ConfigurationWriteOutcome("mcp/fetch", false, [], "claude exited with 1."));

        Assert.StartsWith($"{Theme.Warning}[{Theme.Warn}]Skipped: ", skipped);
        Assert.StartsWith($"{Theme.Failed}[{Theme.Fail}]Not applied: ", failed);
        Assert.StartsWith($"{Theme.Warning}[{Theme.Warn}]1 entry skipped", ConfigurationPresenter.SkippedLine(1, 0, "protostar configs pull x"));
    }
}
