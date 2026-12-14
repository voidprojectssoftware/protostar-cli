using Protostar.Cli.Registry;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Memory;

/// <summary>The console face of <c>memories move</c>.</summary>
/// <remarks>Prints ids, paths and project names, never the file's content.</remarks>
internal static class MemoryMovePresenter
{
    /// <summary>Renders how the move ended and returns the exit code: 0 when the file moved or merged, 1 otherwise.</summary>
    public static int Render(MemoryMoveResult result, IHarnessCatalog catalog)
    {
        var request = result.Request;
        var answer = result.Answer;
        switch (result.Outcome)
        {
            case MemoryMoveOutcome.Moved:
                Theme.Line(
                    $"{Theme.Done}Moved {Markup.Escape(answer!.From?.Path ?? answer.Path)} from {Project(answer.From?.ProjectName)} to " +
                    $"{Project(answer.ProjectName)}{(answer.From?.Path is { } was && was != answer.Path ? $" as {Markup.Escape(answer.Path)}" : "")}, " +
                    $"with its versions. Its id is still [{Theme.Muted}]{answer.Id}[/].");
                After(answer);
                return 0;

            case MemoryMoveOutcome.Merged:
                Theme.Line(
                    $"{Theme.Done}Merged {Markup.Escape(answer!.From?.Path ?? "the file")} from {Project(answer.From?.ProjectName)} into " +
                    $"{Markup.Escape(answer.Path)} in {Project(answer.ProjectName)} [{Theme.Muted}]({answer.Id})[/], which keeps the versions of both. " +
                    $"[{Theme.Muted}]{request.Id}[/] reads it now.");
                AnsiConsole.MarkupLine(
                    "The text was not merged: the copy changed last is the file's content, and the other is one of its versions. " +
                    $"Tidy it by hand with {Markup.Escape($"`protostar memories edit --id {answer.Id}`")}.");
                After(answer);
                return 0;

            case MemoryMoveOutcome.PathTaken:
                // The registry's words name the file in the way and say nothing moved.
                Theme.Line($"[{Theme.Fail}]{Markup.Escape(result.Detail ?? "Not moved: the project already has a file at that path.")}[/]");
                AnsiConsole.MarkupLine(
                    $"Add {Markup.Escape("--merge")} to merge the two into that file, keeping every version of both, or give this one " +
                    $"another name with {Markup.Escape("--path <PATH>")}.");
                return 1;

            case MemoryMoveOutcome.Refused:
                Theme.Line($"[{Theme.Fail}]Not moved: {Markup.Escape(result.Detail ?? "the registry refused the move.")}[/]");
                return 1;

            default:
                AnsiConsole.MarkupLine(
                    $"[{Theme.Fail}]{Markup.Escape(SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) ?? result.Detail ?? "The move failed.")}[/]");
                return 1;
        }
    }

    private static string Project(string? name) => $"[{Theme.Accent}]{Markup.Escape(name ?? "its project")}[/]";

    private static void After(MemoryMoveAnswer answer) =>
        AnsiConsole.MarkupLine(
            $"[{Theme.Muted}]Each machine's next `protostar memories pull` brings it to the checkouts of {Markup.Escape(answer.ProjectName)}, and " +
            $"removes the copy in {Markup.Escape(answer.From?.ProjectName ?? "the old project")}'s checkouts, or keeps it where it was changed. " +
            $"{MemoryIndex.FileName} was not changed in either project.[/]");
}
