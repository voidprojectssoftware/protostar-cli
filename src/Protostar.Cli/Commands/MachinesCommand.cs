using System.ComponentModel;
using Protostar.Cli.Harness;
using Protostar.Cli.Machines;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar machines</c>: every machine that backed something up, and what the registry holds from each.</summary>
internal sealed class MachinesListCommand : AsyncCommand<MachinesListCommand.Settings>
{
    private readonly IMachineService _machines;
    private readonly IHarnessCatalog _catalog;

    public MachinesListCommand(IMachineService machines, IHarnessCatalog catalog)
    {
        _machines = machines;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--registry <URL>")]
        [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
        public string? Registry { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array of machines, each with its id and kind (computer, or mcp-client for a connected app), instead of a table.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        MachinesPresenter.Render(
            await Waiting.ForAsync($"Looking for machines on {Waiting.Registry(settings.Registry)}", () => _machines.ListAsync(settings.Registry, cancellation)),
            settings.Json, _catalog);
}

/// <summary><c>protostar machines rename NEW</c>: renames this machine, or another with <c>--machine</c>, in the registry.</summary>
internal sealed class MachinesRenameCommand : AsyncCommand<MachinesRenameCommand.Settings>
{
    private readonly IMachineService _machines;
    private readonly IHarnessCatalog _catalog;

    public MachinesRenameCommand(IMachineService machines, IHarnessCatalog catalog)
    {
        _machines = machines;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NEW>")]
        [Description("The machine's new name, as history, sessions, search and every table show it.")]
        public string Name { get; init; } = "";

        [CommandOption("--machine <ID>")]
        [Description("Rename another machine: its id, the start of it, or its name, as `protostar machines --json` gives them. Without it, this machine.")]
        public string? Machine { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
        public string? Registry { get; init; }

        public override ValidationResult Validate() => MachineName.Check(Name, "NEW") is { } problem ? ValidationResult.Error(problem) : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        MachinesPresenter.RenderRename(
            await Waiting.ForAsync($"Renaming on {Waiting.Registry(settings.Registry)}", () => _machines.RenameAsync(settings.Registry, settings.Name.Trim(), settings.Machine, cancellation)),
            _catalog);
}
