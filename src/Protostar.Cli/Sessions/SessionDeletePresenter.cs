using Protostar.Cli.Harness;
using Spectre.Console;

namespace Protostar.Cli.Sessions;

/// <summary>Renders <c>protostar sessions delete</c>: the session found, the question, and what the delete did.</summary>
/// <remarks>
/// The question follows CLI ADR 0002: it names the session and what goes with it, says it cannot be undone, says whether
/// this machine keeps a transcript, and that earlier backups of the registry still hold it. <c>--yes</c> answers it only
/// with the session's full id, so a script cannot delete by a short prefix.
/// </remarks>
internal static class SessionDeletePresenter
{
    /// <summary>Renders why the session was not found or may not be deleted, and returns the exit code; <c>null</c> when it may.</summary>
    public static int? RenderFind(SessionDeleteTarget target, string id, IHarnessCatalog catalog)
    {
        if (SessionShowPresenter.RenderOpen(target.Opened, id, catalog, json: false) is { } exit)
            return exit;

        var refused = target.Refusal switch
        {
            SessionDeleteRefusal.Subagent =>
                $"Not deleted: {target.Session.Key} is a subagent, and a subagent is deleted with its session. Delete the session {target.Session.ParentKey} instead.",
            SessionDeleteRefusal.ReadOnlyToken => "Not deleted: the access token in use is read-only, so nothing can be deleted from here. " + Auth.AccessTokenPresenter.WriteAccess,
            _ => null,
        };
        if (refused is null)
            return null;
        AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(refused)}[/]");
        return 1;
    }

    /// <summary>Shows what the delete removes and asks; returns <c>null</c> to go ahead, or the exit code when it does not.</summary>
    /// <param name="id">The id as typed, which <paramref name="yes"/> needs to be the session's whole id.</param>
    public static int? Confirm(SessionDeleteTarget target, string id, bool yes, bool inputRedirected)
    {
        var session = target.Session;
        if (yes && !string.Equals(id, session.Key, StringComparison.OrdinalIgnoreCase))
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not deleted: --yes needs the session's full id, so a script never deletes by a short prefix.[/]");
            Theme.Line($"  protostar sessions delete {Markup.Escape(session.Key)} --yes");
            return 1;
        }

        AnsiConsole.MarkupLine(
            $"This deletes the session [{Theme.Accent}]{Markup.Escape(session.Key)}[/] from [{Theme.Muted}]{Markup.Escape(Authority(target))}[/] " +
            "for good, with its subagents, its search entries and its stored content. It cannot be undone.");
        Field("Title", session.Title ?? session.FirstPrompt ?? "(untitled)");
        Field("Project", session.Project ?? "(none)");
        Field("Machine", Machines.MachineLabels.For([])(session.MachineId, session.MachineName));
        Field("Active", $"{When(session.StartedAt)} to {When(session.LastActivityAt)}");
        Field("Size", $"{SessionsPresenter.Bytes(session.Length + target.Subagents.Sum(s => s.Length))}, " +
            SessionsPresenter.Count(target.Subagents.Count, "subagent transcript"));

        var here = target.Local.FirstOrDefault(t => t.Kind == TranscriptKind.Session);
        if (here is not null)
        {
            AnsiConsole.MarkupLine("This machine keeps its transcript, and never backs it up again:");
            Theme.Line($"  [{Theme.Muted}]{Markup.Escape(here.Path)}[/]");
        }
        else
        {
            AnsiConsole.MarkupLine($"[{Theme.Warn}]This machine has no transcript of it. Unless another machine still has one, the registry's copy is the last.[/]");
        }
        AnsiConsole.MarkupLine($"[{Theme.Muted}]Backups of the registry made before now still hold it.[/]");

        if (yes)
            return null;
        if (inputRedirected)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not deleted: confirmation is needed and there is no terminal to ask on. Pass --yes with the full id to delete without asking.[/]");
            return 1;
        }

        if (AnsiConsole.Confirm($"Delete session {Markup.Escape(SessionsPresenter.Short(session.Key))} for good?", defaultValue: false))
            return null;
        AnsiConsole.MarkupLine("Not deleted.");
        return 0;
    }

    /// <summary>Renders a delete and returns the exit code: 0 when the session is gone, 1 when the registry refused.</summary>
    public static int RenderDelete(SessionDeleteResult result)
    {
        if (result.Error is { } error)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not deleted: {Markup.Escape(error)}[/]");
            return 1;
        }

        var session = result.Target.Session;
        AnsiConsole.MarkupLine(
            $"Deleted the session [{Theme.Accent}]{Markup.Escape(session.Key)}[/] and {SessionsPresenter.Count(result.Target.Subagents.Count, "subagent transcript")} " +
            $"from [{Theme.Muted}]{Markup.Escape(Authority(result.Target))}[/].");
        AnsiConsole.MarkupLine(result.Target.Local.Count > 0
            ? "The transcript on this machine is untouched. No machine backs the session up again: the registry keeps only its key."
            : "No machine backs the session up again: the registry keeps only its key.");
        return 0;
    }

    private static void Field(string name, string value) =>
        AnsiConsole.MarkupLine($"  [{Theme.Muted}]{name + ":",-9}[/]{Markup.Escape(value)}");

    private static string When(DateTimeOffset? at) => at?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "-";

    private static string Authority(SessionDeleteTarget target) => target.Opened.Session!.Registry.GetLeftPart(UriPartial.Authority);
}
