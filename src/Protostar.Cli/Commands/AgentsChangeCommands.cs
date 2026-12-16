using System.ComponentModel;
using Protostar.Cli.Agents;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Skills;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>Options shared by <c>protostar agents delete</c> and <c>agents rename</c>: which registry, and which scope the name is in.</summary>
internal class AgentChangeSettings : CommandSettings
{
    [CommandOption("--project <DIR>")]
    [Description("The folder whose project agent is meant.")]
    public string? Project { get; init; }

    [CommandOption("--personal-only")]
    [Description("Only the personal agent, even if the project has one.")]
    public bool PersonalOnly { get; init; }

    [CommandOption("--registry <URL>")]
    [Description("The registry's URL, instead of the one setup saved.")]
    public string? Registry { get; init; }

    [CommandOption("--id <ID>")]
    [Description("The agent's id, instead of its name.")]
    public string? Id { get; init; }

    public AgentTargetRequest Target(string name) =>
        Id is not null
            ? new("", Registry, Project ?? Directory.GetCurrentDirectory(), Id: ResourceId.Parse(Id))
            : PersonalOnly
                ? new(name, Registry, null)
                : new(name, Registry, Project ?? Directory.GetCurrentDirectory(), ProjectOnly: Project is not null);

    /// <summary>Checks that the agent is named once: by <paramref name="name"/>, or by <c>--id</c> alone.</summary>
    protected ValidationResult ValidateNamed(string name) =>
        Id is not null && PersonalOnly ? ValidationResult.Error("--id names the agent on its own: give it without --personal-only.")
        : ResourceId.Validate(Id, name, "agent", "protostar agents list --json");
}

/// <summary><c>protostar agents delete &lt;name&gt;</c>: deletes an agent and all its versions from the registry, and this machine's files when asked to.</summary>
internal sealed class AgentsDeleteCommand : AsyncCommand<AgentsDeleteCommand.Settings>
{
    private readonly IAgentChangeService _changes;
    private readonly IHarnessCatalog _catalog;

    public AgentsDeleteCommand(IAgentChangeService changes, IHarnessCatalog catalog)
    {
        _changes = changes;
        _catalog = catalog;
    }

    public sealed class Settings : AgentChangeSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("The registry agent's exact name. Not given with --id.")]
        public string Name { get; init; } = "";

        [CommandOption("-y|--yes")]
        [Description("Delete without asking.")]
        public bool Yes { get; init; }

        [CommandOption("--local")]
        [Description("Also remove this machine's files, without asking.")]
        public bool Local { get; init; }

        [CommandOption("--keep-local")]
        [Description("Keep this machine's files, without asking.")]
        public bool KeepLocal { get; init; }


        [CommandOption("--json")]
        [Description("Print JSON instead of text. Needs --yes.")]
        public bool Json { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Only the personal files under this config folder.")]
        public string? HarnessHome { get; init; }

        /// <summary>What to do with this machine's files: remove (true), keep (false), or ask (<c>null</c>).</summary>
        public bool? RemoveLocal => Local ? true : KeepLocal ? false : null;

        public override ValidationResult Validate() =>
            Local && KeepLocal ? ValidationResult.Error("Give --local or --keep-local, not both.")
            : Json && !Yes ? ValidationResult.Error("--json needs --yes: nothing is asked, and a delete cannot be undone.")
            : ValidateNamed(Name);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var found = await Waiting.ForAsync($"Looking for the agent on {Waiting.Registry(settings.Registry)}", () => _changes.FindAsync(settings.Target(settings.Name) with { Changes = true }, cancellation));
        found = found with { Target = found.Target?.Within(settings.HarnessHome) };
        if (settings.Json)
            return await DeleteJsonAsync(found, settings.Local, cancellation);
        if (AgentChangePresenter.RenderFindFailure(found, _catalog) is { } failed)
            return failed;
        if (AgentChangePresenter.ConfirmDelete(found.Target!, settings.Yes, !Terminal.CanAsk, settings.RemoveLocal) is { } declined)
            return declined;
        var deleted = await Waiting.ForAsync($"Deleting the agent from {Waiting.Registry(settings.Registry)}", () => _changes.DeleteAsync(found.Target!, cancellation));
        var code = AgentChangePresenter.RenderDelete(deleted, settings.Yes, !Terminal.CanAsk, settings.RemoveLocal);
        var remove = AgentChangePresenter.AskToRemoveCopies(deleted, settings.Yes, !Terminal.CanAsk, settings.RemoveLocal);
        return remove.Count == 0 ? code : SkillChangePresenter.RenderRemovedCopies(_changes.RemoveCopies(deleted.Target.Registry, remove));
    }

    // --json, with --yes: nothing is asked, and only --local removes this machine's files.
    private async Task<int> DeleteJsonAsync(AgentTargetResult found, bool local, CancellationToken cancellation)
    {
        if (AgentChangePresenter.FindFailureJson(found, _catalog) is { } failed)
            return failed;
        var deleted = await _changes.DeleteAsync(found.Target!, cancellation);
        var removed = deleted.Error is null && local
            ? _changes.RemoveCopies(deleted.Target.Registry, [.. deleted.Target.Copies.Where(c => !c.HasLocalChanges)])
            : [];
        return AgentChangePresenter.RenderDeleteJson(deleted, removed);
    }
}

