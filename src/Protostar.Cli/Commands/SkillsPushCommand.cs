using System.ComponentModel;
using Protostar.Cli.Capture;
using Protostar.Cli.Harness;
using Protostar.Cli.Skills;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>
/// <c>protostar skills push [NAME...]</c>: backs up local skills to the registry.
/// </summary>
/// <remarks>
/// With no names it pushes every skill <c>protostar skills</c> would list. The work is in
/// <see cref="SkillPushService"/> and the output in <see cref="SkillPushPresenter"/>.
/// </remarks>
internal sealed class SkillsPushCommand : AsyncCommand<SkillsPushCommand.Settings>
{
    private readonly ISkillPushService _push;
    private readonly IHarnessCatalog _catalog;

    public SkillsPushCommand(ISkillPushService push, IHarnessCatalog catalog)
    {
        _push = push;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("Skills to back up. Omit to back up every skill.")]
        public string[] Names { get; init; } = [];

        [CommandOption("-H|--harness <ID>")]
        [Description("Only back up skills from this harness id.")]
        public string? Harness { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Claude Code's config folder, instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("The folder whose project skills count too.")]
        public string? Project { get; init; }

        [CommandOption("--personal-only|--global-only")]
        [Description("Back up only personal skills; skip project skills.")]
        public bool GlobalOnly { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }

        [CommandOption("--force")]
        [Description("Push even if unchanged, over the registry's version.")]
        public bool Force { get; init; }

        [CommandOption("--as <NEW-NAME>")]
        [Description("Push the named skill as a new skill (keep both).")]
        public string? As { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array instead of a table.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new SkillPushRequest(
            settings.Names,
            settings.Harness,
            settings.HarnessHome,
            settings.GlobalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory(),
            settings.Registry,
            settings.Force,
            settings.As);

        var result = await Waiting.ForAsync($"Backing up skills to {Waiting.Registry(settings.Registry)}", () => _push.PushAsync(request, cancellation));
        return SkillPushPresenter.Render(result, _catalog, CaptureRecords.Append, settings.Json);
    }
}
