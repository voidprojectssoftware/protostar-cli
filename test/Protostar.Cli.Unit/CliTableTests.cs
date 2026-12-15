using Protostar.Cli;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The one table layout (#255): the output's width, which columns give way and how, and notes under the table.</summary>
[Collection("ProtostarConfigDir")]
public sealed class CliTableTests
{
    // ── how wide output is ──────────

    [Fact]
    public void Columns_Wins_On_A_Terminal_And_When_Redirected()
    {
        Assert.Equal(100, CliTable.OutputWidth("100", redirected: true, terminal: 80));
        Assert.Equal(200, CliTable.OutputWidth("200", redirected: false, terminal: 80));
    }

    [Fact]
    public void Redirected_Output_Without_Columns_Is_Wide_Not_80()
    {
        Assert.Equal(CliTable.RedirectedWidth, CliTable.OutputWidth(null, redirected: true, terminal: 80));
        Assert.Equal(160, CliTable.RedirectedWidth);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wide")]
    [InlineData("0")]
    [InlineData("-5")]
    public void A_Terminal_Keeps_Its_Width_When_Columns_Holds_No_Width(string? columns) =>
        Assert.Equal(93, CliTable.OutputWidth(columns, redirected: false, terminal: 93));

    // ── which columns give way ──────────

    // The columns of a sessions list, as SessionsPresenter declares them.
    private static CliTable Sessions()
    {
        var table = new CliTable()
            .Column("Last active")
            .Column("Title", CellFit.Text, max: 48)
            .Column("Project", CellFit.Path, min: 10)
            .Column("Machine", drop: 4)
            .Column("Harness", drop: 1)
            .Column("Prompts", drop: 2, right: true)
            .Column("Size", drop: 3, right: true)
            .Column("Backup")
            .Column("Id");
        table.AddRow("2026-11-03 02:59", "CI failing on Node 22: lockfile out of date", "github.com/acme/acme-web", "vm-dev-01", "claude-code", "4", "16.9 KB", "backed up", "7a972e16 [grey]+1[/]");
        return table;
    }

    [Fact]
    public void A_Table_That_Fits_Is_Laid_Out_At_Its_Natural_Widths() =>
        Assert.Equal([16, 43, 24, 9, 11, 7, 7, 9, 11], Sessions().Fit(165));

    [Fact]
    public void Columns_Are_Left_Out_In_Their_Drop_Order_Before_A_Title_Is_Cut()
    {
        // 25 too wide: the harness, the prompts and the size go, and the title keeps every character.
        Assert.Equal([16, 43, 24, 9, null, null, null, 9, 11], Sessions().Fit(140));
    }

    [Fact]
    public void Once_Nothing_Can_Be_Left_Out_The_Widest_Text_Gives_Way()
    {
        // The machine is left out too, then the title gives 19 characters, down to the project's width.
        Assert.Equal([16, 24, 24, null, null, null, null, 9, 11], Sessions().Fit(100));
    }

    [Fact]
    public void A_Column_That_May_Be_Left_Out_Is_Shortened_Before_It_Or_Another_Is_Left_Out()
    {
        var table = new CliTable().Column("Name").Column("Harness", drop: 1).Column("Description", CellFit.Text, drop: 2);
        table.AddRow("acme", "claude-code", new string('d', 40));

        // The description gives way down to its minimum and the harness stays.
        Assert.Equal([4, 11, 12], table.Fit(37));
        // Narrower than that, the harness goes, and the description has its room back.
        Assert.Equal([4, null, 19], table.Fit(30));
    }

    [Fact]
    public void A_Column_Shortened_After_A_Rank_Gives_Way_Before_Higher_Ranks_Are_Left_Out_But_Not_Before_Lower_Ones()
    {
        // The sessions list since council wave 4: the title and the project give way before the machine is left out.
        var table = new CliTable()
            .Column("Last active")
            .Column("Title", CellFit.Text, min: 10, max: 48, shortenAfter: 3)
            .Column("Project", CellFit.Path, min: 10, shortenAfter: 3)
            .Column("Machine", drop: 4)
            .Column("Harness", drop: 1)
            .Column("Prompts", drop: 2, right: true)
            .Column("Size", drop: 3, right: true)
            .Column("Backup")
            .Column("Key");
        table.AddRow("2026-11-03", "CI failing on Node 22: lockfile out of date", "data-pipeline", "old-laptop", "claude-code", "4", "16.9 KB", "backed up", "7a972e16 +1");

        // Room for all but the harness: the harness goes, and the title keeps every character.
        Assert.Equal([11, 43, 13, 10, null, 7, 7, 9, 11], table.Fit(140));
        // At 80 columns the harness, prompts and size go, the title then the project give way, and the machine stays.
        Assert.Equal([11, 10, 10, 10, null, null, null, 9, 11], table.Fit(80));
        // Narrower, the machine goes and gives its room back, but the title and the project never go.
        Assert.Equal([11, 11, 12, null, null, null, null, 9, 11], table.Fit(70));
        Assert.Equal([11, 10, 10, null, null, null, null, 9, 11], table.Fit(40));
    }

    [Fact]
    public void Whole_Columns_Are_Never_Narrowed_And_A_Table_That_Cannot_Fit_Is_Drawn_Wider()
    {
        Assert.Equal([16, 12, 10, null, null, null, null, 9, 11], Sessions().Fit(20));
    }

    [Fact]
    public void A_Header_Is_Never_Cut()
    {
        var table = new CliTable().Column("Description that is long", CellFit.Text, min: 3).Column("Id");
        table.AddRow("short", "abc");

        Assert.Equal(24, table.Fit(10)[0]);
    }

    [Fact]
    public void Max_Caps_A_Text_Column_However_Much_Room_There_Is()
    {
        var table = new CliTable().Column("Description", CellFit.Text, max: 20);
        table.AddRow(new string('x', 100));

        Assert.Equal(20, table.Fit(1000)[0]);
    }

    // ── how a cell gives way ──────────

    [Fact]
    public void Text_Is_Cut_At_The_End_With_An_Ellipsis()
    {
        Assert.Equal("CI failing on…", CliTable.Shorten("CI failing on Node 22", CellFit.Text, 14));
        Assert.Equal("short", CliTable.Shorten("short", CellFit.Text, 14));
    }

    [Fact]
    public void A_Path_Is_Cut_At_The_Start_From_A_Separator()
    {
        Assert.Equal("…/skills/x", CliTable.Shorten("/home/me/acme-web/.claude/skills/x", CellFit.Path, 12));
        Assert.Equal("…/acme-web", CliTable.Shorten("github.com/acme/acme-web", CellFit.Path, 10));
    }

    [Fact]
    public void A_Whole_Cell_Is_Never_Cut()
    {
        var id = "a02aeed0-39bd-4a4e-bbf4-d6b6ec12cc40";

        Assert.Equal(id, CliTable.Shorten(id, CellFit.Whole, 8));
    }

    [Fact]
    public void Shortening_Keeps_Styles_And_Escapes()
    {
        Assert.Equal("[grey]…/a[[b]][/]", CliTable.Shorten("[grey]/long/folder/a[[b]][/]", CellFit.Path, 6));
        Assert.Equal("name [grey]sub…[/]", CliTable.Shorten("name [grey]subpath[/]", CellFit.Text, 9));
    }

    [Fact]
    public void Each_Line_Of_A_Cell_Is_Shortened_On_Its_Own()
    {
        Assert.Equal("abcd…\nxy", CliTable.Shorten("abcdefgh\nxy", CellFit.Text, 5));
        Assert.Equal(8, CliTable.Width("abcdefgh\nxy"));
    }

    [Fact]
    public void Width_Counts_What_Is_Printed_Not_The_Markup()
    {
        Assert.Equal(9, CliTable.Width("[green]backed up[/]"));
        Assert.Equal(3, CliTable.Width("[[1]]"));
    }

    // ── notes ──────────

    [Fact]
    public void The_Same_Note_Gets_The_Same_Number()
    {
        var table = new CliTable().Column("Name");

        var first = table.Note("Belongs to project a.");
        var second = table.Note("Gone from the registry.");
        var again = table.Note("Belongs to project a.");

        Assert.Equal(first, again);
        Assert.NotEqual(first, second);
        Assert.StartsWith(" ", first);
    }

    [Fact]
    public void A_Rendered_Table_Never_Splits_An_Id_And_Puts_The_Explanation_Under_It()
    {
        var output = Render(80, table =>
        {
            table.Column("Name").Column("This machine").Column("Description", CellFit.Text, drop: 1, max: 60);
            var explanation = "Belongs to project github.com/acme/acme-web, not this folder's; pull it from a checkout of that project.";
            table.AddRow("acme-deploy-preview", "other project" + table.Note(explanation), "Deploy a preview build of acme-web for a branch and post the link.");
            table.AddRow("commit-message", "up to date", "Write a conventional commit message for the staged changes.");
        });
        var lines = output.Split('\n');

        Assert.Contains(lines, l => l.Contains("│ acme-deploy-preview │"));
        Assert.Contains(lines, l => l.Contains("other project"));
        Assert.Single(lines, l => l.Contains("Belongs to project github.com/acme/acme-web, not this folder's; pull it from a checkout of that project."));
        // The table rows fit 80 columns; the note under it is one line, never wrapped.
        Assert.All(lines.Where(l => l.StartsWith('│') || l.StartsWith('╭')), l => Assert.True(l.TrimEnd().Length <= 80, l));
        Assert.Equal(2, lines.Count(l => l.StartsWith("│ ") && !l.Contains("Name")));
    }

    [Fact]
    public void FromHome_Writes_The_Home_Folder_As_A_Tilde()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.Equal($"~{Path.DirectorySeparatorChar}.protostar", CliTable.FromHome(Path.Combine(home, ".protostar")));
        Assert.Equal("~", CliTable.FromHome(home));
        Assert.Equal(home + "-other", CliTable.FromHome(home + "-other"));
        Assert.Equal("/elsewhere/x", CliTable.FromHome("/elsewhere/x"));
    }

    [Fact]
    public void LeftOut_names_the_columns_left_out_and_the_width_that_shows_them()
    {
        string? narrow = null;
        string? wide = null;
        void Build(CliTable table)
        {
            table.Column("Machine").Column("System", drop: 1).Column("Memory pulled", drop: 2);
            table.AddRow("old-laptop", "Linux 6.8.0-149-generic x64", "12 files");
        }

        Render(25, table => { Build(table); narrow = table.LeftOut("and --json has everything."); });
        Render(200, table => { Build(table); wide = table.LeftOut("and --json has everything."); });

        Assert.Equal("System and Memory pulled are left out at 25 columns; 60 columns show them, and --json has everything.", narrow);
        Assert.Null(wide);
    }

    private static string Render(int width, Action<CliTable> build)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output),
            Interactive = InteractionSupport.No,
        });
        console.Profile.Width = width;
        using (FlowConsole.Capture(console))
        {
            var table = new CliTable();
            build(table);
            table.Write();
        }
        return output.ToString().Replace("\r", "");
    }
}
