using System.Globalization;
using System.Text;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Memory;

/// <summary>The console face of <c>memories list</c> and <c>memories show</c>, as text or as <see cref="MemoryJson"/> records.</summary>
internal static class MemoryBrowsePresenter
{
    /// <summary>Renders the listing and returns the exit code: 0, or 1 when the registry could not be asked.</summary>
    /// <remarks>This machine's files are listed either way, followed by why the rest are missing, as <c>sessions list</c> does.</remarks>
    /// <param name="ids"><c>--ids</c>: add each file's registry id. <c>--json</c> always has them.</param>
    public static int RenderList(MemoryListResult result, MemoryListRequest request, IHarnessCatalog catalog, bool json, bool ids = false)
    {
        // The registry's project lookup refused --project (project-lookup): its candidates, as memories show gives them.
        if (result.Refused is { } refused)
        {
            return refused == NameLookupOutcome.Ambiguous
                ? ShowError(MemoryJson.AmbiguousProject, $"'{request.Project}' matches more than one project. Give its name or id.", result.Candidates, json)
                : ShowError(SessionsJson.NotFound, $"No project matches '{request.Project}'. Run `protostar projects list` to see your projects.", result.Candidates, json);
        }

        var failure = SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog);
        if (json)
        {
            // An unusable --registry lists nothing at all: even this machine's files are known per registry.
            if (result.Failure == SessionSyncFailure.InvalidRegistry)
                return SessionsJson.Error(SessionsJson.InvalidRegistry, failure!);
            var records = result.Projects.SelectMany(p => p.Files.Select(f => MemoryJson.FileRecord(p, f))).Concat(result.Skipped.Select(MemoryJson.SkippedRecord));
            if (failure is not null)
                return SessionsJson.FailedList(SessionsJson.Code(result.Failure)!, failure, records);
            SessionsJson.WriteArray(records);
            return 0;
        }

