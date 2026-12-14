using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Skills;

/// <summary>The console face of <see cref="ISkillChangeService"/>: what a delete or rename found, the delete confirmation, and what happened.</summary>
internal static class SkillChangePresenter
{
    /// <summary>Prints why the skill could not be found and returns the exit code, or returns <c>null</c> when it was found.</summary>
    public static int? RenderFindFailure(SkillTargetResult result, IHarnessCatalog catalog)
    {
        if (result.Failure is not (SkillPullRunFailure.SkillNotFound or SkillPullRunFailure.Ambiguous))
            return SkillPullPresenter.Failure(result.Failure, result.Detail, result.Registry, catalog);

        AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(result.Detail ?? "No such skill.")}[/]");
        return 1;
    }

    /// <summary>Prints why the skill could not be found as the error object and returns the exit code, or returns <c>null</c> when it was found.</summary>
    public static int? FindFailureJson(SkillTargetResult result, IHarnessCatalog catalog) => SkillJson.Code(result.Failure) is { } code
        ? SessionsJson.Error(code, result.Failure is SkillPullRunFailure.SkillNotFound or SkillPullRunFailure.Ambiguous
            ? result.Detail ?? "No such skill."
            : SkillPullPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) ?? "Failed.")
        : null;

    /// <summary>Prints <c>skills delete --json</c> and returns the exit code: the delete record, or the error object <c>refused</c>.</summary>
    /// <param name="removed">The copies <c>--local</c> removed, or tried to; empty without it.</param>
    public static int RenderDeleteJson(SkillDeleteResult result, IReadOnlyList<(string Path, string? Error)> removed)
    {
        var skill = result.Target.Skill;
        return result.Error is { } error
            ? SessionsJson.Error(Refused, $"Not deleted: {error}")
            : DeleteRecord("skill", skill.Name, skill.Id, skill.ProjectId, skill.ProjectName, [.. result.Target.Copies.Select(c => (c.Path, c.HasLocalChanges))], removed);
    }

    /// <summary>Prints the record of a delete under <c>--json</c> and returns the exit code: 1 when a copy could not be removed.</summary>
    /// <remarks>Shared by <c>skills delete</c> and <c>agents delete</c>: <c>type</c> says which, and the rest is the same.</remarks>
    internal static int DeleteRecord(
        string type, string name, Guid? id, Guid? projectId, string? project, IReadOnlyList<(string Path, bool HasLocalChanges)> copies,
        IReadOnlyList<(string Path, string? Error)> removed)
    {
        var record = new JsonObject { ["type"] = type, ["name"] = name };
        if (id is { } registryId)
            record["id"] = registryId.ToString();
        if (projectId is { } owner)
            record["projectId"] = owner.ToString();
        if (project is not null)
            record["project"] = project;
        var listed = new JsonArray();
        foreach (var (path, hasLocalChanges) in copies)
        {
            var outcome = removed.FirstOrDefault(r => r.Path == path);
            var copy = new JsonObject { ["path"] = path, ["removed"] = outcome.Path is not null && outcome.Error is null };
            if (hasLocalChanges)
                copy["unpushedChanges"] = true;
            if (outcome.Error is { } error)
                copy["error"] = error;
            listed.Add(copy);
        }
        record["copies"] = listed;
        SessionsJson.WriteObject(record);
        return removed.Any(r => r.Error is not null) ? 1 : 0;
    }

    /// <summary>The error code of a delete the registry refused.</summary>
    internal const string Refused = "refused";

    /// <summary>Shows what a delete would remove and asks to go ahead; returns <c>null</c> to go ahead, otherwise the exit code.</summary>
    /// <param name="target">The skill to delete.</param>
    /// <param name="yes"><c>--yes</c>: go ahead without asking.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <remarks>
    /// With <c>--yes</c> it shows nothing: the choice is made. Without it and with no terminal to ask on, it refuses rather than
    /// waiting for an answer that never comes.
    /// </remarks>
    public static int? ConfirmDelete(SkillTarget target, bool yes, bool inputRedirected, bool? local = null)
    {
        if (yes)
            return null;
        var view = DeleteView($"the {Describe(target)}", Authority(target.Registry), target.Skill.Version,
            target.Copies.Select(c => (c.Path, c.HasLocalChanges)), LocalFiles(local, asked: !inputRedirected && target.Copies.Any(c => !c.HasLocalChanges), "copy"));
        if (inputRedirected)
        {
            view.Print();
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not deleted: confirmation is needed and {Terminal.WhyNotAsked}. Pass --yes to delete without asking.[/]");
            return 1;
        }

        if (view.Ask($"Delete the {Describe(target)}?", yesByDefault: false))
            return null;
        AnsiConsole.MarkupLine("Not deleted.");
        return 0;
    }

    /// <summary>What deleting a skill or an agent does, as a plan: the versions that go from the registry, and this machine's copies.</summary>
    /// <param name="what">Markup: "the personal skill money-math".</param>
    /// <param name="registry">The registry it goes from.</param>
    /// <param name="versions">How many versions go with it.</param>
    /// <param name="copies">This machine's copies, and whether each has changes never pushed.</param>
    /// <param name="localFiles">What happens to them, as <see cref="LocalFiles"/> says it.</param>
    internal static PlanView DeleteView(string what, string registry, int versions, IEnumerable<(string Path, bool Changed)> copies, string localFiles)
    {
        var view = new PlanView($"This deletes {what} from [{Theme.Muted}]{Markup.Escape(registry)}[/].")
            .Group("From the registry", new PlanItem(versions == 1 ? "its only version" : $"all {versions} versions", "for every machine. It cannot be undone."))
            .Group("On this machine", copies.Select(c => c.Changed
                ? new PlanItem(PlanView.Path(c.Path), $"[{Theme.Warn}]has changes that were never pushed[/]")
                : new PlanItem(PlanView.Path(c.Path))));
        return copies.Any() ? view.Note(Markup.Escape(localFiles)) : view;
    }

    /// <summary>Renders a delete and returns the exit code: 0 when the skill is gone, 1 when the registry refused.</summary>
    /// <param name="result">The delete.</param>
    /// <param name="yes"><c>--yes</c>: one line, as the user already knows what a delete does.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so <see cref="AskToRemoveCopies"/> will not ask.</param>
    public static int RenderDelete(SkillDeleteResult result, bool yes = false, bool inputRedirected = true, bool? local = null)
    {
        // With --local the removed copies are named next, so only the delete is said here.
        var brief = yes || local == true;
        if (result.Error is { } error)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not deleted: {Markup.Escape(error)}[/]");
            return 1;
        }

        var kept = result.Target.Copies.Count switch
        {
            0 => "",
            1 => " This machine's copy is kept. Pass --local to remove it with the delete.",
            var n => $" This machine's {n} copies are kept. Pass --local to remove them with the delete.",
        };
        AnsiConsole.MarkupLine($"Deleted the {Describe(result.Target)} and its versions from [{Theme.Muted}]{Markup.Escape(Authority(result.Target.Registry))}[/].{(brief && local != true ? kept : "")}");
        if (brief)
            return 0;
        if (Offered(result, yes, inputRedirected, local).Count > 0)
        {
            // The question that follows is about the local copies, so only what the registry does is said here.
            AnsiConsole.MarkupLine($"[{Theme.Muted}]The registry remembers the delete. A push or setup, here or on another machine, will not upload it again.[/]");
            return 0;
        }

        AnsiConsole.MarkupLine(result.Target.Copies.Count == 0
            ? $"[{Theme.Muted}]No local copy was touched.[/]"
            : $"Local {(result.Target.Copies.Count == 1 ? "copy is" : "copies are")} untouched: {Markup.Escape(string.Join(", ", result.Target.Copies.Select(c => c.Path)))}. " +
              "The registry remembers the delete, so a push or setup here or on another machine does not upload it again: `protostar skills list` lists such copies as gone from the registry. " +
              "Remove a copy you no longer want; `protostar skills push NAME --force` restores it on purpose.");
        return 0;
    }

    /// <summary>After a delete, asks whether to remove this machine's copies too (default no); returns the copies to remove.</summary>
    /// <param name="result">The delete.</param>
    /// <param name="yes"><c>--yes</c>: nothing is asked and nothing more removed, as a script did not ask for it.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <remarks>A copy with changes never pushed is not offered: its changes exist nowhere else.</remarks>
    /// <param name="local"><c>--local</c> (true) removes them without asking, <c>--keep-local</c> (false) keeps them; <c>null</c> asks.</param>
    public static IReadOnlyList<LocalSkillCopy> AskToRemoveCopies(SkillDeleteResult result, bool yes, bool inputRedirected, bool? local = null)
    {
        if (local == true && result.Error is null)
        {
            foreach (var edited in result.Target.Copies.Where(c => c.HasLocalChanges))
                AnsiConsole.MarkupLine($"[{Theme.Warn}]Kept[/] {Markup.Escape(edited.Path)}: it has changes that were never pushed.");
            return [.. result.Target.Copies.Where(c => !c.HasLocalChanges)];
        }
        var offered = Offered(result, yes, inputRedirected, local);
        if (offered.Count == 0)
            return [];
        var question = offered.Count == 1
            ? $"Also remove this machine's copy at {Markup.Escape(offered[0].Path)}?"
            : $"Also remove this machine's {offered.Count} copies ({Markup.Escape(string.Join(", ", offered.Select(c => c.Path)))})?";
        return Terminal.Confirm(question, safeDefault: false) ? offered : [];
    }

    // The copies a delete offers to remove: those with nothing unpushed, when there is a terminal to ask on and no --yes.
    private static List<LocalSkillCopy> Offered(SkillDeleteResult result, bool yes, bool inputRedirected, bool? local) =>
        result.Error is not null || yes || inputRedirected || local is not null ? [] : result.Target.Copies.Where(c => !c.HasLocalChanges).ToList();

    /// <summary>What a delete does with this machine's copies, as its confirmation says it, in the words the delete commands' help uses.</summary>
    /// <param name="local"><c>--local</c> (true), <c>--keep-local</c> (false), or neither (<c>null</c>).</param>
    /// <param name="asked">Neither was given, and a terminal will be asked about a copy after the delete.</param>
    /// <param name="noun"><c>copy</c> for skills, <c>file</c> for agents.</param>
    /// <remarks>
    /// It said "local files are not deleted" even when the next question offered to delete them, while the help said a
    /// terminal is asked (council wave 3). A copy with changes never pushed is never offered, so it is always kept.
    /// </remarks>
    internal static string LocalFiles(bool? local, bool asked, string noun)
    {
        var plural = noun == "copy" ? "copies" : "files";
        return local switch
        {
            true => $"This machine's {plural} go too, apart from any with changes never pushed.",
            null when asked => $"Once it is deleted, you are asked whether this machine's {plural} go too. A {noun} with changes never pushed is kept.",
            _ => $"This machine's {plural} are kept: only the registry's copy goes.",
        };
    }

    /// <summary>Says which local copies were removed after a delete and returns the exit code: 1 when one could not be.</summary>
    public static int RenderRemovedCopies(IReadOnlyList<(string Path, string? Error)> removed)
    {
        foreach (var (path, error) in removed)
        {
            AnsiConsole.MarkupLine(error is null
                ? $"Removed {Markup.Escape(path)}."
                : $"[{Theme.Fail}]Could not remove {Markup.Escape(path)}: {Markup.Escape(error)}[/]");
        }

        return removed.Any(r => r.Error is not null) ? 1 : 0;
    }

    /// <summary>Renders a rename and returns the exit code: 0 when renamed, 1 when the registry refused or the follow-up push failed.</summary>
    public static int RenderRename(SkillRenameResult result)
    {
        var target = result.Target;
        if (result.Error is { } error)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not renamed: {Markup.Escape(error)}[/]");
            return 1;
        }

        if (result.NewName == target.Skill.Name)
        {
            AnsiConsole.MarkupLine($"The {Describe(target)} already has that name. Nothing changed.");
            return 0;
        }

        AnsiConsole.MarkupLine($"Renamed the {Describe(target)} to [bold]{Markup.Escape(result.NewName!)}[/] in [{Theme.Muted}]{Markup.Escape(Authority(target.Registry))}[/]. Its version history came with it.");

        var code = 0;
        if (result.Push is { } push)
        {
            if (push.Succeeded)
            {
                AnsiConsole.MarkupLine($"Its SKILL.md now names it [bold]{Markup.Escape(result.NewName!)}[/]: pushed as v{push.Version}.");
            }
            else
            {
                AnsiConsole.MarkupLine($"[{Theme.Warn}]Its SKILL.md still names it '{Markup.Escape(target.Skill.Name)}': pushing the renamed SKILL.md failed ({Markup.Escape(push.Message ?? "no reason given")}). Push a copy with the new name to finish.[/]");
                code = 1;
            }
        }

        foreach (var copy in result.Copies)
        {
            var moved = copy.Path != copy.OldPath ? $"{copy.OldPath} -> {copy.Path}" : copy.Path;
            var what = copy.ManifestRenamed ? "renamed here" : "kept its SKILL.md (it declares no name)";
            AnsiConsole.MarkupLine($"Local copy {what}: {Markup.Escape(moved)}" + (copy.Note is { } note ? $" [{Theme.Warn}]({Markup.Escape(note)})[/]" : ""));
        }
        if (result.Copies.Count == 0)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]This machine has no copy of it.[/]");
        AnsiConsole.MarkupLine($"[{Theme.Muted}]The registry remembers the old name, so other machines do not push it back. Their next `protostar skills pull` (or setup) renames an unedited copy to match; a copy edited there is kept and reported.[/]");
        return code;
    }

    private static string Describe(SkillTarget target) =>
        target.Skill.ProjectId is null
            ? $"personal skill [bold]{Markup.Escape(target.Skill.Name)}[/]"
            : $"skill [bold]{Markup.Escape(target.Skill.Name)}[/] of project [bold]{Markup.Escape(target.Skill.ProjectName ?? target.Skill.ProjectId.ToString()!)}[/]";

    private static string Versions(int count) => count == 1 ? "with its only version" : $"with all {count} of its versions";

    private static string Authority(Uri registry) => registry.GetLeftPart(UriPartial.Authority);
}
