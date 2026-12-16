using System.ComponentModel;
using Protostar.Cli.Harness;
using Protostar.Cli.Skills;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>
/// <c>protostar skills pull [NAME...]</c>: installs or updates skills from the registry on this machine.
/// </summary>
/// <remarks>
/// With no names it pulls every skill in the registry. The work is in <see cref="SkillPullService"/> and
/// the output in <see cref="SkillPullPresenter"/>.
/// </remarks>
internal sealed class SkillsPullCommand : AsyncCommand<SkillsPullCommand.Settings>
{
    private readonly ISkillPullService _pull;
    private readonly IHarnessCatalog _catalog;

    public SkillsPullCommand(ISkillPullService pull, IHarnessCatalog catalog)
    {
        _pull = pull;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("Skills to pull. Omit to pull every skill.")]
        public string[] Names { get; init; } = [];

        [CommandOption("-H|--harness <ID>")]
        [Description("Only install into this harness id.")]
        public string? Harness { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Claude Code's config folder, instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("The folder whose project skills to install.")]
        public string? Project { get; init; }

        [CommandOption("--personal-only|--global-only")]
        [Description("Only pull personal skills; leave project skills alone.")]
        public bool GlobalOnly { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }

        [CommandOption("--force")]
        [Description("Overwrite local changes with the registry's.")]
        public bool Force { get; init; }

        [CommandOption("--version <N>")]
        [Description("Install version N of the named skill.")]
        public int? Version { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array instead of text.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new SkillPullRequest(settings.Names, settings.Harness, settings.HarnessHome, settings.Registry, settings.Force, ProjectStart(settings), settings.Version);
        var result = await Waiting.ForAsync($"Pulling skills from {Waiting.Registry(settings.Registry)}", () => _pull.PullAsync(request, cancellation));
        return settings.Json ? SkillChangeJson.Pulled(result, _catalog) : SkillPullPresenter.RenderPull(result, _catalog);
    }

    private static string? ProjectStart(Settings settings) =>
        settings.GlobalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory();
}
