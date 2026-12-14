using System.ComponentModel;
using Protostar.Cli.Harness;
using Protostar.Cli.Skills;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>
/// <c>protostar skills list</c>: lists the skills in the registry and on this machine, and how each compares (ADR 0002).
/// </summary>
/// <remarks>
/// Registered under its old name <c>remote</c> too, hidden. With <c>--local</c> it reads only this machine. When the
/// registry cannot be asked it lists this machine's skills, says why the rest is missing and exits 1. The comparison is
/// in <see cref="SkillPullService"/> and the output in <see cref="SkillPullPresenter"/>.
/// </remarks>
internal sealed class SkillsListCommand : AsyncCommand<SkillsListCommand.Settings>
{
    private readonly ISkillPullService _pull;
    private readonly ISkillPushService _push;
    private readonly ISkillService _skills;
    private readonly IHarnessCatalog _catalog;

    public SkillsListCommand(ISkillPullService pull, ISkillPushService push, ISkillService skills, IHarnessCatalog catalog)
    {
        _pull = pull;
        _push = push;
        _skills = skills;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("Skill name(s) to list. Omit to list every skill.")]
        public string[] Names { get; init; } = [];

        [CommandOption("--version <N>")]
        [Description("Compare the one named skill with its version N instead of its current version: what `skills pull NAME --version N` would do.")]
        public int? Version { get; init; }

        [CommandOption("-H|--harness <ID>")]
        [Description("Only list this harness's skills.")]
        public string? Harness { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root (testing or a non-default location).")]
        public string? HarnessHome { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("The folder whose project skills to list. Defaults to the current directory.")]
        public string? Project { get; init; }

        [CommandOption("--personal-only|--global-only")]
        [Description("Only personal skills; leave project skills out.")]
        public bool PersonalOnly { get; init; }

        [CommandOption("--local")]
        [Description("Only the skills on this machine, without contacting the registry.")]
        public bool Local { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array, a record per skill, instead of a table, for agents and scripts.")]
        public bool Json { get; init; }

        [CommandOption("--ids")]
        [Description("Show each skill's registry id under its name. `--json` always has them.")]
        public bool Ids { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
        public string? Registry { get; init; }

        public override ValidationResult Validate() =>
            Local && Version is not null ? ValidationResult.Error("--version compares with the registry, so it cannot go with --local.")
            : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var projectStart = settings.PersonalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory();
        SkillDiscoveryResult Here() => _skills.Discover(settings.Harness, settings.HarnessHome, projectStart);
        if (settings.Local)
        {
            var here = Here();
            return SkillPullPresenter.RenderLocal(here, settings.Names, failure: null, _catalog, settings.Json, _push.Backups(here.Skills, settings.Registry));
        }

        var request = new SkillRemoteRequest(settings.Harness, settings.HarnessHome, settings.Registry, projectStart, settings.Names, settings.Version);
        var result = await Waiting.ForAsync($"Looking for skills on {Waiting.Registry(settings.Registry)}", () => _pull.CompareAsync(request, cancellation));
        return SkillPullPresenter.RegistryNotAsked(result.Failure)
            ? SkillPullPresenter.RenderLocal(Here(), settings.Names, result, _catalog, settings.Json)
            : SkillPullPresenter.RenderList(result, _catalog, settings.Json, settings.Names, settings.Ids);
    }
}
