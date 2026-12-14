using System.ComponentModel;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Skills;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>Options shared by <c>protostar skills delete</c> and <c>skills rename</c>: which registry, and which scope the name is in.</summary>
internal class SkillChangeSettings : CommandSettings
{
    [CommandOption("--project <DIR>")]
    [Description("The folder whose project skill is meant. Defaults to the current directory; with no project skill of that name there, the personal skill is meant. When both exist, a current registry refuses and names them (pick one with --id or --personal-only); an older one takes the project skill.")]
    public string? Project { get; init; }

    [CommandOption("--personal-only|--global-only")]
    [Description("Only the personal skill of that name, even when this folder's project has one.")]
    public bool GlobalOnly { get; init; }

    [CommandOption("--registry <URL>")]
    [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
    public string? Registry { get; init; }

    [CommandOption("--id <ID>")]
    [Description("The skill's id, as `protostar skills list --json` prints it, instead of its name. It names the skill wherever it is filed, and stays the same through a rename.")]
    public string? Id { get; init; }

    public SkillTargetRequest Target(string name, string needs) =>
        new(Id is null ? name : "", Registry, GlobalOnly ? null : Project ?? Directory.GetCurrentDirectory(), needs, ResourceId.Parse(Id));

    /// <summary>Checks that the skill is named once: by <paramref name="name"/>, or by <c>--id</c> alone.</summary>
    protected ValidationResult ValidateNamed(string name) => ResourceId.Validate(Id, name, "skill", "protostar skills list --json");
}

/// <summary><c>protostar skills delete &lt;name&gt;</c>: deletes a skill and all its versions from the registry, and this machine's copies when asked to.</summary>
internal sealed class SkillsDeleteCommand : AsyncCommand<SkillsDeleteCommand.Settings>
{
    private readonly ISkillChangeService _changes;
    private readonly IHarnessCatalog _catalog;

    public SkillsDeleteCommand(ISkillChangeService changes, IHarnessCatalog catalog)
    {
        _changes = changes;
        _catalog = catalog;
    }

    public sealed class Settings : SkillChangeSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("The registry skill's exact name. Not given with --id.")]
        public string Name { get; init; } = "";

        [CommandOption("-y|--yes")]
        [Description("Delete without asking. Needed when input is not a terminal.")]
        public bool Yes { get; init; }

        [CommandOption("--local")]
        [Description("Also remove this machine's copies, without asking. A copy with changes never pushed is kept.")]
        public bool Local { get; init; }

        [CommandOption("--keep-local")]
        [Description("Keep this machine's copies, without asking. Without --local or this, a terminal is asked and a script keeps them.")]
        public bool KeepLocal { get; init; }


        [CommandOption("--json")]
        [Description("Print the delete as JSON, for agents and scripts. Needs --yes, as nothing is asked; with --local the copies removed are listed.")]
        public bool Json { get; init; }

        /// <summary>What to do with this machine's copies: remove (true), keep (false), or ask (<c>null</c>).</summary>
        public bool? RemoveLocal => Local ? true : KeepLocal ? false : null;

        public override ValidationResult Validate() =>
            Local && KeepLocal ? ValidationResult.Error("Give --local or --keep-local, not both.")
            : Json && !Yes ? ValidationResult.Error("--json needs --yes: nothing is asked, and a delete cannot be undone.")
            : ValidateNamed(Name);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var found = await Waiting.ForAsync($"Looking for the skill on {Waiting.Registry(settings.Registry)}", () => _changes.FindAsync(settings.Target(settings.Name, RegistryCapability.SkillDelete) with { Changes = true }, cancellation));
        if (settings.Json)
            return await DeleteJsonAsync(found, settings.Local, cancellation);
        if (SkillChangePresenter.RenderFindFailure(found, _catalog) is { } failed)
            return failed;
        if (SkillChangePresenter.ConfirmDelete(found.Target!, settings.Yes, !Terminal.CanAsk, settings.RemoveLocal) is { } declined)
            return declined;
        var deleted = await Waiting.ForAsync($"Deleting the skill from {Waiting.Registry(settings.Registry)}", () => _changes.DeleteAsync(found.Target!, cancellation));
        var code = SkillChangePresenter.RenderDelete(deleted, settings.Yes, !Terminal.CanAsk, settings.RemoveLocal);
        var remove = SkillChangePresenter.AskToRemoveCopies(deleted, settings.Yes, !Terminal.CanAsk, settings.RemoveLocal);
        return remove.Count == 0 ? code : SkillChangePresenter.RenderRemovedCopies(_changes.RemoveCopies(deleted.Target.Registry, remove));
    }

    // --json, with --yes: nothing is asked, and only --local removes this machine's copies.
    private async Task<int> DeleteJsonAsync(SkillTargetResult found, bool local, CancellationToken cancellation)
    {
        if (SkillChangePresenter.FindFailureJson(found, _catalog) is { } failed)
            return failed;
        var deleted = await _changes.DeleteAsync(found.Target!, cancellation);
        var removed = deleted.Error is null && local
            ? _changes.RemoveCopies(deleted.Target.Registry, [.. deleted.Target.Copies.Where(c => !c.HasLocalChanges)])
            : [];
        return SkillChangePresenter.RenderDeleteJson(deleted, removed);
    }
}

