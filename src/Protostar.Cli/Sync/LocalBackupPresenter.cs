using Spectre.Console;

namespace Protostar.Cli.Sync;

/// <summary>Shows a <see cref="LocalBackup"/>: the "Backed up" cell of <c>skills list --local</c> and <c>agents list --local</c>, and the line under the table.</summary>
internal static class LocalBackupPresenter
{
    /// <summary>The column's heading.</summary>
    public const string Heading = "Backed up";

    /// <summary>The cell for one copy: its version, or what is not backed up, in the warning colour; a dash when nothing is known.</summary>
    public static string Cell(LocalBackup? backup) => backup switch
    {
        { State: LocalBackupState.BackedUp, Version: { } version } => $"v{version}",
        { State: LocalBackupState.BackedUp } => "yes",
        { State: LocalBackupState.Changed, Version: { } version } => $"[{Theme.Warn}]changed since v{version}[/]",
        { State: LocalBackupState.Changed } => $"[{Theme.Warn}]changed here[/]",
        { State: LocalBackupState.Never } => $"[{Theme.Warn}]not yet[/]",
        _ => $"[{Theme.Muted}]-[/]",
    };

    /// <summary>Says how many of the copies shown are not backed up and the command that backs them up; nothing when all are.</summary>
    /// <param name="noun">"skill" or "agent".</param>
    /// <param name="push">The command that backs them up.</param>
    public static void WriteNotBackedUp(IEnumerable<LocalBackup?> shown, string noun, string push)
    {
        var changed = shown.Count(b => b?.State is LocalBackupState.Changed or LocalBackupState.Never);
        if (changed == 0)
            return;

        var what = changed == 1 ? $"1 {noun} here is" : $"{changed} {noun}s here are";
        Theme.Line($"[{Theme.Warn}]{what} not backed up yet.[/] To back {(changed == 1 ? "it" : "them")} up: [{Theme.Accent}]{push}[/]");
    }
}
