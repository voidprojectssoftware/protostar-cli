using System.Runtime.CompilerServices;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Spectre.Console;

namespace Protostar.Cli.Skills;

/// <summary>
/// The console face of <see cref="ISkillPushService"/>: a per-skill table and a summary line.
/// </summary>
internal static class SkillPushPresenter
{
    /// <summary>Render a push run and return the exit code (0 when every skill reached the registry, otherwise 1).</summary>
    /// <param name="record">Takes the run's capture record when it left nothing failed (<see cref="Capture.CapturePresenter.RecordSettled(SkillPushRunResult, Action{Capture.CaptureRecord})"/>).</param>
    /// <param name="json">
    /// Print one JSON array of <see cref="SkillJson.PushRecord"/>s instead of the table. When the run stopped early, the
    /// error object is all standard output has (SessionsJson.EndOutput); a skill that did not reach the registry makes the exit code 1 (<c>incomplete</c>).
    /// </param>
    public static int Render(SkillPushRunResult result, IHarnessCatalog catalog, Action<Capture.CaptureRecord> record, bool json = false)
    {
        Capture.CapturePresenter.RecordSettled(result, record);
        var authority = result.Registry?.GetLeftPart(UriPartial.Authority) ?? string.Empty;
        if (json)
        {
            if (FailureMessage(result, catalog) is { } stopped)
                return Sessions.SessionsJson.Error(SkillJson.Code(result.Failure)!, stopped);
            Sessions.SessionsJson.WriteArray(result.Entries.Select(SkillJson.PushRecord));
            return result.Succeeded ? 0 : Sessions.SessionsJson.Error(Sessions.SessionsJson.Incomplete, "Some skills were not backed up; see each record's result and message.");
        }

        if (FailureMessage(result, catalog) is { } failure)
            return Error(failure);
        if (result.Warning is { } warning)
            AnsiConsole.MarkupLine($"[{Theme.Warn}]{Markup.Escape(warning)}[/]");

        if (result.Entries.Count == 0)
        {
            AnsiConsole.MarkupLine($"[{Theme.Muted}]No skills found. Nothing to back up.[/]");
            return 0;
        }

        var table = new CliTable().Column("Scope", CellFit.Path, drop: 1).Column("Name").Column("Result");
        foreach (var entry in result.Entries)
        {
            table.AddRow(
                Markup.Escape(Scope(entry)),
                Markup.Escape(entry.Skill.Name),
                entry.Outcome.Message is { } message ? Outcome(entry.Outcome) + table.Note(Markup.Escape(message)) : Outcome(entry.Outcome));
        }
        table.Write();

        var created = result.Entries.Count(e => e.Outcome.Status == SkillPushStatus.Created);
        var updated = result.Entries.Count(e => e.Outcome is { Status: SkillPushStatus.Created, Version: > 1 });
        var unchanged = result.Entries.Count(e => e.Outcome.Status == SkillPushStatus.Unchanged);
        var problems = result.Entries.Count(e => e.Outcome.Status is SkillPushStatus.Refused or SkillPushStatus.Failed or SkillPushStatus.Conflict or SkillPushStatus.Stale);
        var removed = result.Entries.Count(e => e.Outcome.Status == SkillPushStatus.Removed);
        var offBranch = result.Entries.Count(e => e.Outcome.Status == SkillPushStatus.OffDefaultBranch);

        if (created == 0 && problems == 0 && removed == 0 && offBranch == 0)
            AnsiConsole.MarkupLine($"Everything was already up to date in [{Theme.Muted}]{Markup.Escape(authority)}[/].");
        else
            AnsiConsole.MarkupLine(
                $"Backed up to [{Theme.Muted}]{Markup.Escape(authority)}[/]: {Theme.Counts((created - updated, "new", null), (updated, "updated", null), (unchanged, "unchanged", null)) ?? "nothing"}" +
                (removed > 0 ? $", [{Theme.Warn}]{removed} not uploaded because {(removed == 1 ? "it was" : "they were")} deleted or renamed in the registry[/]" : "") +
                (offBranch > 0 ? $", [{Theme.Warn}]{offBranch} not uploaded from this branch[/]" : "") +
                (problems > 0 ? $", [{Theme.Fail}]{problems} not backed up[/]." : "."));

        foreach (var entry in result.Entries.Where(e => e.Outcome.Status == SkillPushStatus.Stale))
            ResolutionHelp(entry.Skill.Name, entry.Outcome.Version);

        return result.Succeeded ? 0 : 1;
    }

