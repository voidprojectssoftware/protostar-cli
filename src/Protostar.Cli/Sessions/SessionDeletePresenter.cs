using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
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
    /// <param name="json"><c>--json</c>: the reason is the error object.</param>
    public static int? RenderFind(SessionDeleteTarget target, string id, IHarnessCatalog catalog, bool json = false)
    {
        if (SessionShowPresenter.RenderOpen(target.Opened, id, catalog, json) is { } exit)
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
        if (json)
            return SessionsJson.Error(target.Refusal == SessionDeleteRefusal.ReadOnlyToken ? SessionsJson.ReadOnlyToken : Refused, refused);
        AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(refused)}[/]");
        return 1;
    }

    /// <summary>Shows what the delete removes and asks; returns <c>null</c> to go ahead, or the exit code when it does not.</summary>
    /// <param name="id">The id as typed, which <paramref name="yes"/> needs to be the session's whole id.</param>
    /// <param name="json"><c>--json</c>, which comes with <c>--yes</c>: nothing is shown, and a short id is the error object.</param>
    public static int? Confirm(SessionDeleteTarget target, string id, bool yes, bool inputRedirected, bool json = false)
    {
        var session = target.Session;
        if (yes && !string.Equals(id, session.Key, StringComparison.OrdinalIgnoreCase))
        {
            if (json)
                return SessionsJson.Error(SessionsJson.InvalidArgument, $"Not deleted: --yes needs the session's full id, so a script never deletes by a short prefix. Its full id is {session.Key}.");
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not deleted: --yes needs the session's full id, so a script never deletes by a short prefix.[/]");
            Theme.Line($"  protostar sessions delete {Markup.Escape(session.Key)} --yes");
            return 1;
        }
        if (json)
            return null;

        var here = target.Local.FirstOrDefault(t => t.Kind == TranscriptKind.Session);
        var view = new PlanView($"This deletes the session [{Theme.Accent}]{Markup.Escape(session.Key)}[/] from [{Theme.Muted}]{Markup.Escape(Authority(target))}[/] for good.")
            .Group("From the registry, with its subagents, search entries and stored content",
                Field("Title", session.Title ?? session.FirstPrompt ?? "(untitled)"),
                Field("Project", session.Project ?? "(none)"),
                Field("Machine", Machines.MachineLabels.For([])(session.MachineId, session.MachineName)),
                Field("Active", $"{When(session.StartedAt)} to {When(session.LastActivityAt)}"),
                Field("Size", $"{SessionsPresenter.Bytes(session.Length + target.Subagents.Sum(s => s.Length))}, " +
                    SessionsPresenter.Count(target.Subagents.Count, "subagent transcript")))
            .Group("On this machine", here is not null
                ? new PlanItem(PlanView.Path(here.Path), "kept, and never backed up again")
                : new PlanItem($"[{Theme.Warn}]no transcript of it. Unless another machine still has one, the registry's copy is the last.[/]"))
            .Note("It cannot be undone. Backups of the registry made before now still hold it.");

        if (yes)
        {
            view.Print();
            return null;
        }
        if (inputRedirected)
        {
            view.Print();
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Not deleted: confirmation is needed and {Terminal.WhyNotAsked}. Pass --yes with the full id to delete without asking.[/]");
            return 1;
        }

        if (view.Ask($"Delete session {Markup.Escape(SessionsPresenter.Short(session.Key))} for good?", yesByDefault: false))
            return null;
        AnsiConsole.MarkupLine("Not deleted.");
        return 0;
    }

    /// <summary>Renders a delete and returns the exit code: 0 when the session is gone, 1 when the registry refused.</summary>
    /// <param name="json"><c>--json</c>: the session's <c>sessions list</c> record with <c>"type":"session"</c> and the count of <c>subagents</c> deleted with it, or the error object <c>refused</c>.</param>
    public static int RenderDelete(SessionDeleteResult result, bool json = false)
    {
        if (json)
        {
            if (result.Error is { } refusal)
                return SessionsJson.Error(Refused, $"Not deleted: {refusal}");
            var record = SessionsJson.ListRecord(new ListedSession(result.Target.Session, null)).AsObject();
            record.Insert(0, "type", "session");
            record["subagents"] = result.Target.Subagents.Count;
            SessionsJson.WriteObject(record);
            return 0;
        }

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

    // The error code of a delete the registry refused, or of a subagent, which is deleted only with its session.
    private const string Refused = "refused";

    private static PlanItem Field(string name, string value) => new(name, Markup.Escape(value));

    private static string When(DateTimeOffset? at) => at?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "-";

    private static string Authority(SessionDeleteTarget target) => target.Opened.Session!.Registry.GetLeftPart(UriPartial.Authority);
}
