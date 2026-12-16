using System.ComponentModel;
using Protostar.Cli.Capture;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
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
        [Description("Show this machine's copy, not the registry's.")]
        public bool Local { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Claude Code's config folder, for --local.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of text.")]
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
        [Description("Take SKILL.md from FILE, or --from=- for standard input.")]
        public string? From { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("Make it a skill of this folder's project.")]
        public string? Project { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Claude Code's config folder, instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of text. Needs --from.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            Json && From is null ? ValidationResult.Error(ChangeUsage.JsonNeedsFrom) : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new SkillCreateRequest(settings.Name, settings.Registry, settings.HarnessHome, settings.Project);
        var check = await Waiting.ForAsync($"Checking the name on {Waiting.Registry(settings.Registry)}", () => _edits.CheckCreateAsync(request, cancellation));
        if ((settings.Json ? SkillChangeJson.CreateCheck(check, _catalog) : SkillEditPresenter.RenderCreateCheck(check, _catalog)) is { } stopped)
            return stopped;

        string? draft = null;
        byte[] manifest;
        if (settings.From is { } from)
        {
            var (read, problem) = Draft.ReadFrom(from);
            if (read is null)
                return settings.Json ? SessionsJson.Error(SessionsJson.InvalidArgument, problem!) : SkillEditPresenter.RenderEditorProblem(problem!, null);
            manifest = read;
        }
        else
        {
            draft = Draft.Create(SkillEditService.Manifest, check.Template);
            if (_editor.Edit(draft) is { } problem)
                return SkillEditPresenter.RenderEditorProblem(problem, Draft.KeepIfChanged(draft, check.Template), SkillEditPresenter.CreateHelp);
            manifest = File.ReadAllBytes(draft);
        }

        var result = await Waiting.ForAsync($"Backing up the skill to {Waiting.Registry(settings.Registry)}", () => _edits.CreateAsync(check, manifest, cancellation));
        return settings.Json
            ? SkillChangeJson.Created(result, _catalog, CaptureRecords.Append)
            : SkillEditPresenter.RenderCreate(result, _catalog, draft, CaptureRecords.Append);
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
        [Description("Take SKILL.md from FILE, or --from=- for standard input.")]
        public string? From { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Claude Code's config folder, for this machine's copy.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of text. Needs --from.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            Json && From is null ? ValidationResult.Error(ChangeUsage.JsonNeedsFrom) : ValidateNamed(Name);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var start = await Waiting.ForAsync($"Downloading the skill from {Waiting.Registry(settings.Registry)}",
            () => _edits.StartEditAsync(settings.Target(settings.Name, RegistryCapability.StaleSkillPush), cancellation));
        if ((settings.Json ? SkillChangeJson.EditStart(start, _catalog) : SkillEditPresenter.RenderEditStart(start, _catalog)) is { } stopped)
            return stopped;

        var draft = start.Draft!;
        if (settings.From is { } from)
        {
            var (read, problem) = Draft.ReadFrom(from);
            if (read is null)
            {
                Draft.Discard(draft.Path);
                return settings.Json ? SessionsJson.Error(SessionsJson.InvalidArgument, problem!) : SkillEditPresenter.RenderEditorProblem(problem!, null);
            }
            File.WriteAllBytes(draft.Path, read);
        }
        else if (_editor.Edit(draft.Path) is { } problem)
        {
            return SkillEditPresenter.RenderEditorProblem(problem, Draft.KeepIfChanged(draft.Path, draft.Original));
        }

        var projectStart = settings.GlobalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory();
        var result = await Waiting.ForAsync($"Backing up the edit to {Waiting.Registry(settings.Registry)}", () => _edits.FinishEditAsync(draft, settings.HarnessHome, projectStart, cancellation));
        return settings.Json ? SkillChangeJson.Edited(result) : SkillEditPresenter.RenderEdit(result);
    }
}
