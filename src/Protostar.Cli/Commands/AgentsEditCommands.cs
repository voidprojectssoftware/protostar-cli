using System.ComponentModel;
using Protostar.Cli.Capture;
using Protostar.Cli.Agents;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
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
        [Description("Show this machine's file instead of the registry's copy, without contacting the registry.")]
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
        [Description($"Take the file from FILE, or from standard input with `{Draft.FromStandardInput}`, instead of opening an editor.")]
        public string? From { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("Create it as an agent of this folder's project, in the checkout's .claude/agents. Without it the agent is personal.")]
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
        var request = new AgentCreateRequest(settings.Name, settings.Registry, settings.HarnessHome, settings.Project);
        var check = await Waiting.ForAsync($"Checking the name on {Waiting.Registry(settings.Registry)}", () => _edits.CheckCreateAsync(request, cancellation));
        if (AgentEditPresenter.RenderCreateCheck(check, _catalog) is { } stopped)
            return stopped;

        string? draft = null;
        byte[] content;
        if (settings.From is { } from)
        {
            var (read, problem) = Draft.ReadFrom(from);
            if (read is null)
                return AgentEditPresenter.RenderEditorProblem(problem!, null);
            content = read;
        }
        else
        {
            draft = Draft.Create($"{settings.Name}.md", check.Template);
            if (_editor.Edit(draft) is { } problem)
                return AgentEditPresenter.RenderEditorProblem(problem, Draft.KeepIfChanged(draft, check.Template));
            content = File.ReadAllBytes(draft);
        }

        var result = await Waiting.ForAsync($"Backing up the agent to {Waiting.Registry(settings.Registry)}", () => _edits.CreateAsync(check, content, cancellation));
        return AgentEditPresenter.RenderCreate(result, _catalog, draft, CaptureRecords.Append);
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
        [Description($"Take the new file from FILE, or from standard input with `{Draft.FromStandardInput}`, instead of opening an editor.")]
        public string? From { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root (testing or a non-default location), for this machine's copy to follow.")]
        public string? HarnessHome { get; init; }

        public override ValidationResult Validate() => ValidateNamed(Name);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var start = await Waiting.ForAsync($"Downloading the agent from {Waiting.Registry(settings.Registry)}", () => _edits.StartEditAsync(settings.Target(settings.Name), cancellation));
        if (AgentEditPresenter.RenderEditStart(start, _catalog) is { } stopped)
            return stopped;

        var draft = start.Draft!;
        if (settings.From is { } from)
        {
            var (read, problem) = Draft.ReadFrom(from);
            if (read is null)
            {
                Draft.Discard(draft.Path);
                return AgentEditPresenter.RenderEditorProblem(problem!, null);
            }
            File.WriteAllBytes(draft.Path, read);
        }
        else if (_editor.Edit(draft.Path) is { } problem)
        {
            return AgentEditPresenter.RenderEditorProblem(problem, Draft.KeepIfChanged(draft.Path, draft.Original));
        }

        var projectStart = settings.PersonalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory();
        var result = await Waiting.ForAsync($"Backing up the edit to {Waiting.Registry(settings.Registry)}", () => _edits.FinishEditAsync(draft, settings.HarnessHome, projectStart, cancellation));
        return AgentEditPresenter.RenderEdit(result);
    }
}
