using System.ComponentModel;
using Protostar.Cli.Capture;
using Protostar.Cli.Agents;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar agents show NAME</c>: prints the registry's copy of an agent with secrets redacted, or this machine's with <c>--local</c>.</summary>
internal sealed class AgentsShowCommand : AsyncCommand<AgentsShowCommand.Settings>
{
    private readonly IAgentEditService _edits;
    private readonly IHarnessCatalog _catalog;

    public AgentsShowCommand(IAgentEditService edits, IHarnessCatalog catalog)
    {
        _edits = edits;
        _catalog = catalog;
    }

    public sealed class Settings : AgentChangeSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("The agent's exact name. Not given with --id.")]
        public string Name { get; init; } = "";

        [CommandOption("--version <N>")]
        [Description("Show version N instead of the current one.")]
        public int? Version { get; init; }

        [CommandOption("--local")]
        [Description("Show this machine's file, not the registry's.")]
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
            : Local && Id is not null ? ValidationResult.Error("--id names a registry agent, so it cannot go with --local.")
            : ValidateNamed(Name);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        if (settings.Local)
        {
            var projectStart = settings.PersonalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory();
            return AgentEditPresenter.RenderShowLocal(_edits.ShowLocal(settings.Name, settings.HarnessHome, projectStart), settings.Json);
        }

        var result = await Waiting.ForAsync($"Reading the agent from {Waiting.Registry(settings.Registry)}", () => _edits.ShowAsync(settings.Target(settings.Name), settings.Version, cancellation));
        return AgentEditPresenter.RenderShow(result, _catalog, settings.Json);
    }
}

/// <summary><c>protostar agents create NAME</c>: writes a new agent where push finds it and backs it up, in one step.</summary>
internal sealed class AgentsCreateCommand : AsyncCommand<AgentsCreateCommand.Settings>
{
    private readonly IAgentEditService _edits;
    private readonly ITextEditor _editor;
    private readonly IHarnessCatalog _catalog;

    public AgentsCreateCommand(IAgentEditService edits, ITextEditor editor, IHarnessCatalog catalog)
    {
        _edits = edits;
        _editor = editor;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NAME>")]
        [Description("The new agent's name, which is its file name too.")]
        public string Name { get; init; } = "";

        [CommandOption("--from <FILE>")]
        [Description("Take the file from FILE, or --from=- for standard input.")]
        public string? From { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("Make it an agent of this folder's project.")]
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
        var request = new AgentCreateRequest(settings.Name, settings.Registry, settings.HarnessHome, settings.Project);
        var check = await Waiting.ForAsync($"Checking the name on {Waiting.Registry(settings.Registry)}", () => _edits.CheckCreateAsync(request, cancellation));
        if ((settings.Json ? AgentChangeJson.CreateCheck(check, _catalog) : AgentEditPresenter.RenderCreateCheck(check, _catalog)) is { } stopped)
            return stopped;

        string? draft = null;
        byte[] content;
        if (settings.From is { } from)
        {
            var (read, problem) = Draft.ReadFrom(from);
            if (read is null)
                return settings.Json ? SessionsJson.Error(SessionsJson.InvalidArgument, problem!) : AgentEditPresenter.RenderEditorProblem(problem!, null);
            content = read;
        }
        else
        {
            draft = Draft.Create($"{settings.Name}.md", check.Template);
            if (_editor.Edit(draft) is { } problem)
                return AgentEditPresenter.RenderEditorProblem(problem, Draft.KeepIfChanged(draft, check.Template), AgentEditPresenter.CreateHelp);
            content = File.ReadAllBytes(draft);
        }

        var result = await Waiting.ForAsync($"Backing up the agent to {Waiting.Registry(settings.Registry)}", () => _edits.CreateAsync(check, content, cancellation));
        return settings.Json
            ? AgentChangeJson.Created(result, _catalog, CaptureRecords.Append)
            : AgentEditPresenter.RenderCreate(result, _catalog, draft, CaptureRecords.Append);
    }
}

/// <summary><c>protostar agents edit NAME</c>: edits the registry's agent in a text editor and pushes it, based on the version downloaded.</summary>
internal sealed class AgentsEditCommand : AsyncCommand<AgentsEditCommand.Settings>
{
    private readonly IAgentEditService _edits;
    private readonly ITextEditor _editor;
    private readonly IHarnessCatalog _catalog;

    public AgentsEditCommand(IAgentEditService edits, ITextEditor editor, IHarnessCatalog catalog)
    {
        _edits = edits;
        _editor = editor;
        _catalog = catalog;
    }

    public sealed class Settings : AgentChangeSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("The agent's exact name. Not given with --id.")]
        public string Name { get; init; } = "";

        [CommandOption("--from <FILE>")]
        [Description("Take the file from FILE, or --from=- for standard input.")]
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
        var start = await Waiting.ForAsync($"Downloading the agent from {Waiting.Registry(settings.Registry)}", () => _edits.StartEditAsync(settings.Target(settings.Name), cancellation));
        if ((settings.Json ? AgentChangeJson.EditStart(start, _catalog) : AgentEditPresenter.RenderEditStart(start, _catalog)) is { } stopped)
            return stopped;

        var draft = start.Draft!;
        if (settings.From is { } from)
        {
            var (read, problem) = Draft.ReadFrom(from);
            if (read is null)
            {
                Draft.Discard(draft.Path);
                return settings.Json ? SessionsJson.Error(SessionsJson.InvalidArgument, problem!) : AgentEditPresenter.RenderEditorProblem(problem!, null);
            }
            File.WriteAllBytes(draft.Path, read);
        }
        else if (_editor.Edit(draft.Path) is { } problem)
        {
            return AgentEditPresenter.RenderEditorProblem(problem, Draft.KeepIfChanged(draft.Path, draft.Original));
        }

        var projectStart = settings.PersonalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory();
        var result = await Waiting.ForAsync($"Backing up the edit to {Waiting.Registry(settings.Registry)}", () => _edits.FinishEditAsync(draft, settings.HarnessHome, projectStart, cancellation));
        return settings.Json ? AgentChangeJson.Edited(result) : AgentEditPresenter.RenderEdit(result);
    }
}
