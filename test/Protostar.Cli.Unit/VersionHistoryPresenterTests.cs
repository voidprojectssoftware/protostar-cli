using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Versions;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Contract tests for <see cref="VersionHistoryPresenter.RenderHistory"/>: one row per
/// version, a rename or delete said on the version it happened at, and one machine label per machine (registry#215).
/// </summary>
public sealed class VersionHistoryPresenterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 10, 27, 0, TimeSpan.Zero);
    private static readonly Guid Laptop = Guid.NewGuid();
    private static readonly RegistryHistoryMachine SofiaLaptop = new(Laptop, "sofia-laptop");

    private static RegistryProvenance Linux(string? release) => new(Laptop, "sofia-laptop", "linux", release, "x64", "0.40.0", null, null, null);

    private static RegistryHistoryEntry Version(
        string change, int number, int minute, RegistryProvenance? provenance = null, string? from = null, string? to = null,
        IReadOnlyList<RegistryHistoryEvent>? events = null) =>
        new(change, number, T0.AddMinutes(minute), $"HASH{number}", SofiaLaptop, from, to, true, provenance, events);

    [Fact]
    public void Create_then_a_rename_that_set_the_name_line_is_two_rows_two_versions_and_one_machine_label()
    {
        var output = Render(new RegistryHistory("sofia-sql-reviewer", null, false,
        [
            Version("renamed", 2, 2, Linux(null), "sofia-reviewer", "sofia-sql-reviewer"),
            Version("created", 1, 0, Linux("ubuntu 22.04")),
        ]));

        var rows = Rows(output);
        Assert.Equal(2, rows.Count);
        Assert.Contains("v2", rows[0]);
        Assert.Contains("renamed from sofia-reviewer", rows[0]);
        Assert.Contains("v1", rows[1]);
        Assert.Contains("created", rows[1]);
        Assert.All(rows, r => Assert.Contains("sofia-laptop ubuntu 22.04", r));
        Assert.DoesNotContain(" linux", output);
        Assert.Contains("2 versions.", output);
    }

    [Fact]
    public void A_rename_that_stored_no_version_is_said_on_the_version_current_then()
    {
        var output = Render(new RegistryHistory("beta", null, false,
        [
            Version("created", 1, 0, events: [new RegistryHistoryEvent("renamed", T0.AddMinutes(5), "alpha", "beta")]),
        ]));

        Assert.Contains("created, then renamed from alpha", Assert.Single(Rows(output)));
        Assert.Contains("1 version.", output);
    }

    [Fact]
    public void A_deleted_agent_has_one_row_per_kept_version_and_the_delete_on_the_last()
    {
        RegistryHistoryEntry Kept(string change, int number, IReadOnlyList<RegistryHistoryEvent>? events = null) =>
            new(change, number, null, $"HASH{number}", null, null, null, false, null, events);
        var output = Render(new RegistryHistory("sofia-sql-reviewer", null, true,
        [
            Kept("edited", 2, [new RegistryHistoryEvent("deleted", T0.AddMinutes(9), null, null)]),
            Kept("created", 1),
        ], DeletedAt: T0.AddMinutes(9)));

        var rows = Rows(output);
        Assert.Equal(2, rows.Count);
        Assert.Contains("edited, then deleted", rows[0]);
        Assert.Contains("with its 2 versions", output);
        Assert.Contains(T0.AddMinutes(9).ToLocalTime().ToString("yyyy-MM-dd HH:mm"), output);
    }

    // The table's body rows: the lines that name a version.
    private static List<string> Rows(string output) =>
        output.Split('\n').Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\W*v\d+\b")).ToList();

    private static string Render(RegistryHistory history)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output),
            Interactive = InteractionSupport.No,
        });
        console.Profile.Width = 200;
        var target = new HistoryTarget(new Uri("https://registry.test"), "token", HistoryKind.Agent, history.Name, null, null);
        var result = new HistoryResult(new HistoryFind(target, null, null, target.Registry), history, null);
        using (FlowConsole.Capture(console))
            Assert.Equal(0, VersionHistoryPresenter.RenderHistory(result, new HarnessCatalog([]), json: false));
        return output.ToString().Replace("\r", "");
    }
}
