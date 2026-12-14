using System.ComponentModel;
using Protostar.Cli.Projects;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>Options shared by the <c>protostar projects</c> commands.</summary>
internal class ProjectSettings : CommandSettings
{
    [CommandOption("--registry <URL>")]
    [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
    public string? Registry { get; init; }

    [CommandOption("-C|--dir <DIR>")]
    [Description("The folder to ask about. Defaults to the current directory.")]
    public string? Directory { get; init; }

    public string Folder => Directory ?? Environment.CurrentDirectory;
}

/// <summary><c>protostar projects</c>: which project this folder belongs to, and how it was recognised.</summary>
internal sealed class ProjectShowCommand : AsyncCommand<ProjectShowCommand.Settings>
{
    private readonly IProjectService _projects;

    public ProjectShowCommand(IProjectService projects) => _projects = projects;

    public sealed class Settings : ProjectSettings
    {
        [CommandOption("--json")]
        [Description("Print JSON instead of text, for agents and scripts.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ProjectPresenter.RenderShow(await Waiting.ForAsync($"Looking up this folder on {Waiting.Registry(settings.Registry)}", () => _projects.ShowAsync(settings.Registry, settings.Folder, cancellation)), settings.Json);
}

/// <summary><c>protostar projects link &lt;project&gt;</c>: links this folder to a project.</summary>
internal sealed class ProjectLinkCommand : AsyncCommand<ProjectLinkCommand.Settings>
{
    private readonly IProjectService _projects;

    public ProjectLinkCommand(IProjectService projects) => _projects = projects;

    public sealed class Settings : ProjectSettings
    {
        [CommandArgument(0, "<PROJECT>")]
        [Description("The project's name or id, as `protostar projects list` shows them. Its whole origin works too.")]
        public string Project { get; init; } = "";
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ProjectPresenter.RenderChange(await Waiting.ForAsync($"Linking this folder on {Waiting.Registry(settings.Registry)}", () => _projects.LinkAsync(settings.Registry, settings.Folder, settings.Project, cancellation)));
}

/// <summary><c>protostar projects unlink</c>: removes this folder's link, or gives a fork's folder a project of its own.</summary>
internal sealed class ProjectUnlinkCommand : AsyncCommand<ProjectSettings>
{
    private readonly IProjectService _projects;

    public ProjectUnlinkCommand(IProjectService projects) => _projects = projects;

    protected override async Task<int> ExecuteAsync(CommandContext context, ProjectSettings settings, CancellationToken cancellation) =>
        ProjectPresenter.RenderChange(await Waiting.ForAsync($"Unlinking this folder on {Waiting.Registry(settings.Registry)}", () => _projects.UnlinkAsync(settings.Registry, settings.Folder, cancellation)));
}

/// <summary><c>protostar projects list</c>: every project of yours, short name first and origin second.</summary>
internal sealed class ProjectListCommand : AsyncCommand<ProjectListCommand.Settings>
{
    private readonly IProjectService _projects;

    public ProjectListCommand(IProjectService projects) => _projects = projects;

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--registry <URL>")]
        [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
        public string? Registry { get; init; }

        [CommandOption("--json")]
        [Description("Print JSON instead of text, for agents and scripts.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ProjectPresenter.RenderList(await Waiting.ForAsync($"Listing your projects on {Waiting.Registry(settings.Registry)}", () => _projects.ListAsync(settings.Registry, cancellation)), settings.Json);
}

/// <summary><c>protostar projects rename &lt;project&gt; &lt;new-name&gt;</c>: gives a project another short name.</summary>
internal sealed class ProjectRenameCommand : AsyncCommand<ProjectRenameCommand.Settings>
{
    private readonly IProjectService _projects;

    public ProjectRenameCommand(IProjectService projects) => _projects = projects;

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<PROJECT>")]
        [Description("The project's name or id, as `protostar projects list` shows them. Its whole origin works too.")]
        public string Project { get; init; } = "";

        [CommandArgument(1, "<NEW-NAME>")]
        [Description("Its new name: 1 to 64 letters, digits, '.', '_' or '-', starting with a letter or digit. Stored in lowercase; no other project of yours may have it.")]
        public string Name { get; init; } = "";

        [CommandOption("--registry <URL>")]
        [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
        public string? Registry { get; init; }

        [CommandOption("--json")]
        [Description("Print JSON instead of text, for agents and scripts.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ProjectPresenter.RenderRename(await Waiting.ForAsync($"Renaming the project on {Waiting.Registry(settings.Registry)}", () => _projects.RenameAsync(settings.Registry, settings.Project, settings.Name, cancellation)), settings.Json);
}
