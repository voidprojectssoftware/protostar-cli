using System.Text.Json.Nodes;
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
                AnsiConsole.MarkupLine("The text was not merged. The copy changed last is the live content. The other is kept as a version.");
                AnsiConsole.MarkupLine($"Tidy it with {Markup.Escape($"`protostar memories edit --id {answer.Id}`")}.");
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

    /// <summary>Prints how the move ended as one JSON object, or the error object, and returns the exit code as <see cref="Render"/> does.</summary>
    /// <remarks>A path already taken is <c>refused</c> with <c>takenBy</c>, the id of the file in the way.</remarks>
    public static int RenderJson(MemoryMoveResult result, IHarnessCatalog catalog)
    {
        switch (result.Outcome)
        {
            case MemoryMoveOutcome.Moved or MemoryMoveOutcome.Merged:
                SessionsJson.WriteObject(MemoryJson.MoveRecord(result));
                return 0;

            case MemoryMoveOutcome.PathTaken:
                return SessionsJson.Error(
                    Refused, result.Detail ?? "Not moved: the project already has a file at that path. Add --merge, or give it another --path.",
                    extra: result.Answer?.TakenBy is { } taken ? new JsonObject { ["takenBy"] = taken } : null);

            case MemoryMoveOutcome.Refused:
                return SessionsJson.Error(Refused, $"Not moved: {result.Detail ?? "the registry refused the move."}");

            default:
                return SessionsJson.Error(
                    SessionsJson.Code(result.Failure) ?? Refused,
                    SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) ?? result.Detail ?? "The move failed.");
        }
    }

    private const string Refused = "refused";

    private static string Project(string? name) => $"[{Theme.Accent}]{Markup.Escape(name ?? "its project")}[/]";

    private static void After(MemoryMoveAnswer answer) =>
        AnsiConsole.MarkupLine(
            $"[{Theme.Muted}]Each machine's next `protostar memories pull` brings it to {Markup.Escape(answer.ProjectName)}. " +
            $"It leaves {Markup.Escape(answer.From?.ProjectName ?? "the old project")}, except where it was changed. " +
            $"{MemoryIndex.FileName} is unchanged in both projects.[/]");
}
