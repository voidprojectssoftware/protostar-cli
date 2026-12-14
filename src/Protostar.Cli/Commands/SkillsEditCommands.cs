using System.ComponentModel;
using Protostar.Cli.Capture;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Skills;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar skills show NAME</c>: prints the registry's SKILL.md with secrets redacted and names the other files, or this machine's with <c>--local</c>.</summary>
internal sealed class SkillsShowCommand : AsyncCommand<SkillsShowCommand.Settings>
{
    private readonly ISkillEditService _edits;
    private readonly IHarnessCatalog _catalog;

    public SkillsShowCommand(ISkillEditService edits, IHarnessCatalog catalog)
    {
        _edits = edits;
        _catalog = catalog;
    }

    public sealed class Settings : SkillChangeSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("The skill's exact name. Not given with --id.")]
        public string Name { get; init; } = "";

        [CommandOption("--version <N>")]
        [Description("Show version N instead of the current one.")]
        public int? Version { get; init; }

        [CommandOption("--local")]
        [Description("Show this machine's copy instead of the registry's, without contacting the registry.")]
        public bool Local { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root (testing or a non-default location). Used with --local.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of the text, for agents and scripts.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            Version is < 1 ? ValidationResult.Error("--version must be 1 or more.")
            : Local && Version is not null ? ValidationResult.Error("--version reads the registry, so it cannot go with --local.")
            : Local && Id is not null ? ValidationResult.Error("--id names a registry skill, so it cannot go with --local.")
            : ValidateNamed(Name);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        if (settings.Local)
        {
            var projectStart = settings.GlobalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory();
            return SkillEditPresenter.RenderShowLocal(_edits.ShowLocal(settings.Name, settings.HarnessHome, projectStart), settings.Json);
        }

        var result = await Waiting.ForAsync($"Reading the skill from {Waiting.Registry(settings.Registry)}",
            () => _edits.ShowAsync(settings.Target(settings.Name, RegistryCapability.SkillRedactedRead), settings.Version, cancellation));
        return SkillEditPresenter.RenderShow(result, _catalog, settings.Json);
    }
}

/// <summary><c>protostar skills create NAME</c>: writes a new skill folder where push finds it and backs it up, in one step.</summary>
internal sealed class SkillsCreateCommand : AsyncCommand<SkillsCreateCommand.Settings>
{
    private readonly ISkillEditService _edits;
    private readonly ITextEditor _editor;
    private readonly IHarnessCatalog _catalog;

    public SkillsCreateCommand(ISkillEditService edits, ITextEditor editor, IHarnessCatalog catalog)
    {
        _edits = edits;
        _editor = editor;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NAME>")]
        [Description("The new skill's name, which is its folder name too.")]
        public string Name { get; init; } = "";

        [CommandOption("--from <FILE>")]
        [Description($"Take the SKILL.md from FILE, or from standard input with `{Draft.FromStandardInput}`, instead of opening an editor.")]
        public string? From { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("Create it as a skill of this folder's project, in the checkout's .claude/skills. Without it the skill is personal.")]
        public string? Project { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root (testing or a non-default location).")]
        public string? HarnessHome { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
        public string? Registry { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new SkillCreateRequest(settings.Name, settings.Registry, settings.HarnessHome, settings.Project);
        var check = await Waiting.ForAsync($"Checking the name on {Waiting.Registry(settings.Registry)}", () => _edits.CheckCreateAsync(request, cancellation));
        if (SkillEditPresenter.RenderCreateCheck(check, _catalog) is { } stopped)
            return stopped;

        string? draft = null;
        byte[] manifest;
        if (settings.From is { } from)
        {
            var (read, problem) = Draft.ReadFrom(from);
            if (read is null)
                return SkillEditPresenter.RenderEditorProblem(problem!, null);
            manifest = read;
        }
        else
        {
            draft = Draft.Create(SkillEditService.Manifest, check.Template);
            if (_editor.Edit(draft) is { } problem)
                return SkillEditPresenter.RenderEditorProblem(problem, Draft.KeepIfChanged(draft, check.Template));
            manifest = File.ReadAllBytes(draft);
        }

        var result = await Waiting.ForAsync($"Backing up the skill to {Waiting.Registry(settings.Registry)}", () => _edits.CreateAsync(check, manifest, cancellation));
        return SkillEditPresenter.RenderCreate(result, _catalog, draft, CaptureRecords.Append);
    }
}

/// <summary><c>protostar skills edit NAME</c>: edits the registry skill's SKILL.md in a text editor and pushes it, based on the version downloaded.</summary>
internal sealed class SkillsEditCommand : AsyncCommand<SkillsEditCommand.Settings>
{
    private readonly ISkillEditService _edits;
    private readonly ITextEditor _editor;
    private readonly IHarnessCatalog _catalog;

    public SkillsEditCommand(ISkillEditService edits, ITextEditor editor, IHarnessCatalog catalog)
    {
        _edits = edits;
        _editor = editor;
        _catalog = catalog;
    }

    public sealed class Settings : SkillChangeSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("The skill's exact name. Not given with --id.")]
        public string Name { get; init; } = "";

        [CommandOption("--from <FILE>")]
        [Description($"Take the new SKILL.md from FILE, or from standard input with `{Draft.FromStandardInput}`, instead of opening an editor.")]
        public string? From { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root (testing or a non-default location), for this machine's copy to follow.")]
        public string? HarnessHome { get; init; }

        public override ValidationResult Validate() => ValidateNamed(Name);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var start = await Waiting.ForAsync($"Downloading the skill from {Waiting.Registry(settings.Registry)}",
            () => _edits.StartEditAsync(settings.Target(settings.Name, RegistryCapability.StaleSkillPush), cancellation));
        if (SkillEditPresenter.RenderEditStart(start, _catalog) is { } stopped)
            return stopped;

        var draft = start.Draft!;
        if (settings.From is { } from)
        {
            var (read, problem) = Draft.ReadFrom(from);
            if (read is null)
            {
                Draft.Discard(draft.Path);
                return SkillEditPresenter.RenderEditorProblem(problem!, null);
            }
            File.WriteAllBytes(draft.Path, read);
        }
        else if (_editor.Edit(draft.Path) is { } problem)
        {
            return SkillEditPresenter.RenderEditorProblem(problem, Draft.KeepIfChanged(draft.Path, draft.Original));
        }

        var projectStart = settings.GlobalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory();
        var result = await Waiting.ForAsync($"Backing up the edit to {Waiting.Registry(settings.Registry)}", () => _edits.FinishEditAsync(draft, settings.HarnessHome, projectStart, cancellation));
        return SkillEditPresenter.RenderEdit(result);
    }
}