/// <summary><c>protostar skills rename &lt;old&gt; &lt;new&gt;</c>: renames a registry skill, keeping its history, and brings this machine's copies along.</summary>
internal sealed class SkillsRenameCommand : AsyncCommand<SkillsRenameCommand.Settings>
{
    private readonly ISkillChangeService _changes;
    private readonly IHarnessCatalog _catalog;

    public SkillsRenameCommand(ISkillChangeService changes, IHarnessCatalog catalog)
    {
        _changes = changes;
        _catalog = catalog;
    }

    public sealed class Settings : SkillChangeSettings
    {
        [CommandArgument(0, "[OLD]")]
        [Description("The registry skill's exact current name; with --id, the name it takes.")]
        public string OldName { get; init; } = "";

        [CommandArgument(1, "[NEW]")]
        [Description("The name it takes. Not given with --id.")]
        public string NewName { get; init; } = "";

        /// <summary>The name it takes: the second argument, or with <c>--id</c> the only one.</summary>
        public string Renamed => Id is null ? NewName : OldName;

        public override ValidationResult Validate() =>
            Id is not null
                ? string.IsNullOrWhiteSpace(OldName) || !string.IsNullOrWhiteSpace(NewName)
                    ? ValidationResult.Error("With --id, give only the new name: `protostar skills rename --id <ID> <NEW>`.")
                    : ResourceId.Validate(Id, "", "skill", "protostar skills list --json")
                : string.IsNullOrWhiteSpace(OldName) || string.IsNullOrWhiteSpace(NewName)
                    ? ValidationResult.Error("Give the skill's name and the name it takes, or --id and the name it takes.")
                    : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var found = await Waiting.ForAsync($"Looking for the skill on {Waiting.Registry(settings.Registry)}", () => _changes.FindAsync(settings.Target(settings.OldName, RegistryCapability.SkillRename) with { Changes = true }, cancellation));
        if (SkillChangePresenter.RenderFindFailure(found, _catalog) is { } failed)
            return failed;
        return SkillChangePresenter.RenderRename(await Waiting.ForAsync($"Renaming the skill on {Waiting.Registry(settings.Registry)}", () => _changes.RenameAsync(found.Target!, settings.Renamed, cancellation)));
    }
}

/// <summary>
/// <c>protostar skills dismiss &lt;name&gt;</c>: keeps this machine's copy of a skill deleted or renamed in the registry
/// here as it is, unsynced, and stops listing it as a decision. Changes no file and nothing in the registry.
/// </summary>
internal sealed class SkillsDismissCommand : AsyncCommand<SkillsDismissCommand.Settings>
{
    private readonly ISkillPullService _pull;
    private readonly IHarnessCatalog _catalog;

    public SkillsDismissCommand(ISkillPullService pull, IHarnessCatalog catalog)
    {
        _pull = pull;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NAME>")]
        [Description("The local copy's skill name, as `protostar skills list` lists it under \"gone from the registry\".")]
        public string[] Names { get; init; } = [];

        [CommandOption("-H|--harness <ID>")]
        [Description("Only this harness's copies.")]
        public string? Harness { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root (testing or a non-default location).")]
        public string? HarnessHome { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("The folder whose project skills count too. Defaults to the current directory.")]
        public string? Project { get; init; }

        [CommandOption("--personal-only|--global-only")]
        [Description("Only personal skills.")]
        public bool GlobalOnly { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
        public string? Registry { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new SkillPullRequest(settings.Names, settings.Harness, settings.HarnessHome, settings.Registry,
            ProjectStart: settings.GlobalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory());
        return SkillPullPresenter.RenderDismiss(await Waiting.ForAsync($"Checking the skill with {Waiting.Registry(settings.Registry)}", () => _pull.DismissAsync(request, cancellation)), _catalog);
    }
}
