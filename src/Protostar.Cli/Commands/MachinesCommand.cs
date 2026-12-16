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
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array instead of a table.")]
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
        [Description("The machine's new name.")]
        public string Name { get; init; } = "";

        [CommandOption("--machine <ID>")]
        [Description("Another machine to rename, by name or id.")]
        public string? Machine { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of text.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() => MachineName.Check(Name, "NEW") is { } problem ? ValidationResult.Error(problem) : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var renamed = await Waiting.ForAsync($"Renaming on {Waiting.Registry(settings.Registry)}", () => _machines.RenameAsync(settings.Registry, settings.Name.Trim(), settings.Machine, cancellation));
        return settings.Json ? MachinesPresenter.RenderRenameJson(renamed, _catalog) : MachinesPresenter.RenderRename(renamed, _catalog);
    }
}
