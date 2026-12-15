using Protostar.Cli.Infrastructure;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="PlanView"/>: the same lines styled on a terminal and plain when piped, then one question.</summary>
public sealed class PlanViewTests
{
    private static PlanView Sample() => new PlanView("Here is what setup will change on this machine.")
        .Group("From the registry", new PlanItem("5 skills", "~/.claude/skills"), new PlanItem("2 agents", "~/.claude/agents"))
        .Group($"Into your checkout of [{Theme.Accent}]acme-web[/]", new PlanItem("1 project skill", "~/repos/acme-web/.claude/skills"))
        .Group("Nothing here", [])
        .Note("Your Claude Code settings stay as they are.");

    [Fact]
    public void Plain_output_has_no_star_rail_or_styles_and_lines_up_the_asides()
    {
        var lines = Sample().Lines(decorated: false, glyphs: true);

        Assert.Equal(
        [
            "Here is what setup will change on this machine.",
            "  From the registry",
            "    5 skills         ~/.claude/skills",
            "    2 agents         ~/.claude/agents",
            "  Into your checkout of acme-web",
            "    1 project skill  ~/repos/acme-web/.claude/skills",
            "  Your Claude Code settings stay as they are.",
        ], lines.Select(Markup.Remove));
        // Plain lines carry no markup at all, so nothing but the words reaches a pipe or NO_COLOR.
        Assert.All(lines, l => Assert.Equal(Markup.Remove(l), l.Replace("[[", "[").Replace("]]", "]")));
    }

    [Fact]
    public void Styled_output_opens_with_the_accent_star_runs_a_muted_rail_and_keeps_the_same_columns()
    {
        var styled = Sample().Lines(decorated: true, glyphs: true);
        var plain = Sample().Lines(decorated: false, glyphs: true);

        Assert.Equal($"[{Theme.Accent}]✦[/] [bold]Here is what setup will change on this machine.[/]", styled[0]);
        Assert.Equal($"[{Theme.Muted}]│[/] [bold]From the registry[/]", styled[1]);
        Assert.Equal($"[{Theme.Muted}]│[/]   5 skills         [{Theme.Muted}]~/.claude/skills[/]", styled[2]);
        Assert.Equal($"[{Theme.Muted}]│[/] [{Theme.Muted}]Your Claude Code settings stay as they are.[/]", styled[^1]);
        // Past the star and the rail, the words sit where the plain ones do.
        Assert.Equal(plain.Skip(1).Select(l => Markup.Remove(l)[2..]), styled.Skip(1).Select(l => Markup.Remove(l)[2..]));
    }

    [Fact]
    public void Without_glyphs_the_star_and_rail_are_ascii()
    {
        var lines = Sample().Lines(decorated: true, glyphs: false).Select(Markup.Remove).ToList();

        Assert.StartsWith("* Here is what", lines[0]);
        Assert.All(lines.Skip(1), l => Assert.StartsWith("| ", l));
        Assert.Equal("` Going ahead.", Markup.Remove(PlanView.Closing("Going ahead.", decorated: true, glyphs: false)));
    }

    [Fact]
    public void Text_with_brackets_is_never_read_as_markup_when_plain()
    {
        var lines = new PlanView("Delete [[x]]?").Group(null, new PlanItem("a [[b]]", "c [[d]]")).Lines(decorated: false, glyphs: true);

        Assert.Equal(["Delete [x]?", "  a [b]  c [d]"], lines.Select(Markup.Remove));
    }

    [Fact]
    public void Details_go_under_their_line_indented_further()
    {
        var lines = new PlanView("h").Group("To change", new PlanItem("settings/model") { Details = ["this machine  \"sonnet\""] })
            .Lines(decorated: false, glyphs: true);

        Assert.Equal(["h", "  To change", "    settings/model", "      this machine  \"sonnet\""], lines.Select(Markup.Remove));
    }

    [Fact]
    public void A_destination_is_written_from_home_and_a_long_one_is_cut_at_its_start()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // The separator is the system's, as in every table (CliTable.FromHome): ~\.claude\skills on Windows.
        Assert.Equal(Path.Combine("~", ".claude", "skills"), PlanView.Path(Path.Combine(home, ".claude", "skills")));
        var cut = Markup.Remove(PlanView.Path(Path.Combine(["/srv", .. Enumerable.Repeat("deep-folder", 8), ".claude", "skills"])));
        Assert.StartsWith("…", cut);
        Assert.EndsWith(Path.Combine(".claude", "skills"), cut);
        Assert.True(cut.Length <= 56, cut);
    }

    [Theory]
    [InlineData('y', true)]
    [InlineData('n', false)]
    public void Ask_prints_the_plan_then_the_one_question_last(char key, bool expected)
    {
        var output = new StringWriter();
        var inner = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.Yes,
        });
        inner.Profile.Width = 160;
        bool answer;
        using (Terminal.AssumeTerminal())
        using (FlowConsole.Capture(new Answering(inner, key)))
            answer = Sample().Ask("Go ahead?", yesByDefault: true);

        Assert.Equal(expected, answer);
        var text = output.ToString().Replace("\r", "");
        Assert.StartsWith("Here is what setup will change on this machine.\n", text);
        Assert.True(text.IndexOf("stay as they are", StringComparison.Ordinal) < text.IndexOf("Go ahead? [y/n] (y)", StringComparison.Ordinal), text);
    }

    // cli#346: what is off in a plan is turned on by a third answer to its one question, never by a second question.
    [Theory]
    [InlineData('y', "Yes")]
    [InlineData('s', "Also")]
    [InlineData('S', "Also")]
    [InlineData('n', "No")]
    [InlineData('\r', "Yes")]
    public void A_third_answer_is_still_one_question_with_yes_by_default(char key, string expected)
    {
        var output = new StringWriter();
        var inner = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.Yes,
        });
        inner.Profile.Width = 160;
        PlanAnswer answer;
        using (Terminal.AssumeTerminal())
        using (FlowConsole.Capture(new Answering(inner, key)))
            answer = Sample().Ask("Go ahead?", also: "s");

        Assert.Equal(Enum.Parse<PlanAnswer>(expected), answer);
        var text = output.ToString().Replace("\r", "");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "Go ahead\\?"));
        Assert.Contains("Go ahead? [y/s/n] (y):", text);
        Assert.True(text.IndexOf("stay as they are", StringComparison.Ordinal) < text.IndexOf("Go ahead?", StringComparison.Ordinal), text);
    }

    [Fact]
    public void A_question_no_by_default_says_so()
    {
        var prompt = PlanView.Question("Delete the skill x?", yesByDefault: false);

        Assert.False(prompt.DefaultValue);
        Assert.Equal(Style.Parse(Theme.Accent), prompt.DefaultValueStyle);
    }
}
