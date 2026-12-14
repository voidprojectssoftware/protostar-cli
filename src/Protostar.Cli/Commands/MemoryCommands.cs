using System.ComponentModel;
using Protostar.Cli.Capture;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Memory;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>Options shared by the <c>protostar memories</c> commands.</summary>
internal class MemorySettings : SessionsSettings
{
    [CommandOption("--harness-home <DIR>")]
    [Description("Override the harness config root (testing or a non-default location).")]
    public string? HarnessHome { get; init; }
}

/// <summary><c>protostar memories push</c>: backs up the agent memory on this machine.</summary>
internal sealed class MemoryPushCommand : AsyncCommand<MemoryPushCommand.Settings>
{
    private readonly IMemorySyncService _memory;
    private readonly IHarnessCatalog _catalog;

    public MemoryPushCommand(IMemorySyncService memory, IHarnessCatalog catalog)
    {
        _memory = memory;
        _catalog = catalog;
    }

    public sealed class Settings : MemorySettings
    {
        [CommandOption("--json")]
        [Description("Print one JSON array, a record per memory folder and what the push did with it, instead of the table. See docs/reference/json-output.md.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        using var ctrlC = new CtrlCCancellation(cancellation);
        var result = await Waiting.ForAsync($"Backing up memory to {Waiting.Registry(settings.Registry)}", () => _memory.PushAsync(new MemoryPushRequest(settings.Registry, settings.HarnessHome), ctrlC.Token));
        CapturePresenter.RecordSettled(result, CaptureRecords.Append);
        return MemoryPresenter.RenderPush(result, _catalog, settings.Json);
    }
}

/// <summary><c>protostar memories status</c>: which memory files on this machine are not backed up. Works offline.</summary>
internal sealed class MemoryStatusCommand : Command<MemoryStatusCommand.Settings>
{
    private readonly IMemorySyncService _memory;
    private readonly IHarnessCatalog _catalog;

    public MemoryStatusCommand(IMemorySyncService memory, IHarnessCatalog catalog)
    {
        _memory = memory;
        _catalog = catalog;
    }

    public sealed class Settings : MemorySettings;

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellation) =>
        MemoryPresenter.RenderStatus(_memory.Status(settings.Registry, settings.HarnessHome), _catalog);
}

/// <summary><c>protostar memories pull</c>: brings the registry's memory to the local checkouts of each project.</summary>
internal sealed class MemoryPullCommand : AsyncCommand<MemoryPullCommand.Settings>
{
    private readonly IMemorySyncService _memory;
    private readonly IHarnessCatalog _catalog;

    public MemoryPullCommand(IMemorySyncService memory, IHarnessCatalog catalog)
    {
        _memory = memory;
        _catalog = catalog;
    }

    public sealed class Settings : MemorySettings
    {
        [CommandOption("--scan <DIR>")]
        [Description("Also look for checkouts in this folder and its direct subfolders (repeatable). Without it, only folders your harness has opened are found.")]
        public string[] Scan { get; init; } = [];
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        using var ctrlC = new CtrlCCancellation(cancellation);
        var result = await Waiting.ForAsync($"Pulling memory from {Waiting.Registry(settings.Registry)}", () => _memory.PullAsync(new MemoryPullRequest(settings.Registry, settings.HarnessHome, settings.Scan), ctrlC.Token));
        return MemoryPresenter.RenderPull(result, _catalog);
    }
}

/// <summary><c>protostar memories list</c>: the memory files of every project, and which machines hold each at which version.</summary>
internal sealed class MemoryListCommand : AsyncCommand<MemoryListCommand.Settings>
{
    private readonly IMemorySyncService _memory;
    private readonly IHarnessCatalog _catalog;

    public MemoryListCommand(IMemorySyncService memory, IHarnessCatalog catalog)
    {
        _memory = memory;
        _catalog = catalog;
    }

    public sealed class Settings : MemorySettings
    {
        [CommandOption("-p|--project <ID|NAME|.>")]
        [Description("Only this project: its name or id, text in its name or origin (which may match several), or `.` for this folder's project.")]
        public string? Project { get; init; }

        [CommandOption("--local")]
        [Description("Only the files on this machine, without contacting the registry.")]
        public bool Local { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array, a record per file, instead of a table, for agents and scripts.")]
        public bool Json { get; init; }

        [CommandOption("--ids")]
        [Description("Add each file's registry id, which `protostar memories show --id` takes. `--json` always has them.")]
        public bool Ids { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new MemoryListRequest(settings.Registry, settings.HarnessHome, settings.Project, settings.Local, Environment.CurrentDirectory);
        return MemoryBrowsePresenter.RenderList(await Waiting.ForAsync($"Looking for memory on {Waiting.Registry(settings.Registry)}", () => _memory.ListAsync(request, cancellation)), request, _catalog, settings.Json, settings.Ids);
    }
}

/// <summary><c>protostar memories show</c>: prints a memory file from the registry, with secrets redacted.</summary>
internal sealed class MemoryShowCommand : AsyncCommand<MemoryShowCommand.Settings>
{
    private readonly IMemoryReader _reader;
    private readonly IHarnessCatalog _catalog;

