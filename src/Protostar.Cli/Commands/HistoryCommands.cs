using System.ComponentModel;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Versions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar skills history NAME</c>: lists a skill's versions, newest first.</summary>
internal sealed class SkillsHistoryCommand : AsyncCommand<SkillsHistoryCommand.Settings>
{
    private readonly IVersionHistoryService _history;
    private readonly IHarnessCatalog _catalog;

    public SkillsHistoryCommand(IVersionHistoryService history, IHarnessCatalog catalog)
    {
        _history = history;
        _catalog = catalog;
    }

    public sealed class Settings : SkillChangeSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("The skill's exact name. A skill deleted from the registry is listed too, with what the registry kept of it. Not given with --id.")]
        public string Name { get; init; } = "";

        [CommandOption("--json")]
        [Description("Print one JSON object instead of the table, for agents and scripts.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() => ValidateNamed(Name);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = DiffArguments.Skill(settings, settings.Name);
        var result = await Waiting.ForAsync($"Looking for the skill's versions on {Waiting.Registry(settings.Registry)}", () => _history.HistoryAsync(request, cancellation));
        return VersionHistoryPresenter.RenderHistory(result, _catalog, settings.Json);
    }
}

/// <summary><c>protostar skills diff NAME [V1] [V2]</c>: compares two versions of a skill.</summary>
internal sealed class SkillsDiffCommand : AsyncCommand<SkillsDiffCommand.Settings>
{
    private readonly IVersionHistoryService _history;
    private readonly IHarnessCatalog _catalog;

    public SkillsDiffCommand(IVersionHistoryService history, IHarnessCatalog catalog)
    {
        _history = history;
        _catalog = catalog;
    }

    public sealed class Settings : SkillChangeSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("The skill's exact name. Not given with --id: then the versions come first, `protostar skills diff --id ID 1 3`.")]
        public string Name { get; init; } = "";

        [CommandArgument(1, "[V1]")]
        [Description("The older version. Defaults to the version before V2.")]
        public int? From { get; init; }

        [CommandArgument(2, "[V2]")]
        [Description("The newer version. Defaults to the current one.")]
        public int? To { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of the diff, for agents and scripts.")]
        public bool Json { get; init; }

        [CommandOption("--local")]
        [Description("Compare this machine's copy with the registry's current version, instead of two versions. Sends nothing.")]
        public bool Local { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root where --local looks for this machine's copy (testing or a non-default location).")]
        public string? HarnessHome { get; init; }

        public override ValidationResult Validate() =>
            DiffArguments.Versions(Id, Name, From, To) is not { } versions ? ValidationResult.Error("With --id, give only the versions: `protostar skills diff --id ID 1 3`.")
            : ValidateNamed(Id is null ? Name : "") is { Successful: false } named ? named
            : Local && (versions.From ?? versions.To) is not null ? ValidationResult.Error("--local compares this machine's copy with the current version: give no versions.")
            : DiffArguments.Validate(versions.From, versions.To);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = DiffArguments.Skill(settings, settings.Name);
        var (from, to) = DiffArguments.Versions(settings.Id, settings.Name, settings.From, settings.To)!.Value;
        var result = await Waiting.ForAsync($"Reading the skill's versions from {Waiting.Registry(settings.Registry)}", () => settings.Local
            ? _history.DiffLocalAsync(request, settings.HarnessHome, cancellation)
            : _history.DiffAsync(request, from, to, cancellation));
        return VersionHistoryPresenter.RenderDiff(result, _catalog, settings.Json);
    }
}

/// <summary><c>protostar agents history NAME</c>: lists an agent's versions, newest first.</summary>
internal sealed class AgentsHistoryCommand : AsyncCommand<AgentsHistoryCommand.Settings>
{
    private readonly IVersionHistoryService _history;
    private readonly IHarnessCatalog _catalog;

    public AgentsHistoryCommand(IVersionHistoryService history, IHarnessCatalog catalog)
    {
        _history = history;
        _catalog = catalog;
    }

