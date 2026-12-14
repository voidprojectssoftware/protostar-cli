using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Memory;

/// <summary>The console face of <c>memories delete</c>: the question, and how it ended.</summary>
/// <remarks>Prints paths and counts, never the file's content, which may hold a secret.</remarks>
internal static class MemoryDeletePresenter
{
    /// <summary>Asks before the delete, as every delete does (ADR 0002); returns the exit code to stop with, or <c>null</c> to go ahead.</summary>
    /// <remarks>
    /// The question names the file, its project, how many versions go and what stays on this machine. Without a terminal
    /// and without <c>--yes</c> nothing changes and the exit code is 1; a "no" at the terminal is 0.
    /// </remarks>
    public static int? Confirm(MemoryDeleteTarget target, bool yes, bool inputRedirected)
    {
        var request = target.Request;
        var path = Markup.Escape(request.Path);
        var project = $"[{Theme.Accent}]{Markup.Escape(target.ProjectName)}[/]";
        var registry = $"[{Theme.Muted}]{Markup.Escape(target.Registry.Authority)}[/]";
        PlanView view;
        if (request.AllVersions)
        {
            view = new PlanView($"This erases {path} in {project} from {registry}, for every machine.")
                .Group("From the registry", new PlanItem(Versions(target.Versions), "nothing of it stays, and it cannot be undone"))
                .Note("No machine can back it up again. Creating it with `protostar memories create` starts it afresh.");
        }
        else
        {
            view = new PlanView($"This deletes {path} in {project} from {registry} for every machine.")
                .Group("From the registry", new PlanItem("the file", "an edit on any machine brings it back"),
                    new PlanItem(Versions(target.Versions), $"{(target.Versions == 1 ? "stays" : "stay")}, and one is read with " +
                        Markup.Escape(ShellWord.Inline(ShowCommand(request.Path, request.Project, target.Versions)))),
                    new PlanItem($"[{Theme.Warn}]a secret in it[/]", "stays too. To erase every version instead, add --all-versions."));
        }

        view.Group("On this machine", target.CopiesHere.Select(copy =>
            new PlanItem(PlanView.Path(copy), request.AllVersions ? "kept; remove it yourself if it holds a secret" : "kept")));
        view.Note($"No machine's local file is deleted: only the registry's copy {(request.AllVersions ? "goes" : "is marked deleted")}.");

        if (yes)
        {
            view.Print();
            return null;
        }
        if (inputRedirected)
        {
            view.Print();
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not deleted: confirmation is needed and {Terminal.WhyNotAsked}. Pass --yes to delete without asking.[/]");
            return 1;
        }

        if (view.Ask(request.AllVersions ? $"Erase {path} with {Versions(target.Versions)}?" : $"Delete {path}?", yesByDefault: false))
            return null;
        AnsiConsole.MarkupLine("Not deleted.");
        return 0;
    }

    /// <summary>Renders how the delete ended and returns the exit code: 0 when the file is deleted (now or already), 1 otherwise.</summary>
    /// <param name="json"><c>--json</c>: one object, or the error object.</param>
    public static int Render(MemoryDeleteResult result, IHarnessCatalog catalog, bool json = false)
    {
        if (json)
            return RenderJson(result, catalog);

        var path = Markup.Escape(result.Path);
        var project = $"[{Theme.Accent}]{Markup.Escape(result.ProjectName ?? "the project")}[/]";
        switch (result.Outcome)
        {
            case MemoryDeleteOutcome.Deleted:
                Theme.Line($"{Theme.Done}Deleted {path} in {project} for every machine. Its {Versions(result.Versions)} {(result.Versions == 1 ? "is" : "are")} kept.");
                Theme.Line($"  Read the last with {Markup.Escape(ShellWord.Inline(ShowCommand(result.Path, result.Project, result.Versions)))}.");
                Untouched(result);
                return 0;

            case MemoryDeleteOutcome.Erased:
                Theme.Line($"{Theme.Done}Erased {path} in {project} with {Versions(result.Versions)}. Nothing of it is left in the registry.");
                Untouched(result);
                return 0;

            case MemoryDeleteOutcome.AlreadyDone:
                Theme.Line($"{Theme.Done}{path} in {project} is already {(result.Erased ? "erased" : "deleted")}. Nothing changed.");
                if (!result.Erased)
                    Theme.Line("  To erase its versions too, add --all-versions.");
                return 0;

            case MemoryDeleteOutcome.NotFound or MemoryDeleteOutcome.Ambiguous:
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(result.Outcome == MemoryDeleteOutcome.Ambiguous
                    ? "That name matches more than one project with memory. Give its id with --project."
                    : $"{result.Detail ?? $"No memory file {result.Path}."} Run `protostar memories list` to see your files.")}[/]");
                foreach (var p in result.Candidates)
                    Theme.Line($"  {p.ProjectId}  {Markup.Escape(p.ProjectName)}");
                return 1;

            default:
                var message = SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) ?? result.Detail ?? "The file was not deleted.";
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not deleted: {Markup.Escape(message)}[/]");
                return 1;
        }
    }

    // The --json face of Render: what happened to the file, with this machine's copies, which a delete never touches.
    private static int RenderJson(MemoryDeleteResult result, IHarnessCatalog catalog)
    {
        var outcome = result.Outcome switch
        {
            MemoryDeleteOutcome.Deleted => "deleted",
            MemoryDeleteOutcome.Erased => "erased",
            MemoryDeleteOutcome.AlreadyDone => result.Erased ? "alreadyErased" : "alreadyDeleted",
            _ => null,
        };
        if (outcome is null)
        {
            var projects = result.Candidates.Count > 0 ? MemoryJson.Projects(result.Candidates) : null;
            return result.Outcome switch
            {
                MemoryDeleteOutcome.Ambiguous => SessionsJson.Error(MemoryJson.AmbiguousProject, "That name matches more than one project with memory. Give its id with --project.", extra: projects),
                MemoryDeleteOutcome.NotFound => SessionsJson.Error(SessionsJson.NotFound, result.Detail ?? $"No memory file {result.Path}.", extra: projects),
                _ => SessionsJson.Error(
                    SessionsJson.Code(result.Failure) ?? "refused",
                    $"Not deleted: {SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) ?? result.Detail ?? "the registry gave no reason."}"),
            };
        }

        var record = new JsonObject { ["type"] = "memory", ["path"] = result.Path, ["outcome"] = outcome, ["versions"] = result.Versions };
        if (result.ProjectName is { } project)
            record["project"] = project;
        record["copiesHere"] = new JsonArray([.. result.CopiesHere.Select(c => (JsonNode)c)]);
        SessionsJson.WriteObject(record);
        return 0;
    }

    private static void Untouched(MemoryDeleteResult result)
    {
        foreach (var copy in result.CopiesHere)
            Theme.Line($"  [{Theme.Muted}]This machine's copy is untouched: {Markup.Escape(copy)}[/]");
        if (result.CopiesHere.Count == 0)
            Theme.Line($"  [{Theme.Muted}]No local file was touched.[/]");
    }

    // The project is named only when the command named one, so the line runs from wherever the delete did.
    private static FormattableString ShowCommand(string path, string project, int version) =>
        project == "." ? (FormattableString)$"protostar memories show {path} --version {version}" : $"protostar memories show {path} --project {project} --version {version}";

    private static string Versions(int count) => count == 1 ? "1 version" : $"{count} versions";
}
