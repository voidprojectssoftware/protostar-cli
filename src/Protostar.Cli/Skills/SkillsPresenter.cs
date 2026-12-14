using Protostar.Cli.Harness;
using Protostar.Cli.Sync;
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
    /// <param name="backups">
    /// For <c>skills list --local</c>, how each skill, by directory, stands against what this machine backed up: a "Backed
    /// up" column and a line for what is not. <c>null</c> for neither.
    /// </param>
    public static int Render(SkillDiscoveryResult result, IHarnessCatalog catalog, IReadOnlyDictionary<string, LocalBackup>? backups = null)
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
            .Column("Name");
        if (backups is not null)
            table.Column(LocalBackupPresenter.Heading);
        table.Column("Description", CellFit.Text, drop: 1, max: 80);
        foreach (var skill in result.Skills)
        {
            // The placeholder is markup, so it must not be escaped; a real description must be.
            var description = skill.Description is null
                ? $"[{Theme.Muted}](no description)[/]"
                : Markup.Escape(skill.Description);
            CliCell[] cells = backups is null
                ? [ScopeWord(skill.Scope), Markup.Escape(skill.Name), description]
                : [ScopeWord(skill.Scope), Markup.Escape(skill.Name), LocalBackupPresenter.Cell(backups.GetValueOrDefault(skill.Path)), description];
            table.AddRow(cells);
        }
        table.Write();
        if (backups is not null)
            LocalBackupPresenter.WriteNotBackedUp(result.Skills.Select(s => backups.GetValueOrDefault(s.Path)), "skill", "protostar skills push");
        return 0;
    }

    /// <summary>A scope as messages and tables say it: "personal" (the harness's own skills folder) or "project".</summary>
    /// <remarks><c>--json</c> keeps "global", which scripts read.</remarks>
    internal static string ScopeWord(SkillScope scope) => scope == SkillScope.Global ? "personal" : "project";
}
