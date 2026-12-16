using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Memory;

/// <summary>Renders memories push and status results to the console and picks the exit code.</summary>
/// <remarks>Shows paths, counts and sizes only, never a file's content: memory can hold sensitive notes.</remarks>
internal static class MemoryPresenter
{
    /// <summary>Renders a push and returns the exit code: 0 when every folder was backed up (skipped folders are reported, not failed), 1 otherwise.</summary>
    /// <param name="json">
    /// Print one JSON array instead of the table: a <see cref="MemoryJson.PushRecord"/> per memory folder, then a
    /// <see cref="MemoryJson.SkippedRecord"/> per folder that was skipped. When the run stopped early, the error object is
    /// all standard output has (SessionsJson.EndOutput); a folder not backed up makes the exit code 1 (<c>incomplete</c>).
    /// </param>
    public static int RenderPush(MemoryPushResult result, IHarnessCatalog catalog, bool json = false)
    {
        if (json)
        {
            if (SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } stopped)
                return SessionsJson.Error(SessionsJson.Code(result.Failure)!, stopped);
            SessionsJson.WriteArray(result.Folders.Select(MemoryJson.PushRecord).Concat(result.Skipped.Select(MemoryJson.SkippedRecord)));
            return result.Complete ? 0 : SessionsJson.Error(SessionsJson.Incomplete, "Some memory folders were not backed up; see each record's error.");
        }

