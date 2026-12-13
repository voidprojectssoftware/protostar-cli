using System.ComponentModel;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Memory;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>Options shared by the <c>protostar memory</c> commands.</summary>
internal class MemorySettings : SessionsSettings
{
    [CommandOption("--harness-home <DIR>")]
    [Description("Override the harness config root (testing or a non-default location).")]
    public string? HarnessHome { get; init; }
}

/// <summary><c>protostar memory push</c>: backs up the agent memory on this machine.</summary>
internal sealed class MemoryPushCommand : AsyncCommand<MemoryPushCommand.Settings>
{
    private readonly IMemorySyncService _memory;
    private readonly IHarnessCatalog _catalog;

    public MemoryPushCommand(IMemorySyncService memory, IHarnessCatalog catalog)
    {
        _memory = memory;
        _catalog = catalog;
    }

    public sealed class Settings : MemorySettings;

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        using var ctrlC = new CtrlCCancellation(cancellation);
        var result = await Waiting.ForAsync($"Backing up memory to {Waiting.Registry(settings.Registry)}", () => _memory.PushAsync(new MemoryPushRequest(settings.Registry, settings.HarnessHome), ctrlC.Token));
        return MemoryPresenter.RenderPush(result, _catalog);
    }
}

/// <summary><c>protostar memory status</c>: which memory files on this machine are not backed up. Works offline.</summary>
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

/// <summary><c>protostar memory pull</c>: brings the registry's memory to the local checkouts of each project.</summary>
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

/// <summary><c>protostar memory list</c>: the memory files of every project, and which machines hold each at which version.</summary>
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
        [Description("Only this project: its id, text in its name (which may match several), or `.` for this folder's project.")]
        public string? Project { get; init; }

        [CommandOption("--local")]
        [Description("Only the files on this machine, without contacting the registry.")]
        public bool Local { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON record per file instead of a table, for agents and scripts.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new MemoryListRequest(settings.Registry, settings.HarnessHome, settings.Project, settings.Local, Environment.CurrentDirectory);
        return MemoryBrowsePresenter.RenderList(await Waiting.ForAsync($"Looking for memory on {Waiting.Registry(settings.Registry)}", () => _memory.ListAsync(request, cancellation)), request, _catalog, settings.Json);
    }
}

/// <summary><c>protostar memory show</c>: prints a memory file from the registry, with secrets redacted.</summary>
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
    public sealed class Settings : SessionsSettings
    {
        [CommandArgument(0, "<PATH>")]
        [Description("The file's path in the project's memory folder, as `protostar memory list` shows it.")]
        public string Path { get; init; } = "";

        [CommandOption("-p|--project <ID|NAME|.>")]
        [Description("The project: its id, text in its name, or `.` for this folder's project (the default). It need not be checked out here.")]
        public string Project { get; init; } = ".";

        [CommandOption("--version <N>")]
        [Description("Show version N instead of the current one.")]
        public int? Version { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of the text, for agents and scripts.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Path) ? ValidationResult.Error("Give a memory file's path. Run `protostar memory list` to see them.")
            : string.IsNullOrWhiteSpace(Project) ? ValidationResult.Error("--project needs an id, text in a name, or `.`.")
            : Version is < 1 ? ValidationResult.Error("--version must be 1 or more.")
            : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new MemoryReadRequest(settings.Registry, settings.Project, settings.Path, settings.Version, Environment.CurrentDirectory);
        return MemoryBrowsePresenter.RenderShow(await Waiting.ForAsync($"Reading the memory file from {Waiting.Registry(settings.Registry)}", () => _reader.ReadAsync(request, cancellation)), request, _catalog, settings.Json);
    }
}

/// <summary>Options shared by <c>protostar memory create</c> and <c>memory edit</c>.</summary>
internal class MemoryChangeSettings : MemorySettings
{
    [CommandArgument(0, "<PATH>")]
    [Description("The file's path in the project's memory folder, as `protostar memory list` shows it.")]
    public string Path { get; init; } = "";

    [CommandOption("-p|--project <ID|NAME|.>")]
    [Description("The project: its id, text in its name, or `.` for this folder's project (the default). It need not be checked out here.")]
    public string Project { get; init; } = ".";

    [CommandOption("--from <FILE>")]
    [Description("Take the new content from this file, or from standard input with `-`, instead of opening an editor.")]
    public string? From { get; init; }

    public override ValidationResult Validate() =>
        string.IsNullOrWhiteSpace(Path) ? ValidationResult.Error("Give a memory file's path, such as notes.md.")
        : string.IsNullOrWhiteSpace(Project) ? ValidationResult.Error("--project needs an id, text in a name, or `.`.")
        : ValidationResult.Success();
}

/// <summary>Runs <c>memory create</c> and <c>memory edit</c>: the content from <c>--from</c> or the editor, then the change.</summary>
internal abstract class MemoryChangeCommand : AsyncCommand<MemoryChangeSettings>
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

    protected override async Task<int> ExecuteAsync(CommandContext context, MemoryChangeSettings settings, CancellationToken cancellation)
    {
        byte[]? from = null;
        if (settings.From is { } source)
        {
            try
            {
                from = source == "-" ? await ReadStandardInputAsync(cancellation) : await File.ReadAllBytesAsync(source, cancellation);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return MemoryChangePresenter.FromUnreadable(source, ex.Message);
            }
        }
        else if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            return MemoryChangePresenter.NoTerminal();
        }

        var request = new MemoryChangeRequest(settings.Registry, settings.HarnessHome, settings.Project, settings.Path, Create, Environment.CurrentDirectory)
        {
            From = from,
            Editor = _editor,
        };
        using var ctrlC = new CtrlCCancellation(cancellation);
        var result = await Waiting.ForAsync(
            $"{(Create ? "Creating" : "Editing")} {settings.Path} on {Waiting.Registry(settings.Registry)}", () => _memory.ChangeAsync(request, ctrlC.Token));
        return MemoryChangePresenter.Render(result, Create, _catalog);
    }

    private static async Task<byte[]> ReadStandardInputAsync(CancellationToken cancellation)
    {
        using var buffer = new MemoryStream();
        await Console.OpenStandardInput().CopyToAsync(buffer, cancellation);
        return buffer.ToArray();
    }
}

/// <summary><c>protostar memory create</c>: starts a memory file in the registry, from an empty note.</summary>
internal sealed class MemoryCreateCommand : MemoryChangeCommand
{
    public MemoryCreateCommand(IMemorySyncService memory, ITextEditor editor, IHarnessCatalog catalog)
        : base(memory, editor, catalog)
    {
    }

    protected override bool Create => true;
}

/// <summary><c>protostar memory edit</c>: changes the registry's version of a memory file in an editor.</summary>
internal sealed class MemoryEditCommand : MemoryChangeCommand
{
    public MemoryEditCommand(IMemorySyncService memory, ITextEditor editor, IHarnessCatalog catalog)
        : base(memory, editor, catalog)
    {
    }

    protected override bool Create => false;
}