    public MemoryShowCommand(IMemoryReader reader, IHarnessCatalog catalog)
    {
        _reader = reader;
        _catalog = catalog;
    }

    // Not MemorySettings: show reads only the registry, so it has no use for a harness home.
    public sealed class Settings : SessionsSettings, IMemoryFileNamed
    {
        [CommandArgument(0, "[PATH]")]
        [Description("The file's path in the project's memory folder, as `protostar memories list` shows it. Not given with --id.")]
        public string Path { get; init; } = "";

        [CommandOption("-p|--project <ID|NAME|.>")]
        [Description("The project: its name or id, text in its name or origin, or `.` for this folder's project (the default). It need not be checked out here.")]
        public string? Project { get; init; }

        [CommandOption("--id <ID>")]
        [Description(MemoryFileNamed.IdDescription)]
        public string? Id { get; init; }

        [CommandOption("--version <N>")]
        [Description("Show version N instead of the current one.")]
        public int? Version { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of the text, for agents and scripts.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            Version is < 1 ? ValidationResult.Error("--version must be 1 or more.") : MemoryFileNamed.Validate(this);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new MemoryReadRequest(
            settings.Registry, settings.Project ?? ".", settings.Path, settings.Version, Environment.CurrentDirectory, MemoryFileNamed.ParsedId(settings));
        return MemoryBrowsePresenter.RenderShow(await Waiting.ForAsync($"Reading the memory file from {Waiting.Registry(settings.Registry)}", () => _reader.ReadAsync(request, cancellation)), request, _catalog, settings.Json);
    }
}

/// <summary>A memory command's way of naming one file: a path in a project, or the file's id (registry ADR 0009).</summary>
internal interface IMemoryFileNamed
{
    string Path { get; }

    /// <summary>The <c>--project</c> given; <c>null</c> when left out, which means <c>.</c> for a path.</summary>
    string? Project { get; }

    /// <summary>The <c>--id</c> given, as typed; <c>null</c> when left out.</summary>
    string? Id { get; }
}

/// <summary>The rules for <see cref="IMemoryFileNamed"/>: a path, or an id with neither a path nor a project.</summary>
internal static class MemoryFileNamed
{
    public const string IdDescription =
        "The file's id, as `protostar memories list` and `memories show` print it, instead of its path and project. It finds the file wherever it is filed now.";

    public static ValidationResult Validate(IMemoryFileNamed named) =>
        named.Id is { } id
            ? !Guid.TryParse(id, out _) ? ValidationResult.Error($"--id needs a memory file's full id, such as {Guid.Empty}; `protostar memories list` prints them.")
            : !string.IsNullOrWhiteSpace(named.Path) || named.Project is not null ? ValidationResult.Error("--id names the file on its own: give it without a path or --project.")
            : ValidationResult.Success()
        : string.IsNullOrWhiteSpace(named.Path) ? ValidationResult.Error("Give a memory file's path, or its --id. Run `protostar memories list` to see them.")
        : named.Project is not null && string.IsNullOrWhiteSpace(named.Project) ? ValidationResult.Error("--project needs a name or id, text in a name, or `.`.")
        : ValidationResult.Success();

    /// <summary>The id given, already validated; <c>null</c> when the file is named by its path.</summary>
    public static Guid? ParsedId(IMemoryFileNamed named) => named.Id is { } id ? Guid.Parse(id) : null;
}

/// <summary>Options shared by <c>protostar memories create</c> and <c>memories edit</c>.</summary>
internal abstract class MemoryChangeSettings : MemorySettings
{
    [CommandOption("-p|--project <ID|NAME|.>")]
    [Description("The project: its name or id, text in its name or origin, or `.` for this folder's project (the default). It need not be checked out here.")]
    public string? Project { get; init; }

    [CommandOption("--from <FILE>")]
    [Description($"Take the new content from this file, or from standard input with `{Draft.FromStandardInput}`, instead of opening an editor.")]
    public string? From { get; init; }

    /// <summary>The file's path; for an edit by <see cref="FileId"/>, empty until the registry says.</summary>
    public abstract string FilePath { get; }

    /// <summary>The file's id, for an edit that names it so.</summary>
    public abstract Guid? FileId { get; }
}

/// <summary>Options of <c>protostar memories create</c>.</summary>
internal sealed class MemoryCreateSettings : MemoryChangeSettings
{
    [CommandArgument(0, "<PATH>")]
    [Description("The file's path in the project's memory folder, such as notes/deploy.md.")]
    public string Path { get; init; } = "";

