using Protostar.Cli.Harness;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Memory;

/// <summary>The console face of <c>memory create</c> and <c>memory edit</c>.</summary>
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
                        : $"{(create ? "Created" : "Saved")} {path} in [{Theme.Accent}]{project}[/] as version {result.Version}."));
                foreach (var file in result.Updated)
                    Theme.Line($"  Updated this machine's copy [{Theme.Muted}]{Markup.Escape(file)}[/]");
                foreach (var (file, reason) in result.NotUpdated)
                    Theme.Line($"  [{Theme.Warn}]Left[/] [{Theme.Muted}]{Markup.Escape(file)}[/]: {Markup.Escape(reason)}. `protostar memory pull` brings it level.");
                if (create && result.Path != MemoryIndex.FileName)
                    Theme.Line($"  MEMORY.md does not list it yet. Add a line for it with `protostar memory edit {MemoryIndex.FileName}`.");
                return 0;

            case MemoryChangeOutcome.NothingChanged:
                Theme.Line($"{Theme.Done}{(create ? $"{path} was left empty, so it was not created." : $"No change to {path}, so nothing was sent.")}");
                return 0;

            case MemoryChangeOutcome.LocalChanges:
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]This machine has changes to {path} that are not backed up yet:[/]");
                foreach (var file in result.Blocked)
                    Theme.Line($"  [{Theme.Muted}]{Markup.Escape(file)}[/]");
                Theme.Line($"  Back them up with `protostar memory push`, or drop them, then {(create ? "create" : "edit")} it again. Nothing was opened or sent.");
                return 1;

            case MemoryChangeOutcome.Stale:
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]{path} changed in the registry while you edited it; it is at version {result.Version} now. Nothing was stored.[/]");
                Kept(result);
                Theme.Line($"  Run `protostar memory pull`, then `protostar memory edit {result.Path}` again.");
                return 1;

            case MemoryChangeOutcome.Exists:
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]{path} already exists in {project}, at version {result.Version}. Nothing was stored.[/]");
                Kept(result);
                Theme.Line($"  Change it with `protostar memory edit {result.Path}`.");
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

    /// <summary>Says that there is no terminal to open an editor in, and returns the exit code.</summary>
    public static int NoTerminal()
    {
        AnsiConsole.MarkupLine($"[{Theme.Fail}]There is no terminal to open an editor in. Give the content with --from FILE, or --from - for standard input.[/]");
        return 1;
    }

    /// <summary>Says that the <c>--from</c> file could not be read, and returns the exit code.</summary>
    public static int FromUnreadable(string from, string reason)
    {
        Theme.Line($"[{Theme.Fail}]Could not read {Markup.Escape(from)}: {Markup.Escape(reason)}[/]");
        return 1;
    }

    private static void Kept(MemoryChangeResult result)
    {
        if (result.KeptAt is { } kept)
            Theme.Line($"  Your edit is kept at [{Theme.Muted}]{Markup.Escape(kept)}[/]");
    }
}