        if (SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } message)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
            return 1;
        }

        var sent = result.Folders.Where(f => f.Uploaded + f.Deleted > 0 || f.Error is not null).ToList();
        if (sent.Count > 0)
        {
            var table = new CliTable()
                .Column("Project", CellFit.Path, drop: 1, min: 10)
                .Column("Folder", CellFit.Path, min: 16)
                .Column("Uploaded", right: true)
                .Column("Deleted", right: true)
                .Column("Result");
            foreach (var f in sent)
            {
                table.AddRow(
                    Markup.Escape(f.ProjectName ?? "?"),
                    Markup.Escape(CliTable.FromHome(f.Directory)),
                    f.Uploaded.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    f.Deleted.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    f.Error is null ? $"[{Theme.Ok}]backed up[/]" : $"[{Theme.Fail}]failed[/]" + table.Note(Markup.Escape(f.Error)));
            }
            table.Write();
        }

        foreach (var line in ProblemLines(result))
            AnsiConsole.MarkupLine(line);
        if (SharedLine(result.Skipped) is { } shared)
            AnsiConsole.MarkupLine(shared);
        foreach (var placed in result.Folders.Where(f => f.Placed))
            AnsiConsole.MarkupLine($"Memory of {Markup.Escape(placed.Folder)}, backed up when nobody could place it, is filed under [{Theme.Accent}]{Markup.Escape(placed.ProjectName ?? "?")}[/] now.");

        var authority = Markup.Escape(result.Registry!.GetLeftPart(UriPartial.Authority));
        var machine = Markup.Escape(result.Machine ?? "this machine");
        var uploaded = result.Folders.Sum(f => f.Uploaded);
        var deleted = result.Folders.Sum(f => f.Deleted);
        var projects = result.Folders.Count(f => f.Uploaded + f.Deleted > 0);
        if (result.Folders.Count == 0)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]No agent memory found on this machine.[/]");
        else if (uploaded + deleted == 0 && result.Complete && result.Folders.All(f => f.Erased.Count == 0))
            AnsiConsole.MarkupLine($"Memory for {SessionsPresenter.Count(result.Folders.Count, "project")} was already up to date in [{Theme.Muted}]{authority}[/].");
        else if (uploaded + deleted == 0 && result.Complete)
            AnsiConsole.MarkupLine($"Nothing else to back up for {SessionsPresenter.Count(result.Folders.Count, "project")} in [{Theme.Muted}]{authority}[/].");
        else
            AnsiConsole.MarkupLine(
                $"Backed up {SessionsPresenter.Count(uploaded, "file")} for {SessionsPresenter.Count(projects, "project")} from [{Theme.Muted}]{machine}[/]" +
                (deleted > 0 ? $", and recorded {SessionsPresenter.Count(deleted, "deleted file")}" : "") +
                $". Registry: [{Theme.Muted}]{authority}[/].");

        return result.Complete ? 0 : 1;
    }

    /// <summary>Renders memories status and returns the exit code: 0 when nothing is pending, 1 otherwise.</summary>
    public static int RenderStatus(MemoryStatusResult result, IHarnessCatalog catalog)
    {
        if (SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } message)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
            return 1;
        }

        var pending = result.Folders.Where(f => f.Pending > 0).ToList();
        var conflicted = result.Folders.Where(f => f.Conflicts.Count > 0).ToList();
        var moved = result.Folders.Sum(f => f.Moved.Count);
        if (pending.Count + conflicted.Count + moved > 0)
        {
            var table = new CliTable().Column("Folder", CellFit.Path, min: 16).Column("Not backed up, or to resolve", CellFit.Path, min: 16);
            var resolve = $"[{Theme.Warn}]Conflict copy:[/] merge it into the file it is beside, then delete it.";
            var movedAway = $"[{Theme.Warn}]Moved away:[/] it moved to another project but was changed here, so it is kept and not backed up. " +
                "Copy the changes over with `protostar memories edit`, then delete it.";
            foreach (var f in result.Folders.Where(f => f.Pending > 0 || f.Conflicts.Count > 0 || f.Moved.Count > 0))
            {
                var lines = f.New.Select(p => $"{Markup.Escape(p)} [{Theme.Muted}](new)[/]")
                    .Concat(f.Changed.Select(p => $"{Markup.Escape(p)} [{Theme.Muted}](changed)[/]"))
                    .Concat(f.Deleted.Select(p => $"{Markup.Escape(p)} [{Theme.Muted}](deleted here)[/]"))
                    .Concat(f.Conflicts.Select(p => $"{Markup.Escape(p)} [{Theme.Warn}](conflict)[/]{table.Note(resolve)}"))
                    .Concat(f.Moved.Select(m => $"{Markup.Escape(m.Path)} [{Theme.Warn}](moved to {Markup.Escape(m.Project)})[/]{table.Note(movedAway)}"));
                table.AddRow(Markup.Escape(CliTable.FromHome(f.Directory)), string.Join('\n', lines));
            }
            table.Write();
        }

        foreach (var line in ProblemLines(result.Folders.SelectMany(f => f.Oversized.Select(o => (f.Folder, o))), result.Skipped))
            AnsiConsole.MarkupLine(line);
        if (SharedLine(result.Skipped) is { } shared)
            AnsiConsole.MarkupLine(shared);

        var files = result.Folders.Sum(f => f.Pending + f.UpToDate);
        var conflicts = conflicted.Sum(f => f.Conflicts.Count);
        AnsiConsole.MarkupLine(
            $"Memory for {SessionsPresenter.Count(result.Folders.Count, "project")} on this machine, {SessionsPresenter.Count(files, "file")}. " +
            (pending.Count == 0 ? $"[{Theme.Ok}]All backed up.[/]" : $"[{Theme.Warn}]{SessionsPresenter.Count(pending.Sum(f => f.Pending), "file")} not backed up yet.[/] Run `protostar memories push`.") +
            (conflicts > 0 ? $" [{Theme.Warn}]{SessionsPresenter.Count(conflicts, "conflict")} to resolve.[/]" : "") +
            (moved > 0 ? $" [{Theme.Warn}]{SessionsPresenter.Count(moved, "moved file")} kept here with changes.[/]" : ""));
        return result.FullySynced ? 0 : 1;
    }

    /// <summary>Renders a pull and returns the exit code: 0 when no folder failed (kept files and absent projects are reported, not failed), 1 otherwise.</summary>
    /// <param name="json">
    /// Print one JSON array instead of text: a <see cref="MemoryJson.PullRecord"/> per checkout written to, then a
    /// <see cref="MemoryJson.NotHereRecord"/> per project with no checkout here. When the run stopped early, the error object is
    /// all standard output has; a checkout not written makes the exit code 1 (<c>incomplete</c>).
    /// </param>
    public static int RenderPull(MemoryPullResult result, IHarnessCatalog catalog, bool json = false)
    {
        if (json)
        {
            if (SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } stopped)
                return SessionsJson.Error(SessionsJson.Code(result.Failure)!, stopped);
            SessionsJson.WriteArray(result.Folders.Select(MemoryJson.PullRecord).Concat(result.NotHere.Select(MemoryJson.NotHereRecord)));
            return result.Complete ? 0 : SessionsJson.Error(SessionsJson.Incomplete, "Some checkouts were not written to; see each record's error.");
        }

        if (SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } message)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
            return 1;
        }

        foreach (var line in PullLines(result))
            Theme.Line(line);
        return result.Complete ? 0 : 1;
    }

    // The summary line, then one line per checkout where something happened, one per file to tell about, and the projects not here.
    private static List<string> PullLines(MemoryPullResult result)
    {
        if (result.NoHarness)
            return ["No supported harness that keeps agent memory was found on this machine."];
        if (result.Projects == 0)
            return ["No memory in the registry yet."];

        var conflicted = result.Folders.Sum(f => f.Notes.Count(n => n.Kind == MemoryPullNoteKind.Conflicted));
        var upToDate = result.Folders.Sum(f => f.UpToDate);
        var moved = Theme.Counts((result.Written, "written", null), (result.Updated, "updated", null), (conflicted, "conflicted", Theme.Warn));
        var lines = new List<string>
        {
            moved is null
                ? $"Nothing to pull{(upToDate > 0 ? $"; {SessionsPresenter.Count(upToDate, "file")} already here" : "")}."
                : $"Pulled memory for {SessionsPresenter.Count(result.Folders.Select(f => f.ProjectName).Distinct().Count(), "project")}: " +
                    $"{moved}{(upToDate > 0 ? $", {upToDate} already here" : "")}.",
        };

        lines.AddRange(FolderLines(result, _ => true).Select(l => $"  {l}"));
        if (result.NotHere.Count > 0)
            lines.AddRange(
            [
                $"  Not on this machine: {Names(result.NotHere)}.",
                $"    Clone one, open it in your harness or name its folder with --scan, then pull again.{AllNames(result.NotHere)}",
            ]);
        return lines;
    }

    /// <summary>One line per checkout where a pull wrote something, failed or has a note to tell, with a line for each note <paramref name="show"/> keeps.</summary>
    /// <remarks>Shared with the Memory step of <c>setup</c> and <c>sync</c>, so a pull reads the same either way.</remarks>
    public static IEnumerable<string> FolderLines(MemoryPullResult result, Func<MemoryPullNote, bool> show)
    {
        foreach (var folder in result.Folders)
        {
            var notes = folder.Notes.Where(show).ToList();
            if (folder.Written + folder.Updated + notes.Count == 0 && folder.Error is null)
                continue;
            var did = folder.Error is { } error
                ? $": [{Theme.Fail}]{Markup.Escape(error)}[/]"
                : Theme.Counts((folder.Written, "written", null), (folder.Updated, "updated", null)) is { } counts ? $": {counts}" : "";
            yield return $"[{Theme.Accent}]{Markup.Escape(folder.ProjectName)}[/]{did} [{Theme.Muted}]({Markup.Escape(folder.MemoryFolder)})[/]";
            foreach (var note in notes)
                yield return $"  {Markup.Escape(note.Path)}: {Describe(note)}";
        }
    }

    private const int FewNames = 3;

    /// <summary>The projects by name, counted past the first few.</summary>
    public static string Names(IReadOnlyList<MemoryPullAbsent> projects) =>
        string.Join(", ", projects.Take(FewNames).Select(p => $"[{Theme.Accent}]{Markup.Escape(p.ProjectName)}[/]")) +
        (projects.Count > FewNames ? $" and {projects.Count - FewNames} more" : "");

    /// <summary>Where to see the names <see cref="Names"/> left out; empty when it left out none.</summary>
    public static string AllNames(IReadOnlyList<MemoryPullAbsent> projects) =>
        projects.Count > FewNames ? $" [{Theme.Accent}]`protostar memories list`[/] names them all." : "";

    private static string Describe(MemoryPullNote note) => note.Kind switch
    {
        MemoryPullNoteKind.Conflicted =>
            $"[{Theme.Warn}]conflicted (here and on {Machines(note)})[/]. Kept this machine's; {Machines(note)}'s is beside it as " +
            $"{Markup.Escape(note.Detail ?? "")}, listed in {MemoryIndex.FileName}. Merge it by hand, then delete the copy.",
        MemoryPullNoteKind.Merged => $"changed here and on {Machines(note)}; merged line by line, {SessionsPresenter.Count(int.Parse(note.Detail ?? "0", System.Globalization.CultureInfo.InvariantCulture), "line")} added.",
        MemoryPullNoteKind.Restored => $"[{Theme.Warn}]deleted here, then changed on {Machines(note)}; brought back with that change.[/]",
        MemoryPullNoteKind.IndexTooLong =>
            $"[{Theme.Warn}]{Markup.Escape(note.Detail ?? "")} lines; Claude Code loads only the first {MemoryIndex.LoadedLines} lines " +
            $"({MemoryIndex.LoadedBytes / 1024} KB), so trim it.[/]",
        MemoryPullNoteKind.DeletedHere => $"[{Theme.Muted}]deleted here; not brought back.[/]",
        MemoryPullNoteKind.DeletedEverywhere => $"[{Theme.Muted}]deleted on every machine; not written.[/]",
        MemoryPullNoteKind.DeletedElsewhere => $"[{Theme.Warn}]deleted on {Machines(note)}; kept here.[/]",
        MemoryPullNoteKind.MovedAway => $"[{Theme.Muted}]moved to {Markup.Escape(note.Detail ?? "another project")}; removed here, where it was unchanged.[/]",
        MemoryPullNoteKind.MovedKept =>
            $"[{Theme.Warn}]moved to {Markup.Escape(note.Detail ?? "another project")}, but changed here, so kept and no longer backed up. " +
            "Copy the changes over with `protostar memories edit`, then delete it.[/]",
        _ => $"[{Theme.Fail}]refused: its path or content failed a safety check; not written.[/]",
    };

    private static string Machines(MemoryPullNote note) => Markup.Escape(string.Join(", ", note.Machines));

    /// <summary>One muted line counting the worktree memory folders not sent because their checkout's memory is backed up from its main worktree's; <c>null</c> when none were.</summary>
    /// <remarks>Only <c>memories push</c> and <c>memories status</c> print it: nothing is lost, so <c>setup</c> and <c>sync</c> say nothing.</remarks>
    public static string? SharedLine(IReadOnlyList<SkippedMemoryFolder> skipped) =>
        skipped.Count(s => s.Shared) is var shared and > 0
            ? $"[{Theme.Muted}]Memory of {SessionsPresenter.Count(shared, "worktree")} is backed up from {(shared == 1 ? "its" : "their")} main worktree's folder.[/]"
            : null;

    /// <summary>One line per memory file or folder the push left out, and why, except worktree folders that lose nothing (<see cref="SkippedMemoryFolder.Shared"/>). Shared with the Memory step of <c>setup</c> and <c>sync</c>.</summary>
    public static IEnumerable<string> ProblemLines(MemoryPushResult result) =>
        ProblemLines(result.Folders.SelectMany(f => f.Oversized.Select(o => (f.Folder, o))), result.Skipped)
            .Concat(result.Folders.SelectMany(f => f.Erased.Select(path =>
                $"[{Theme.Warn}]Not backed up[/] {Markup.Escape(f.Folder)}/memory/{Markup.Escape(path)}: it was erased from the registry with every version, " +
                $"which refuses it. Remove it here, or start it afresh with {Markup.Escape(ShellWord.Inline($"protostar memories create {path}"))}.")));

    private static IEnumerable<string> ProblemLines(IEnumerable<(string Folder, OversizedMemoryFile File)> oversized, IReadOnlyList<SkippedMemoryFolder> skipped)
    {
        foreach (var (folder, file) in oversized)
        {
            yield return
                $"[{Theme.Warn}]Skipped[/] {Markup.Escape(folder)}/memory/{Markup.Escape(file.Path)}: {SessionsPresenter.Bytes(file.Size)}, " +
                $"over the {file.Limit / 1024} KiB limit for a memory file.";
        }

        foreach (var s in skipped.Where(s => !s.Shared))
            yield return $"[{Theme.Warn}]Skipped[/] memory folder {Markup.Escape(s.Folder)}: {Markup.Escape(s.Reason)}";
    }
}