    public sealed class Settings : AgentChangeSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("The agent's exact name. An agent deleted from the registry is listed too, with what the registry kept of it. Not given with --id.")]
        public string Name { get; init; } = "";

        [CommandOption("--json")]
        [Description("Print one JSON object instead of the table, for agents and scripts.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() => ValidateNamed(Name);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var result = await Waiting.ForAsync($"Looking for the agent's versions on {Waiting.Registry(settings.Registry)}",
            () => _history.HistoryAsync(DiffArguments.Agent(settings, settings.Name), cancellation));
        return VersionHistoryPresenter.RenderHistory(result, _catalog, settings.Json);
    }
}

/// <summary><c>protostar agents diff NAME [V1] [V2]</c>: compares two versions of an agent.</summary>
internal sealed class AgentsDiffCommand : AsyncCommand<AgentsDiffCommand.Settings>
{
    private readonly IVersionHistoryService _history;
    private readonly IHarnessCatalog _catalog;

    public AgentsDiffCommand(IVersionHistoryService history, IHarnessCatalog catalog)
    {
        _history = history;
        _catalog = catalog;
    }

    public sealed class Settings : AgentChangeSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("The agent's exact name. Not given with --id: then the versions come first, `protostar agents diff --id ID 1 3`.")]
        public string Name { get; init; } = "";

        [CommandArgument(1, "[V1]")]
        [Description("The older version. Defaults to the version before V2.")]
        public int? From { get; init; }

        [CommandArgument(2, "[V2]")]
        [Description("The newer version. Defaults to the current one.")]
        public int? To { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of the diff, for agents and scripts.")]
        public bool Json { get; init; }

        [CommandOption("--local")]
        [Description("Compare this machine's copy with the registry's current version, instead of two versions. Sends nothing.")]
        public bool Local { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root where --local looks for this machine's copy (testing or a non-default location).")]
        public string? HarnessHome { get; init; }

        public override ValidationResult Validate() =>
            DiffArguments.Versions(Id, Name, From, To) is not { } versions ? ValidationResult.Error("With --id, give only the versions: `protostar agents diff --id ID 1 3`.")
            : ValidateNamed(Id is null ? Name : "") is { Successful: false } named ? named
            : Local && (versions.From ?? versions.To) is not null ? ValidationResult.Error("--local compares this machine's copy with the current version: give no versions.")
            : DiffArguments.Validate(versions.From, versions.To);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var (from, to) = DiffArguments.Versions(settings.Id, settings.Name, settings.From, settings.To)!.Value;
        var request = DiffArguments.Agent(settings, settings.Name);
        var result = await Waiting.ForAsync($"Reading the agent's versions from {Waiting.Registry(settings.Registry)}", () => settings.Local
            ? _history.DiffLocalAsync(request, settings.HarnessHome, cancellation)
            : _history.DiffAsync(request, from, to, cancellation));
        return VersionHistoryPresenter.RenderDiff(result, _catalog, settings.Json);
    }
}

/// <summary>What the history and diff commands share: the version arguments' rule, and the agent request from the change options.</summary>
internal static class DiffArguments
{
    public static ValidationResult Validate(int? from, int? to) =>
        from is < 1 || to is < 1 ? ValidationResult.Error("Versions are numbered from 1.")
        : from is { } a && to is { } b && a >= b ? ValidationResult.Error("V1 must be older than V2: `diff NAME 1 3` compares v1 with v3.")
        : ValidationResult.Success();

    /// <summary>The versions to compare. With <c>--id</c> there is no name, so what was read as the name is the first version.</summary>
    /// <returns><c>null</c> when <c>--id</c> is given and the first argument is not a version, or three versions are.</returns>
    public static (int? From, int? To)? Versions(string? id, string name, int? from, int? to) =>
        id is null ? (from, to)
        : string.IsNullOrEmpty(name) ? (from, to)
        : to is null && int.TryParse(name, out var first) ? (first, from)
        : null;

    // The skill change options' scope (SkillChangeSettings.Target) as a history request.
    public static HistoryRequest Skill(SkillChangeSettings settings, string name)
    {
        var target = settings.Target(name, "");
        return new HistoryRequest(HistoryKind.Skill, target.Name, target.Registry, target.ProjectStart, Id: target.Id);
    }

    // The agent change options' scope (AgentChangeSettings.Target) as a history request.
    public static HistoryRequest Agent(AgentChangeSettings settings, string name)
    {
        var target = settings.Target(name);
        return new HistoryRequest(HistoryKind.Agent, target.Name, target.Registry, target.ProjectStart, target.ProjectOnly, target.Id);
    }
}
