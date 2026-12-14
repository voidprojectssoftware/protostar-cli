using System.ComponentModel;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>The option every <c>protostar clusters</c> command takes.</summary>
internal class ClusterSettings : CommandSettings
{
    [CommandOption("--registry <URL>")]
    [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
    public string? Registry { get; init; }
}

/// <summary>Settings of a command about one cluster.</summary>
internal class NamedClusterSettings : ClusterSettings
{
    [CommandArgument(0, "<NAME>")]
    [Description("The cluster's name.")]
    public string Name { get; init; } = "";
}

/// <summary><c>protostar clusters list</c>: every cluster and how much it holds.</summary>
internal sealed class ClusterListCommand : AsyncCommand<ClusterListCommand.Settings>
{
    private readonly IClusterService _clusters;
    private readonly IHarnessCatalog _catalog;

    public ClusterListCommand(IClusterService clusters, IHarnessCatalog catalog) => (_clusters, _catalog) = (clusters, catalog);

    public sealed class Settings : ClusterSettings
    {
        [CommandOption("--json")]
        [Description("Print one JSON array, a record per cluster with its members, instead of a table.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ClusterPresenter.RenderList(await Waiting.ForAsync($"Looking for clusters on {Waiting.Registry(settings.Registry)}", () => _clusters.ListAsync(settings.Registry, cancellation)), settings.Json, _catalog);
}

/// <summary><c>protostar clusters show NAME</c>: a cluster's members under their current names.</summary>
internal sealed class ClusterShowCommand : AsyncCommand<ClusterShowCommand.Settings>
{
    private readonly IClusterService _clusters;
    private readonly IHarnessCatalog _catalog;

    public ClusterShowCommand(IClusterService clusters, IHarnessCatalog catalog) => (_clusters, _catalog) = (clusters, catalog);

    public sealed class Settings : NamedClusterSettings
    {
        [CommandOption("--json")]
        [Description("Print a JSON object, with each member's id and name, instead of a table.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ClusterPresenter.RenderShow(await Waiting.ForAsync($"Looking for the cluster on {Waiting.Registry(settings.Registry)}", () => _clusters.ShowAsync(settings.Registry, settings.Name, cancellation)), settings.Json, _catalog);
}

/// <summary><c>protostar clusters create NAME</c>: an empty cluster.</summary>
internal sealed class ClusterCreateCommand : AsyncCommand<ClusterCreateCommand.Settings>
{
    private readonly IClusterService _clusters;
    private readonly IHarnessCatalog _catalog;

    public ClusterCreateCommand(IClusterService clusters, IHarnessCatalog catalog) => (_clusters, _catalog) = (clusters, catalog);

    public sealed class Settings : ClusterSettings
    {
        [CommandArgument(0, "<NAME>")]
        [Description("What to call it: up to 64 letters, digits, '.', '_' and '-', starting with a letter or digit. Not 'all'.")]
        public string Name { get; init; } = "";
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ClusterPresenter.RenderCreated(await Waiting.ForAsync($"Creating the cluster on {Waiting.Registry(settings.Registry)}", () => _clusters.CreateAsync(settings.Registry, settings.Name, cancellation)), _catalog);
}

/// <summary><c>protostar clusters rename OLD NEW</c>: the members stay.</summary>
internal sealed class ClusterRenameCommand : AsyncCommand<ClusterRenameCommand.Settings>
{
    private readonly IClusterService _clusters;
    private readonly IHarnessCatalog _catalog;

    public ClusterRenameCommand(IClusterService clusters, IHarnessCatalog catalog) => (_clusters, _catalog) = (clusters, catalog);

    public sealed class Settings : ClusterSettings
    {
        [CommandArgument(0, "<OLD>")]
        [Description("The cluster's current name.")]
        public string OldName { get; init; } = "";

        [CommandArgument(1, "<NEW>")]
        [Description("The name it takes.")]
        public string NewName { get; init; } = "";
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ClusterPresenter.RenderRenamed(settings.OldName, await Waiting.ForAsync($"Renaming the cluster on {Waiting.Registry(settings.Registry)}", () => _clusters.RenameAsync(settings.Registry, settings.OldName, settings.NewName, cancellation)), _catalog);
}

/// <summary><c>protostar clusters delete NAME</c>: deletes the group, never what is in it.</summary>
internal sealed class ClusterDeleteCommand : AsyncCommand<ClusterDeleteCommand.Settings>
{
    private readonly IClusterService _clusters;
    private readonly IHarnessCatalog _catalog;

    public ClusterDeleteCommand(IClusterService clusters, IHarnessCatalog catalog) => (_clusters, _catalog) = (clusters, catalog);

    public sealed class Settings : NamedClusterSettings
    {
        [CommandOption("-y|--yes")]
        [Description("Delete without asking. Needed when input is not a terminal.")]
        public bool Yes { get; init; }

        [CommandOption("--json")]
        [Description("Print the cluster deleted as JSON, the record `clusters show --json` prints, for agents and scripts. Needs --yes, as nothing is asked.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            Json && !Yes ? ValidationResult.Error("--json needs --yes: nothing is asked, and a delete cannot be undone.") : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var found = await Waiting.ForAsync($"Looking for the cluster on {Waiting.Registry(settings.Registry)}", () => _clusters.ShowAsync(settings.Registry, settings.Name, cancellation));
        if (ClusterPresenter.ConfirmDelete(found, settings.Yes, !Terminal.CanAsk, _catalog, settings.Json) is { } stopped)
            return stopped;
        return ClusterPresenter.RenderDeleted(found.Value!, await Waiting.ForAsync($"Deleting the cluster from {Waiting.Registry(settings.Registry)}", () => _clusters.DeleteAsync(settings.Registry, settings.Name, cancellation)), _catalog, settings.Json);
    }
}

/// <summary>Settings of <c>clusters add</c> and <c>clusters remove</c>.</summary>
internal sealed class ClusterMembersSettings : NamedClusterSettings
{
    [CommandArgument(1, "<ITEM>")]
    [Description("A personal skill, a personal agent or a project, by name. Put its kind in front when more than one has the name: skill:NAME, agent:NAME or project:NAME. project:. is this folder's project, and a project's id works as its name.")]
    public string[] Items { get; init; } = [];

    public override ValidationResult Validate() =>
        Items.Any(i => string.IsNullOrWhiteSpace(ClusterItemSyntax.Parse(i).Name)) ? ValidationResult.Error("An item needs a name, as in skill:NAME.") : ValidationResult.Success();

    public ClusterMembersCommandLine Typed(string verb) => new(verb, Name, Items, Registry);
}

/// <summary><c>protostar clusters add NAME ITEM...</c>: adds every item, or none when one of them is unknown or ambiguous.</summary>
internal sealed class ClusterAddCommand : AsyncCommand<ClusterMembersSettings>
{
    private readonly IClusterService _clusters;
    private readonly IHarnessCatalog _catalog;

    public ClusterAddCommand(IClusterService clusters, IHarnessCatalog catalog) => (_clusters, _catalog) = (clusters, catalog);

    protected override async Task<int> ExecuteAsync(CommandContext context, ClusterMembersSettings settings, CancellationToken cancellation) =>
        ClusterPresenter.RenderAdded(
            await Waiting.ForAsync($"Adding to the cluster on {Waiting.Registry(settings.Registry)}", () => _clusters.AddAsync(settings.Registry, settings.Name, settings.Items, Directory.GetCurrentDirectory(), cancellation)), settings.Typed("add"), _catalog);
}

/// <summary><c>protostar clusters remove NAME ITEM...</c>: takes items out of the cluster and deletes none of them.</summary>
internal sealed class ClusterRemoveCommand : AsyncCommand<ClusterMembersSettings>
{
    private readonly IClusterService _clusters;
    private readonly IHarnessCatalog _catalog;

    public ClusterRemoveCommand(IClusterService clusters, IHarnessCatalog catalog) => (_clusters, _catalog) = (clusters, catalog);

    protected override async Task<int> ExecuteAsync(CommandContext context, ClusterMembersSettings settings, CancellationToken cancellation) =>
        ClusterPresenter.RenderRemoved(
            await Waiting.ForAsync($"Removing from the cluster on {Waiting.Registry(settings.Registry)}", () => _clusters.RemoveAsync(settings.Registry, settings.Name, settings.Items, Directory.GetCurrentDirectory(), cancellation)), settings.Typed("remove"), _catalog);
}
