using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Memory;

/// <summary>The console face of <c>memories create</c> and <c>memories edit</c>.</summary>
/// <remarks>Prints paths, versions and commands, never the file's content, which may hold a secret.</remarks>
internal static class MemoryChangePresenter
{
    /// <summary>Renders the result and returns the exit code: 0 when the file was stored or nothing needed sending, 1 otherwise.</summary>
    public static int Render(MemoryChangeResult result, bool create, IHarnessCatalog catalog)
    {
        var path = Markup.Escape(result.Path);
        var project = Markup.Escape(result.ProjectName ?? "the project");
        switch (result.Outcome)
        {
            case MemoryChangeOutcome.Written:
                Theme.Line(
                    $"{Theme.Done}" + (result.AlreadyStored
                        ? $"{path} in [{Theme.Accent}]{project}[/]: the registry already had this content, now current as version {result.Version}."
                        : $"{(create ? "Created" : "Saved")} {path} in [{Theme.Accent}]{project}[/] as version {result.Version}.") +
                    (result.Id is { } id ? $" [{Theme.Muted}]Its id is {id}.[/]" : ""));
                foreach (var file in result.Updated)
                    Theme.Line($"  Updated this machine's copy [{Theme.Muted}]{Markup.Escape(file)}[/]");
                foreach (var (file, reason) in result.NotUpdated)
                    Theme.Line($"  [{Theme.Warn}]Left[/] [{Theme.Muted}]{Markup.Escape(file)}[/]: {Markup.Escape(reason)}. `protostar memories pull` brings it level.");
                if (create && result.Path != MemoryIndex.FileName)
                    Theme.Line($"  MEMORY.md does not list it yet. Add a line for it with {Markup.Escape(ShellWord.Inline($"protostar memories edit {MemoryIndex.FileName}"))}.");
                return 0;

            case MemoryChangeOutcome.NothingChanged:
                Theme.Line($"{Theme.Done}{(create ? $"{path} was left empty, so it was not created." : $"No change to {path}, so nothing was sent.")}");
                return 0;

            case MemoryChangeOutcome.LocalChanges:
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]This machine has changes to {path} that are not backed up yet:[/]");
                foreach (var file in result.Blocked)
                    Theme.Line($"  [{Theme.Muted}]{Markup.Escape(file)}[/]");
                Theme.Line($"  Back them up with `protostar memories push`, or drop them, then {(create ? "create" : "edit")} it again. Nothing was opened or sent.");
                return 1;

            case MemoryChangeOutcome.Stale:
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]{path} changed in the registry while you edited it; it is at version {result.Version} now. Nothing was stored.[/]");
                Kept(result);
                Theme.Line($"  Run `protostar memories pull`, then {Markup.Escape(ShellWord.Inline($"protostar memories edit {result.Path}"))} again.");
                return 1;

            case MemoryChangeOutcome.Exists:
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]{path} already exists in {project}, at version {result.Version}. Nothing was stored.[/]");
                Kept(result);
                Theme.Line($"  Change it with {Markup.Escape(ShellWord.Inline($"protostar memories edit {result.Path}"))}.");
                return 1;

            case MemoryChangeOutcome.NotFound or MemoryChangeOutcome.Ambiguous:
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(result.Outcome == MemoryChangeOutcome.Ambiguous
                    ? "That name matches more than one project with memory. Give its id with --project."
                    : result.Detail ?? $"No memory file {result.Path}.")}[/]");
                foreach (var p in result.Candidates)
                    Theme.Line($"  {p.ProjectId}  {Markup.Escape(p.ProjectName)}");
                Kept(result);
                return 1;

            default:
                var message = SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) ?? result.Detail ?? "The file was not stored.";
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(message)}[/]");
                Kept(result);
                return 1;
        }
    }

    /// <summary>Prints the result as one JSON object, or the error object, and returns the exit code as <see cref="Render"/> does.</summary>
    /// <remarks>
    /// A file left on this machine with changes not pushed, an edit the registry moved past, and a create of a file it has are
    /// <c>refused</c>, with what the text names (<c>blocked</c>, <c>version</c>, <c>draft</c>). Never the file's content.
    /// </remarks>
    public static int RenderJson(MemoryChangeResult result, bool create, IHarnessCatalog catalog)
    {
        switch (result.Outcome)
        {
            case MemoryChangeOutcome.Written or MemoryChangeOutcome.NothingChanged:
                SessionsJson.WriteObject(MemoryJson.ChangeRecord(result, create));
                return 0;

            case MemoryChangeOutcome.LocalChanges:
                return SessionsJson.Error(
                    Refused, $"This machine has changes to {result.Path} that are not backed up yet. Back them up with `protostar memories push`, or drop them.",
                    extra: new JsonObject { ["blocked"] = new JsonArray([.. result.Blocked.Select(f => (JsonNode)f)]) });

            case MemoryChangeOutcome.Stale:
                return SessionsJson.Error(
                    Refused, $"{result.Path} changed in the registry since it was downloaded; it is at version {result.Version} now. Nothing was stored.",
                    extra: Kept(result, new JsonObject { ["version"] = result.Version }));

            case MemoryChangeOutcome.Exists:
                return SessionsJson.Error(
                    Refused, $"{result.Path} already exists in {result.ProjectName ?? "the project"}, at version {result.Version}. Change it with `protostar memories edit`.",
                    extra: Kept(result, new JsonObject { ["version"] = result.Version }));

            case MemoryChangeOutcome.Ambiguous:
                return SessionsJson.Error(
                    MemoryJson.AmbiguousProject, "That name matches more than one project with memory. Give its id with --project.",
                    extra: Kept(result, MemoryJson.Projects(result.Candidates)));

            case MemoryChangeOutcome.NotFound:
                return SessionsJson.Error(
                    SessionsJson.NotFound, result.Detail ?? $"No memory file {result.Path}.",
                    extra: Kept(result, result.Candidates.Count > 0 ? MemoryJson.Projects(result.Candidates) : new JsonObject()));

            case MemoryChangeOutcome.Unreadable or MemoryChangeOutcome.TooLarge:
                return SessionsJson.Error(SessionsJson.InvalidArgument, result.Detail ?? "The content could not be sent.", extra: Kept(result, new JsonObject()));

            default:
                return SessionsJson.Error(
                    SessionsJson.Code(result.Failure) ?? Refused,
                    SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) ?? result.Detail ?? "The file was not stored.",
                    extra: Kept(result, new JsonObject()));
        }
    }

    private const string Refused = "refused";

    // The error's fields, with draft: where the edit is kept, when it is.
    private static JsonObject? Kept(MemoryChangeResult result, JsonObject extra)
    {
        if (result.KeptAt is { } kept)
            extra["draft"] = kept;
        return extra.Count == 0 ? null : extra;
    }

    /// <summary>Says why the editor or <c>--from</c> gave nothing to send, and where the draft is when it holds work; returns the exit code.</summary>
    /// <remarks>The same words as for skills and agents, so the three read alike.</remarks>
    public static int RenderEditorProblem(string problem, string? draft) => Agents.AgentEditPresenter.RenderEditorProblem(problem, draft);

    private static void Kept(MemoryChangeResult result)
    {
        if (result.KeptAt is { } kept)
            Theme.Line($"  Your edit is kept at [{Theme.Muted}]{Markup.Escape(kept)}[/]");
    }
}
