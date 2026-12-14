using System.ComponentModel;
using Protostar.Cli.Harness;
using Protostar.Cli.Machines;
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
        [Description("Print one JSON array of machines, each with its id, instead of a table.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        MachinesPresenter.Render(
            await Waiting.ForAsync($"Looking for machines on {Waiting.Registry(settings.Registry)}", () => _machines.ListAsync(settings.Registry, cancellation)),
            settings.Json, _catalog);
}
