using Protostar.Cli.Harness;
using Spectre.Console;

namespace Protostar.Cli.Skills;

/// <summary>
/// The console face of <see cref="ISkillService"/>: renders a <see cref="SkillDiscoveryResult"/> as a
/// table, or the matching error/empty message, and returns the process exit code. Kept out of the
/// service so discovery stays presentation-free and testable, mirroring
/// <c>HookInstallPresenter</c> for the hooks concern.
/// </summary>
internal static class SkillsPresenter
{
    /// <summary>Render a discovery result and return the process exit code (0 success, 1 a query failure).</summary>
    public static int Render(SkillDiscoveryResult result, IHarnessCatalog catalog)
    {
        switch (result.Failure)
        {
            case SkillQueryFailure.UnknownHarness:
                AnsiConsole.MarkupLine(
                    $"[{Theme.Fail}]Unknown harness '{Markup.Escape(result.OffendingHarnessId!)}'.[/] " +
                    $"Known: {catalog.KnownIds}");
                return 1;
            case SkillQueryFailure.Unsupported:
                AnsiConsole.MarkupLine(
                    $"[{Theme.Fail}]Harness '{Markup.Escape(result.OffendingHarnessId!)}' does not support skill discovery.[/]");
                return 1;
        }

        if (result.Skills.Count == 0)
        {
            AnsiConsole.MarkupLine($"[{Theme.Muted}]No skills found.[/]");
            return 0;
        }

        var table = new CliTable()
            .Column("Scope")
            .Column("Name")
            .Column("Description", CellFit.Text, drop: 1, max: 80);
        foreach (var skill in result.Skills)
        {
            // The placeholder is markup, so it must not be escaped; a real description must be.
            var description = skill.Description is null
                ? $"[{Theme.Muted}](no description)[/]"
                : Markup.Escape(skill.Description);
            table.AddRow(
                ScopeWord(skill.Scope),
                Markup.Escape(skill.Name),
                description);
        }
        table.Write();
        return 0;
    }

    /// <summary>A scope as messages and tables say it: "personal" (the harness's own skills folder) or "project".</summary>
    /// <remarks><c>--json</c> keeps "global", which scripts read.</remarks>
    internal static string ScopeWord(SkillScope scope) => scope == SkillScope.Global ? "personal" : "project";
}