/// <summary><c>protostar agents rename &lt;old&gt; &lt;new&gt;</c>: renames a registry agent, keeping its history, and rewrites this machine's copies.</summary>
internal sealed class AgentsRenameCommand : AsyncCommand<AgentsRenameCommand.Settings>
{
    private readonly IAgentChangeService _changes;
    private readonly IHarnessCatalog _catalog;

    public AgentsRenameCommand(IAgentChangeService changes, IHarnessCatalog catalog)
    {
        _changes = changes;
        _catalog = catalog;
    }

    public sealed class Settings : AgentChangeSettings
    {
        [CommandArgument(0, "[OLD]")]
        [Description("The agent's current name; with --id, its new name.")]
        public string OldName { get; init; } = "";

        [CommandArgument(1, "[NEW]")]
        [Description("The agent's new name. Not given with --id.")]
        public string NewName { get; init; } = "";

        /// <summary>The name it takes: the second argument, or with <c>--id</c> the only one.</summary>
        public string Renamed => Id is null ? NewName : OldName;

        [CommandOption("--json")]
        [Description("Print one JSON object instead of text.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            Id is not null
                ? string.IsNullOrWhiteSpace(OldName) || !string.IsNullOrWhiteSpace(NewName)
                    ? ValidationResult.Error("With --id, give only the new name: `protostar agents rename --id <ID> <NEW>`.")
                    : ValidateNamed("")
                : string.IsNullOrWhiteSpace(OldName) || string.IsNullOrWhiteSpace(NewName)
                    ? ValidationResult.Error("Give the agent's name and the name it takes, or --id and the name it takes.")
                    : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var found = await Waiting.ForAsync($"Looking for the agent on {Waiting.Registry(settings.Registry)}", () => _changes.FindAsync(settings.Target(settings.OldName) with { Changes = true }, cancellation));
        if ((settings.Json ? AgentChangePresenter.FindFailureJson(found, _catalog) : AgentChangePresenter.RenderFindFailure(found, _catalog)) is { } failed)
            return failed;
        var renamed = await Waiting.ForAsync($"Renaming the agent on {Waiting.Registry(settings.Registry)}", () => _changes.RenameAsync(found.Target!, settings.Renamed, cancellation));
        return settings.Json ? AgentChangeJson.Renamed(renamed) : AgentChangePresenter.RenderRename(renamed);
    }
}

/// <summary>
/// <c>protostar agents dismiss &lt;name&gt;</c>: keeps this machine's copy of an agent deleted or renamed in the registry
/// here as it is, unsynced, and stops listing it as a decision. Changes no file and nothing in the registry.
/// </summary>
internal sealed class AgentsDismissCommand : AsyncCommand<AgentsDismissCommand.Settings>
{
    private readonly IAgentPullService _pull;
    private readonly IHarnessCatalog _catalog;

    public AgentsDismissCommand(IAgentPullService pull, IHarnessCatalog catalog)
    {
        _pull = pull;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NAME>")]
        [Description("The agent's name, as `protostar agents list` shows it.")]
        public string[] Names { get; init; } = [];

        [CommandOption("-H|--harness <ID>")]
        [Description("Only this harness's copies.")]
        public string? Harness { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Claude Code's config folder, instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("The folder whose project agents count too.")]
        public string? Project { get; init; }

        [CommandOption("--personal-only")]
        [Description("Only personal agents.")]
        public bool PersonalOnly { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array instead of text.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new AgentPullRequest(settings.Names, settings.Harness, settings.HarnessHome, settings.Registry,
            ProjectStart: settings.PersonalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory());
        var dismissed = await Waiting.ForAsync($"Checking the agent with {Waiting.Registry(settings.Registry)}", () => _pull.DismissAsync(request, cancellation));
        return settings.Json ? AgentChangeJson.Pulled(dismissed, _catalog) : AgentPullPresenter.RenderDismiss(dismissed, _catalog);
    }
}