        if (result.FolderProject is { } folder)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]In {Markup.Escape(folder)}, this folder's project.[/]");

        if (result.Projects.Count > 0)
        {
            Table(result.Projects, ids).Write();
            if (result.Projects.Any(p => p.Files.Any(f => f.Copies.Count > 1)))
                Theme.Line($"[{Theme.Muted}]{Markup.Escape(ShellWord.Inline($"protostar memories list --json"))} lists each machine's copy.[/]");
        }

        foreach (var skipped in result.Skipped.Where(s => !s.Shared))
            AnsiConsole.MarkupLine($"[{Theme.Warn}]Skipped[/] memory folder {Markup.Escape(skipped.Folder)}: {Markup.Escape(skipped.Reason)}");

        if (failure is not null)
        {
            AnsiConsole.MarkupLine(
                $"[{Theme.Fail}]{Markup.Escape(failure)}[/]" +
                (result.Failure == SessionSyncFailure.InvalidRegistry ? ""
                    : result.Projects.Count > 0 ? $" [{Theme.Muted}]Showing only the memory files on this machine.[/]"
                    : $" [{Theme.Muted}]No memory files on this machine to show.[/]"));
            return 1;
        }

        if (result.Projects.Count == 0)
        {
            AnsiConsole.MarkupLine(
                request.Project is { } project ? $"[{Theme.Muted}]No memory matches --project {Markup.Escape(project)}. Leave it out to see every project.[/]"
                : request.LocalOnly ? $"[{Theme.Muted}]No agent memory found on this machine.[/]"
                : $"[{Theme.Muted}]No memory backed up yet. Run `protostar memories push`.[/]");
        }
        return 0;
    }

    /// <summary>Writes the file <paramref name="request"/> asked for, or why there is none, and returns the exit code.</summary>
    public static int RenderShow(MemoryReadResult result, MemoryReadRequest request, IHarnessCatalog catalog, bool json) => result.Outcome switch
    {
        MemoryReadOutcome.Found => ShowFile(result.Content!, result.Content!.Files.Single(), json),
        MemoryReadOutcome.NotFound => ShowError(
            SessionsJson.NotFound, $"{result.Detail} Run `protostar memories list` to see your projects and their files.", result.Candidates, json),
        MemoryReadOutcome.Ambiguous => ShowError(
            MemoryJson.AmbiguousProject, $"'{request.Project}' matches more than one project with memory. Give its name or id.", result.Candidates, json),
        _ => ShowError(
            SessionsJson.Code(result.Failure)!, SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog)!, [], json),
    };

    // One row per file. Its copies are counted when there are several, with this machine's state when it needs saying;
    // --json lists each copy. A file is dated by when its newest version was written, never by a pull.
    private static CliTable Table(IReadOnlyList<MemoryListedProject> projects, bool ids)
    {
        var table = new CliTable()
            .Column("Project", CellFit.Path, min: 10)
            .Column("File");
        if (ids)
            table.Column("Id", drop: 1);
        table.Column("Versions", drop: 2, right: true)
            .Column("Written", drop: 3)
            .Column("Copies", CellFit.Text, min: 20);
        foreach (var project in projects)
        {
            foreach (var (index, file) in project.Files.Index())
            {
                var cells = new List<CliCell>
                {
                    // Named once on a terminal, where the rows below are read together; a script wants it on each.
                    index == 0 || Console.IsOutputRedirected ? Markup.Escape(project.Name) : "",
                    Markup.Escape(file.Path) + (file.Erased ? $" [{Theme.Warn}]erased from the registry[/]" : file.DeletedAt is not null ? $" [{Theme.Warn}]deleted from the registry[/]" : ""),
                };
                if (ids)
                    cells.Add(file.Id is { } id ? $"[{Theme.Muted}]{MemoryFileId.Short(id)}[/]" : "");
                cells.Add(file.Versions?.ToString(CultureInfo.InvariantCulture) ?? "-");
                cells.Add(file.WrittenAt is { } written ? written.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : $"[{Theme.Muted}]-[/]");
                cells.Add(Copies(file.Copies, table));
                table.AddRow([.. cells]);
            }
        }
        return table;
    }

    /// <summary>A file's copies in one line: the copy itself when there is one, otherwise how many machines hold it.</summary>
    /// <remarks>This machine's copy is named when its state needs the user, such as changed and not backed up.</remarks>
    /// <param name="copies">The file's copies.</param>
    /// <param name="table">The table it goes in, which says what an unregistered machine is under it; <c>null</c> to say nothing.</param>
    internal static string Copies(IReadOnlyList<MemoryCopy> copies, CliTable? table = null)
    {
        if (copies.Count == 1)
        {
            var copy = Describe(copies[0], copies);
            return table is not null && copies[0].MachineName is null ? copy + table.Note(Machines.MachineLabels.UnregisteredNote) : copy;
        }
        var live = copies.Where(c => c.DeletedAt is null).ToList();
        var machines = live.Select(c => c.MachineId).Distinct().Count();
        var text = machines == 0 ? $"[{Theme.Muted}]deleted on every machine[/]" : SessionsPresenter.Count(machines, "machine");
        if (live.FirstOrDefault(c => c.ThisMachine) is { } here)
            text += $" [{Theme.Muted}](this one {(here.Version is { } v ? $"v{v}" : "new")})[/]" + State(here.State);
        return text;
    }

    // "laptop v2", with the checkout named when the machine has more than one copy of the file.
    private static string Describe(MemoryCopy copy, IReadOnlyList<MemoryCopy> all)
    {
        var name = copy.MachineName ?? Machines.MachineLabels.Unregistered(copy.MachineId);
        // Other machines that share a name are told apart by the start of their id.
        if (copy is { MachineName: not null, ThisMachine: false } && all.Any(c => c.MachineName == copy.MachineName && c.MachineId != copy.MachineId))
            name += $" ({SessionsPresenter.Short(copy.MachineId.ToString())})";
        var text = Markup.Escape(name) + (copy.ThisMachine ? $" [{Theme.Muted}](this machine)[/]" : "") + (copy.Version is { } v ? $" v{v}" : "");
        if (all.Count(c => c.MachineId == copy.MachineId) > 1)
            text += $" [{Theme.Muted}]{Markup.Escape(CliTable.FromHome(copy.Folder))}[/]";
        if (copy.DeletedAt is not null)
            return text + $" [{Theme.Muted}]deleted there[/]";
        return text + State(copy.State);
    }

    private static string State(MemoryLocalState? state) => state switch
    {
        MemoryLocalState.New => $" [{Theme.Warn}]not backed up[/]",
        MemoryLocalState.Changed => $" [{Theme.Warn}]changed since, not backed up[/]",
        MemoryLocalState.DeletedHere => $" [{Theme.Warn}]deleted here, not recorded yet[/]",
        MemoryLocalState.TooLarge => $" [{Theme.Warn}]too large to back up[/]",
        MemoryLocalState.ConflictCopy => $" [{Theme.Warn}]conflict copy from a pull[/]",
        MemoryLocalState.MovedAway => $" [{Theme.Warn}]moved to another project; changed here, not backed up[/]",
        MemoryLocalState.Missing => $" [{Theme.Fail}]missing from the registry[/]",
        _ => "",
    };

    private static int ShowFile(RemoteMemoryContent project, RemoteMemoryFile file, bool json)
    {
        if (json)
        {
            SessionsJson.WriteObject(MemoryJson.ShowRecord(project, file));
            return 0;
        }

        var writer = ConversationWriter.ForConsole();
        writer.Line(new Span(file.Path, "bold"));
        writer.Line(new Span(
            $"{project.ProjectName} · v{file.Version}{(file.Current ? "" : ", not the current version")}" +
            $" · from {From(file)}{(file.WrittenAt is { } written ? $" · written {written.ToLocalTime():yyyy-MM-dd HH:mm}" : "")}" +
            (file.DeletedEverywhere ? " · deleted on every machine" : "") +
            (file.Id is { } id ? $" · id {MemoryFileId.Short(id)}" : ""), Theme.Muted));
        if (Machines.MachineLabels.NamesUnregistered(From(file)))
            writer.Line(new Span(Machines.MachineLabels.UnregisteredNote, Theme.Muted));
        writer.Line();
        foreach (var line in Encoding.UTF8.GetString(file.Content).TrimEnd('\n').Split('\n'))
            writer.Line(new Span(line.TrimEnd('\r')));
        writer.Flush();
        return 0;
    }

    // The machine as it was when the version was sent, with its system; the machine's name now from a registry from before that.
    private static string From(RemoteMemoryFile file) =>
        file.Provenance is { MachineName: not null } or { System: not null } ? RegistryProvenance.Compact(file.Provenance)!
        : file.MachineName ?? "a machine no longer registered";

    private static int ShowError(string code, string message, IReadOnlyList<RemoteMemoryProject> projects, bool json)
    {
        if (json)
            return SessionsJson.Error(code, message, extra: projects.Count > 0 ? MemoryJson.Projects(projects) : null);

        AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
        foreach (var p in projects)
            AnsiConsole.MarkupLine($"  {p.ProjectId}  {Markup.Escape(p.ProjectName)}" + (p.ProjectOrigin is { Length: > 0 } origin && origin != p.ProjectName ? $"  [{Theme.Muted}]{Markup.Escape(origin)}[/]" : ""));
        return 1;
    }
}
