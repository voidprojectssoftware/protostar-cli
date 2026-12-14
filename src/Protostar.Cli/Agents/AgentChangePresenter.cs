using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Spectre.Console;

namespace Protostar.Cli.Agents;

/// <summary>The console face of <see cref="IAgentChangeService"/>: what a delete or rename found, the delete confirmation, and what happened.</summary>
internal static class AgentChangePresenter
{
    /// <summary>Prints why the agent could not be found and returns the exit code, or returns <c>null</c> when it was found.</summary>
    public static int? RenderFindFailure(AgentTargetResult result, IHarnessCatalog catalog)
    {
        if (result.Failure == AgentPullRunFailure.None)
            return null;

        var message = result.Failure is AgentPullRunFailure.AgentNotFound or AgentPullRunFailure.Ambiguous
            ? result.Detail ?? "No such agent."
            : AgentPullPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog);
        AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message ?? "Failed.")}[/]");
        return 1;
    }

    /// <summary>Prints why the agent could not be found as the error object and returns the exit code, or returns <c>null</c> when it was found.</summary>
    public static int? FindFailureJson(AgentTargetResult result, IHarnessCatalog catalog) => AgentJson.Code(result.Failure) is { } code
        ? SessionsJson.Error(code, result.Failure is AgentPullRunFailure.AgentNotFound or AgentPullRunFailure.Ambiguous
            ? result.Detail ?? "No such agent."
            : AgentPullPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) ?? "Failed.")
        : null;

    /// <summary>Prints <c>agents delete --json</c> and returns the exit code: the delete record, or the error object <c>refused</c>.</summary>
    /// <param name="removed">The files <c>--local</c> removed, or tried to; empty without it.</param>
    public static int RenderDeleteJson(AgentDeleteResult result, IReadOnlyList<(string Path, string? Error)> removed)
    {
        var agent = result.Target.Agent;
        return result.Error is { } error
            ? SessionsJson.Error(SkillChangePresenter.Refused, $"Not deleted: {error}")
            : SkillChangePresenter.DeleteRecord("agent", agent.Name, agent.Id, agent.ProjectId, agent.ProjectName, [.. result.Target.Copies.Select(c => (c.Path, c.HasLocalChanges))], removed);
    }

    /// <summary>Shows what a delete would remove and asks to go ahead; returns <c>null</c> to go ahead, otherwise the exit code.</summary>
    /// <param name="target">The agent to delete.</param>
    /// <param name="yes"><c>--yes</c>: go ahead without asking.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <remarks>
    /// With <c>--yes</c> it shows nothing: the choice is made. Without it and with no terminal to ask on, it refuses rather than
    /// waiting for an answer that never comes.
    /// </remarks>
    public static int? ConfirmDelete(AgentTarget target, bool yes, bool inputRedirected, bool? local = null)
    {
        if (yes)
            return null;
        var view = Skills.SkillChangePresenter.DeleteView($"the {Describe(target)}", Authority(target.Registry), target.Agent.Version - target.Agent.FirstVersion + 1,
            target.Copies.Select(c => (c.Path, c.HasLocalChanges)), Skills.SkillChangePresenter.LocalFiles(local, asked: !inputRedirected && target.Copies.Any(c => !c.HasLocalChanges), "file"));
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

    /// <summary>Renders a delete and returns the exit code: 0 when the agent is gone, 1 when the registry refused.</summary>
    /// <param name="result">The delete.</param>
    /// <param name="yes"><c>--yes</c>: one line, as the user already knows what a delete does.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so <see cref="AskToRemoveCopies"/> will not ask.</param>
    public static int RenderDelete(AgentDeleteResult result, bool yes = false, bool inputRedirected = true, bool? local = null)
    {
        // With --local the removed copies are named next, so only the delete is said here.
        var brief = yes || local == true;
        if (result.Error is { } error)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not deleted: {Markup.Escape(error)}[/]");
            return 1;
        }

        var target = result.Target;
        var kept = target.Copies.Count switch
        {
            0 => "",
            1 => " This machine's file is kept. Pass --local to remove it with the delete.",
            var n => $" This machine's {n} files are kept. Pass --local to remove them with the delete.",
        };
        AnsiConsole.MarkupLine($"Deleted the {Describe(target)} and its versions from [{Theme.Muted}]{Markup.Escape(Authority(target.Registry))}[/].{(brief && local != true ? kept : "")}");
        if (brief)
            return 0;
        if (Offered(result, yes, inputRedirected, local).Count == 0)
        {
            AnsiConsole.MarkupLine(target.Copies.Count == 0
                ? $"[{Theme.Muted}]No local file was touched.[/]"
            : $"Local {(target.Copies.Count == 1 ? "file is" : "files are")} untouched: {Markup.Escape(string.Join(", ", target.Copies.Select(c => c.Path)))}. " +
              $"Remove {(target.Copies.Count == 1 ? "it" : "them")} if you no longer want the agent; {Paste($"protostar agents push {target.Agent.Name} --force")} restores it on purpose.");
        }

        AnsiConsole.MarkupLine($"[{Theme.Muted}]The registry remembers the delete, so a push or the capture hook here or on another machine does not upload it again, " +
            "and no other machine's file is deleted: `protostar agents list` there lists its copy as gone from the registry.[/]");
        return 0;
    }

    /// <summary>After a delete, asks whether to remove this machine's files too (default no); returns the copies to remove.</summary>
    /// <param name="result">The delete.</param>
    /// <param name="yes"><c>--yes</c>: nothing is asked and nothing more removed, as a script did not ask for it.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <remarks>A copy with changes never pushed is not offered: its changes exist nowhere else.</remarks>
    /// <param name="local"><c>--local</c> (true) removes them without asking, <c>--keep-local</c> (false) keeps them; <c>null</c> asks.</param>
    public static IReadOnlyList<LocalAgentCopy> AskToRemoveCopies(AgentDeleteResult result, bool yes, bool inputRedirected, bool? local = null)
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
            ? $"Also remove this machine's file {Markup.Escape(offered[0].Path)}?"
            : $"Also remove this machine's {offered.Count} files ({Markup.Escape(string.Join(", ", offered.Select(c => c.Path)))})?";
        return Terminal.Confirm(question, safeDefault: false) ? offered : [];
    }

    // The files a delete offers to remove: those with nothing unpushed, when there is a terminal to ask on and no --yes.
    private static List<LocalAgentCopy> Offered(AgentDeleteResult result, bool yes, bool inputRedirected, bool? local) =>
        result.Error is not null || yes || inputRedirected || local is not null ? [] : result.Target.Copies.Where(c => !c.HasLocalChanges).ToList();

    /// <summary>Renders a rename and returns the exit code: 0 when renamed (or already so named), 1 when refused.</summary>
    public static int RenderRename(AgentRenameResult result)
    {
        var target = result.Target;
        if (result.Edited.Count > 0)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not renamed: this machine has {(result.Edited.Count == 1 ? "a copy" : "copies")} of the {Describe(target)} with changes that were never pushed:[/]");
            foreach (var copy in result.Edited)
                AnsiConsole.MarkupLine($"  {Markup.Escape(copy.Path)}");
            AnsiConsole.MarkupLine($"Push the changes first with {Paste($"protostar agents push {target.Agent.Name}")} (or drop them with {Paste($"protostar agents pull {target.Agent.Name} --force")}), then rename again.");
            return 1;
        }

        if (result.Error is { } error)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not renamed: {Markup.Escape(error)}[/]");
            return 1;
        }

        if (result.NewName == target.Agent.Name)
        {
            AnsiConsole.MarkupLine($"The {Describe(target)} already has that name. Nothing changed.");
            return 0;
        }

        AnsiConsole.MarkupLine($"Renamed the {Describe(target)} to [bold]{Markup.Escape(result.NewName!)}[/] in [{Theme.Muted}]{Markup.Escape(Authority(target.Registry))}[/]. Its version history came with it.");
        foreach (var copy in result.Copies)
        {
            AnsiConsole.MarkupLine(copy switch
            {
                { AlreadyNamed: true, Edited: true } =>
                    $"Local copy already named so, recorded under the new name: {Markup.Escape(copy.Path)}. [{Theme.Warn}]It has other changes not backed up yet:[/] " +
                    $"{Paste($"protostar agents push {result.NewName!}")} backs them up (the capture hook does too, at the end of a session).",
                { AlreadyNamed: true } => $"Local copy already named so, recorded under the new name: {Markup.Escape(copy.MovedTo ?? copy.Path)}",
                { MovedTo: { } moved } => $"Local copy renamed and moved: {Markup.Escape(copy.Path)} is now {Markup.Escape(moved)}",
                { Renamed: true } => $"Local copy renamed here (its `name:` line): {Markup.Escape(copy.Path)}",
                _ => $"[{Theme.Warn}]Local copy not renamed: {Markup.Escape(copy.Path)} ({Markup.Escape(copy.Note ?? "no reason given")})[/]",
            });
            if (copy.StayedBecause is { } why)
                AnsiConsole.MarkupLine($"  [{Theme.Warn}]The file keeps its old name: {Markup.Escape(why)}.[/]");
        }
        if (result.Copies.Count == 0)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]This machine has no copy of it.[/]");
        AnsiConsole.MarkupLine($"[{Theme.Muted}]The registry remembers the old name, so other machines do not push it back. Their next `protostar agents pull` (or setup) " +
            "renames an unedited copy to match; a copy edited there is kept and reported.[/]");
        return result.Copies.All(c => c.Renamed) ? 0 : 1;
    }

    private static string Describe(AgentTarget target) =>
        target.Agent.ProjectId is null
            ? $"personal agent [bold]{Markup.Escape(target.Agent.Name)}[/]"
            : $"agent [bold]{Markup.Escape(target.Agent.Name)}[/] of project [bold]{Markup.Escape(target.Agent.ProjectName ?? target.Agent.ProjectId.ToString()!)}[/]";

    private static string Versions(int count) => count == 1 ? "with its only version" : $"with all {count} of its versions";

    private static string Authority(Uri registry) => registry.GetLeftPart(UriPartial.Authority);

    private static string Paste(FormattableString command) => Markup.Escape(ShellWord.Inline(command));
}