    public override string FilePath => Path;

    public override Guid? FileId => null;

    public override ValidationResult Validate() =>
        string.IsNullOrWhiteSpace(Path) ? ValidationResult.Error("Give a memory file's path, such as notes.md.")
        : Project is not null && string.IsNullOrWhiteSpace(Project) ? ValidationResult.Error("--project needs a name or id, text in a name, or `.`.")
        : ValidationResult.Success();
}

/// <summary>Options of <c>protostar memories edit</c>.</summary>
internal sealed class MemoryEditSettings : MemoryChangeSettings, IMemoryFileNamed
{
    [CommandArgument(0, "[PATH]")]
    [Description("The file's path in the project's memory folder, as `protostar memories list` shows it. Not given with --id.")]
    public string Path { get; init; } = "";

    [CommandOption("--id <ID>")]
    [Description(MemoryFileNamed.IdDescription)]
    public string? Id { get; init; }

    public override string FilePath => Path;

    public override Guid? FileId => MemoryFileNamed.ParsedId(this);

    public override ValidationResult Validate() => MemoryFileNamed.Validate(this);
}

/// <summary>Runs <c>memories create</c> and <c>memories edit</c>: the content from <c>--from</c> or the editor, then the change.</summary>
internal abstract class MemoryChangeCommand<TSettings> : AsyncCommand<TSettings>
    where TSettings : MemoryChangeSettings
{
    private readonly IMemorySyncService _memory;
    private readonly ITextEditor _editor;
    private readonly IHarnessCatalog _catalog;

    protected MemoryChangeCommand(IMemorySyncService memory, ITextEditor editor, IHarnessCatalog catalog)
    {
        _memory = memory;
        _editor = editor;
        _catalog = catalog;
    }

    protected abstract bool Create { get; }

    protected override async Task<int> ExecuteAsync(CommandContext context, TSettings settings, CancellationToken cancellation)
    {
        // Read first, so a --from that cannot be read costs no request.
        byte[]? from = null;
        if (settings.From is { } source)
        {
            (from, var unreadable) = Draft.ReadFrom(source);
            if (from is null)
                return MemoryChangePresenter.RenderEditorProblem(unreadable!, null);
        }

        var request = new MemoryChangeRequest(
            settings.Registry, settings.HarnessHome, settings.Project ?? ".", settings.FilePath, Create, Environment.CurrentDirectory, settings.FileId);
        var named = settings.FileId is { } id ? $"memory file {id}" : settings.FilePath;
        using var ctrlC = new CtrlCCancellation(cancellation);
        var start = await Waiting.ForAsync(
            Create ? $"Checking {named} on {Waiting.Registry(settings.Registry)}" : $"Downloading {named} from {Waiting.Registry(settings.Registry)}",
            () => _memory.StartChangeAsync(request, ctrlC.Token));
        if (start.Stopped is { } stopped)
            return MemoryChangePresenter.Render(stopped, Create, _catalog);

        // The editor shares the terminal, so it runs between the two waits, never under one.
        var draft = start.Draft!;
        if (from is not null)
            File.WriteAllBytes(draft.Path, from);
        else if (_editor.Edit(draft.Path) is { } problem)
            return MemoryChangePresenter.RenderEditorProblem(problem, Draft.KeepIfChanged(draft.Path, draft.Original));

        var result = await Waiting.ForAsync(
            $"Saving {draft.Request.Path} to {Waiting.Registry(settings.Registry)}", () => _memory.FinishChangeAsync(draft, ctrlC.Token));
        return MemoryChangePresenter.Render(result, Create, _catalog);
    }
}

/// <summary><c>protostar memories create</c>: starts a memory file in the registry, from the registry's template for a new note.</summary>
internal sealed class MemoryCreateCommand : MemoryChangeCommand<MemoryCreateSettings>
{
    public MemoryCreateCommand(IMemorySyncService memory, ITextEditor editor, IHarnessCatalog catalog)
        : base(memory, editor, catalog)
    {
    }

    protected override bool Create => true;
}

/// <summary><c>protostar memories delete</c>: deletes a memory file from the registry for every machine, keeping or erasing its versions.</summary>
internal sealed class MemoryDeleteCommand : AsyncCommand<MemoryDeleteCommand.Settings>
{
    private readonly IMemorySyncService _memory;
    private readonly IHarnessCatalog _catalog;

    public MemoryDeleteCommand(IMemorySyncService memory, IHarnessCatalog catalog)
    {
        _memory = memory;
        _catalog = catalog;
    }

