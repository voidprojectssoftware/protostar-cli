using System.Text.Json.Nodes;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Projects;

/// <summary>Writes a <c>--project</c> the registry's lookup refused (capability <c>project-lookup</c>), with the projects it offered.</summary>
/// <remarks>
/// Shared by <c>sessions list</c> and <c>search</c>, so a refused <c>--project</c> reads the same wherever it is typed, and as
/// <c>memories show</c> gives one: the message, then each candidate's id, name and origin. In JSON the error object carries them as
/// <c>candidates</c>, each <c>{id, name, origin}</c>, as the registry sends them.
/// </remarks>
internal static class ProjectLookupPresenter
{
    /// <summary>Writes the refusal of <paramref name="project"/> and returns the exit code, 1.</summary>
    /// <param name="outcome"><see cref="NameLookupOutcome.Ambiguous"/> or <see cref="NameLookupOutcome.NotFound"/>.</param>
    public static int Render(NameLookupOutcome outcome, string project, IReadOnlyList<ProjectCandidate> candidates, bool json)
    {
        var (code, message) = outcome == NameLookupOutcome.Ambiguous
            ? (MemoryJson.AmbiguousProject, $"'{project}' matches more than one project. Give its name or id.")
            : (SessionsJson.NotFound, $"No project matches '{project}'. Run `protostar projects list` to see your projects.");
        if (json)
        {
            var listed = new JsonArray([.. candidates.Select(c => (JsonNode)new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["origin"] = c.Origin })]);
            return SessionsJson.Error(code, message, extra: candidates.Count > 0 ? new JsonObject { ["candidates"] = listed } : null);
        }

        AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
        foreach (var c in candidates)
            AnsiConsole.MarkupLine($"  {c.Id}  {Markup.Escape(c.Name)}" + (c.Origin is { Length: > 0 } origin && origin != c.Name ? $"  [{Theme.Muted}]{Markup.Escape(origin)}[/]" : ""));
        return 1;
    }
}