    /// <summary>Why a run stopped before uploading anything, as plain text; <c>null</c> when it went ahead. Also used by <c>setup</c>.</summary>
    internal static string? FailureMessage(SkillPushRunResult result, IHarnessCatalog catalog)
    {
        var authority = result.Registry?.GetLeftPart(UriPartial.Authority) ?? string.Empty;
        return result.Failure switch
        {
            SkillPushRunFailure.None => null,
            SkillPushRunFailure.UnknownHarness => $"Unknown harness '{result.Detail}'. Known: {catalog.KnownIds}",
            SkillPushRunFailure.Unsupported => $"Harness '{result.Detail}' does not support skill discovery.",
            SkillPushRunFailure.SkillNotFound => $"No skill named '{result.Detail}' was found. Run `protostar skills` to see what is on this machine.",
            SkillPushRunFailure.NotLoggedIn => SignInPresenter.NotSignedIn(authority),
            SkillPushRunFailure.SessionExpired => result.Detail ?? $"Your session for {authority} has expired. Run `protostar auth login` again.",
            SkillPushRunFailure.RegistryUnreachable => $"Could not reach the registry at {authority}.",
            SkillPushRunFailure.ListFailed => $"Could not list the skills in {authority} to confirm what is backed up: {result.Detail}",
            SkillPushRunFailure.SyncStateFailed => SkillPullPresenter.SyncStateFailure("skills", authority, result.Detail),
            _ => result.Detail,
        };
    }

    /// <summary>The three ways out of "changed here and in the registry", for the skill <paramref name="name"/>.</summary>
    /// <remarks>Also printed by <c>skills list</c> and <c>skills pull</c> for a copy in that state.</remarks>
    internal static void ResolutionHelp(string name, int? registryVersion)
    {
        AnsiConsole.MarkupLine($"[{Theme.Warn}]'{Markup.Escape(name)}' changed here and in the registry.[/] Choose one:");
        foreach (var way in WaysOut("skill", name, registryVersion))
            Theme.Line($"  {way}");
    }

    /// <summary>One line per way out of "changed here and in the registry", each with the command that takes it.</summary>
    /// <param name="kind"><c>skill</c> or <c>agent</c>: both have the same three.</param>
    internal static string[] WaysOut(string kind, string name, int? registryVersion)
    {
        var theirs = registryVersion is { } v ? $"v{v}" : "the registry's version";
        string Way(string format) => Markup.Escape(ShellWord.Line(FormattableStringFactory.Create(format, name)) ?? ShellWord.Words(FormattableStringFactory.Create(format, name)));
        return
        [
            $"keep yours:   [{Theme.Accent}]{Way($"protostar {kind}s push {{0}} --force")}[/] [{Theme.Muted}](replaces {theirs}, which stays in history)[/]",
            $"keep theirs:  [{Theme.Accent}]{Way($"protostar {kind}s pull {{0}} --force")}[/] [{Theme.Muted}](overwrites your copy here)[/]",
            $"keep both:    [{Theme.Accent}]{Way($"protostar {kind}s push {{0}} --as NEW-NAME")}[/] [{Theme.Muted}](pushes yours as a new {kind}, then pull {Markup.Escape(name)})[/]",
        ];
    }

    // Markup for one skill's outcome. The registry's reason is escaped; the colour tags are not.
    internal static string Describe(SkillPushOutcome outcome) =>
        outcome.Status is not (SkillPushStatus.Created or SkillPushStatus.Unchanged) ? $"{Outcome(outcome)}: {Markup.Escape(outcome.Message ?? string.Empty)}"
        : outcome.Message is { } note ? $"{Outcome(outcome)} {Markup.Escape(note)}"
        : Outcome(outcome);

    // What a push did, as markup, without the message that explains it, which a table prints under itself.
    private static string Outcome(SkillPushOutcome outcome) => outcome.Status switch
    {
        // An edit pushed is an update; only a first version is new (council wave 5: "1 new" for an edit read as a second skill).
        SkillPushStatus.Created when outcome.Version > 1 => $"[{Theme.Ok}]updated to v{outcome.Version}[/]",
        SkillPushStatus.Created => $"[{Theme.Ok}]new (v{outcome.Version ?? 1})[/]",
        SkillPushStatus.Stale => $"[{Theme.Fail}]changed here and in the registry[/]",
        SkillPushStatus.Removed when outcome.RenamedTo is { } renamedTo => $"[{Theme.Warn}]renamed to {Markup.Escape(renamedTo)} in the registry[/]",
        SkillPushStatus.Removed => $"[{Theme.Warn}]deleted in the registry[/]",
        SkillPushStatus.Unchanged => $"[{Theme.Muted}]unchanged (v{outcome.Version})[/]",
        SkillPushStatus.Skipped => $"[{Theme.Warn}]skipped[/]",
        SkillPushStatus.OffDefaultBranch => $"[{Theme.Warn}]not synced here[/]",
        SkillPushStatus.Refused => $"[{Theme.Fail}]refused[/]",
        SkillPushStatus.Conflict => $"[{Theme.Fail}]conflict[/]",
        _ => $"[{Theme.Fail}]failed[/]",
    };

    // "personal", or "project" with the registry project it was filed under when the registry said.
    private static string Scope(SkillPushEntry entry) =>
        entry.Outcome.ProjectName is { } project ? $"project ({project})" : SkillsPresenter.ScopeWord(entry.Skill.Scope);

    // Never wrapped: the message may end with a command to copy, such as the read-only token's fix (cli-style.md).
    private static int Error(string message)
    {
        Theme.Line($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
        return 1;
    }
}