    public sealed class Settings : MemorySettings, IMemoryFileNamed
    {
        [CommandArgument(0, "[PATH]")]
        [Description("The file's path in the project's memory folder, as `protostar memories list` shows it. Not given with --id.")]
        public string Path { get; init; } = "";

        [CommandOption("-p|--project <ID|NAME|.>")]
        [Description("The project: its name or id, text in its name or origin, or `.` for this folder's project (the default). It need not be checked out here.")]
        public string? Project { get; init; }

        [CommandOption("--id <ID>")]
        [Description(MemoryFileNamed.IdDescription)]
        public string? Id { get; init; }

        [CommandOption("--all-versions")]
        [Description("Erase every version for good, as for a secret written into the note. Without it the versions are kept and can still be read.")]
        public bool AllVersions { get; init; }

        [CommandOption("-y|--yes")]
        [Description("Delete without asking. Needed when input is not a terminal.")]
        public bool Yes { get; init; }

        [CommandOption("--json")]
        [Description("Print how the delete ended as JSON, for agents and scripts. Needs --yes, as nothing is asked.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            Json && !Yes ? ValidationResult.Error("--json needs --yes: nothing is asked, and a delete cannot be undone.") : MemoryFileNamed.Validate(this);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var id = MemoryFileNamed.ParsedId(settings);
        var request = new MemoryDeleteRequest(
            settings.Registry, settings.HarnessHome, settings.Project ?? ".", settings.Path, settings.AllVersions, Environment.CurrentDirectory, id);
        using var ctrlC = new CtrlCCancellation(cancellation);
        var named = id is null ? settings.Path : $"memory file {id}";
        var found = await Waiting.ForAsync($"Looking for {named} on {Waiting.Registry(settings.Registry)}", () => _memory.FindDeleteAsync(request, ctrlC.Token));
        if (found.Stopped is { } stopped)
            return MemoryDeletePresenter.Render(stopped, _catalog, settings.Json);
        if (!settings.Json && MemoryDeletePresenter.Confirm(found.Target!, settings.Yes, !Terminal.CanAsk) is { } declined)
            return declined;
        return MemoryDeletePresenter.Render(
            await Waiting.ForAsync($"Deleting {found.Target!.Request.Path} from {Waiting.Registry(settings.Registry)}", () => _memory.DeleteAsync(found.Target!, ctrlC.Token)),
            _catalog, settings.Json);
    }
}

/// <summary><c>protostar memories edit</c>: changes the registry's version of a memory file in an editor.</summary>
internal sealed class MemoryEditCommand : MemoryChangeCommand<MemoryEditSettings>
{
    public MemoryEditCommand(IMemorySyncService memory, ITextEditor editor, IHarnessCatalog catalog)
        : base(memory, editor, catalog)
    {
    }

    protected override bool Create => false;
}

/// <summary><c>protostar memories move</c>: moves one memory file, by id, to another project (registry#161).</summary>
internal sealed class MemoryMoveCommand : AsyncCommand<MemoryMoveCommand.Settings>
{
    private readonly IMemorySyncService _memory;
    private readonly IHarnessCatalog _catalog;

    public MemoryMoveCommand(IMemorySyncService memory, IHarnessCatalog catalog)
    {
        _memory = memory;
        _catalog = catalog;
    }

    public sealed class Settings : MemorySettings
    {
        [CommandArgument(0, "<ID>")]
        [Description("The file's id, as `protostar memories list` shows it.")]
        public string Id { get; init; } = "";

        [CommandOption("--to <NAME|ID>")]
        [Description("The project to move it to: its name or id, as `protostar projects list` shows them.")]
        public string? To { get; init; }

        [CommandOption("--path <PATH>")]
        [Description("A new path for it in that project's memory folder, for example protostar-ports.md. It keeps its path without it.")]
        public string? Path { get; init; }

        [CommandOption("--merge")]
        [Description("When the project already has a file at the path, merge this one into it, keeping every version of both, instead of stopping.")]
        public bool Merge { get; init; }

        public override ValidationResult Validate()
        {
            if (!Guid.TryParse(Id, out _))
                return ValidationResult.Error("Name the file by its id, as `protostar memories list` shows it.");
            return string.IsNullOrWhiteSpace(To) ? ValidationResult.Error("--to is required: the project to move the file to.") : base.Validate();
        }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new MemoryMoveRequest(settings.Registry, Guid.Parse(settings.Id), settings.To!.Trim(), settings.Path, settings.Merge);
        using var ctrlC = new CtrlCCancellation(cancellation);
        return MemoryMovePresenter.Render(
            await Waiting.ForAsync($"Moving memory file {request.Id} on {Waiting.Registry(settings.Registry)}", () => _memory.MoveAsync(request, ctrlC.Token)),
            _catalog);
    }
}
