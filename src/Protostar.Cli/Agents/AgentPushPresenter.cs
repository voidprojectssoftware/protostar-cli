using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;
using Spectre.Console;

namespace Protostar.Cli.Agents;

/// <summary>The console face of <see cref="IAgentPushService"/>: a table per agent and a summary line.</summary>
internal static class AgentPushPresenter
{
    /// <summary>Renders a push run and returns the exit code: 0 when every agent reached the registry, otherwise 1.</summary>
    /// <param name="result">The run.</param>
    /// <param name="catalog">Names harnesses in failure messages.</param>
    /// <param name="record">Takes the run's capture record when it left nothing failed (<see cref="Capture.CapturePresenter.RecordSettled"/>).</param>
    /// <param name="json">
    /// Print one JSON array of <see cref="AgentJson.PushRecord"/>s instead of the table. When the run stopped early, the
    /// error object is all standard output has (SessionsJson.EndOutput); an agent that did not reach the registry makes the exit code 1 (<c>incomplete</c>).
    /// </param>
    public static int Render(AgentPushRunResult result, IHarnessCatalog catalog, Action<Capture.CaptureRecord> record, bool json = false)
    {
        Capture.CapturePresenter.RecordSettled(result, record);
        var authority = result.Registry?.GetLeftPart(UriPartial.Authority) ?? string.Empty;
        if (json)
        {
            if (FailureMessage(result, catalog) is { } stopped)
                return Sessions.SessionsJson.Error(AgentJson.Code(result.Failure)!, stopped);
            Sessions.SessionsJson.WriteArray(result.Entries.Select(AgentJson.PushRecord));
            return result.Succeeded ? 0 : Sessions.SessionsJson.Error(Sessions.SessionsJson.Incomplete, "Some agents were not backed up; see each record's result and message.");
        }

        if (FailureMessage(result, catalog) is { } failure)
        {
            Theme.Line($"[{Theme.Fail}]{Markup.Escape(failure)}[/]"); // may end with a command to copy, so never wrapped
            return 1;
        }

        if (result.Entries.Count == 0)
        {
            AnsiConsole.MarkupLine($"[{Theme.Muted}]No agents found. Nothing to back up.[/]");
            return 0;
        }

        var table = new CliTable().Column("Scope", CellFit.Path, drop: 1).Column("Name").Column("File", CellFit.Path, drop: 2, min: 16).Column("Result");
        foreach (var entry in result.Entries)
        {
            table.AddRow(
                Markup.Escape(Scope(entry)),
                Markup.Escape(entry.Agent.Name ?? "(no name)"),
                Markup.Escape(entry.Agent.RelativePath),
                entry.Outcome is { Message: { } message, Status: not AgentPushStatus.Unchanged }
                    ? Outcome(entry.Outcome) + table.Note(Markup.Escape(message))
                    : Outcome(entry.Outcome));
        }
        table.Write();

        var created = result.Entries.Count(e => e.Outcome.Status == AgentPushStatus.Created);
        var updated = result.Entries.Count(e => e.Outcome is { Status: AgentPushStatus.Created, Version: > 1 });
        var unchanged = result.Entries.Count(e => e.Outcome.Status == AgentPushStatus.Unchanged);
        var removed = result.Entries.Count(e => e.Outcome.Status == AgentPushStatus.Removed);
        var problems = result.Entries.Count(e => e.Outcome.Status is AgentPushStatus.Refused or AgentPushStatus.Failed or AgentPushStatus.Conflict or AgentPushStatus.Stale);
        var offBranch = result.Entries.Count(e => e.Outcome.Status == AgentPushStatus.OffDefaultBranch);
        if (created == 0 && problems == 0 && removed == 0 && offBranch == 0)
            AnsiConsole.MarkupLine($"Everything was already up to date in [{Theme.Muted}]{Markup.Escape(authority)}[/].");
        else
            AnsiConsole.MarkupLine(
                $"Backed up to [{Theme.Muted}]{Markup.Escape(authority)}[/]: {Theme.Counts((created - updated, "new", null), (updated, "updated", null), (unchanged, "unchanged", null)) ?? "nothing"}" +
                (removed > 0 ? $", [{Theme.Warn}]{removed} not uploaded because {(removed == 1 ? "it was" : "they were")} deleted or renamed in the registry[/]" : "") +
                (offBranch > 0 ? $", [{Theme.Warn}]{offBranch} not uploaded from this branch[/]" : "") +
                (problems > 0 ? $", [{Theme.Fail}]{problems} not backed up[/]." : "."));

        if (result.Warning is { } warning)
            AnsiConsole.MarkupLine($"[{Theme.Warn}]{Markup.Escape(warning)}[/]");
        foreach (var entry in result.Entries.Where(e => e.Outcome.Status == AgentPushStatus.Stale))
            ResolutionHelp(entry.Agent.Name!, entry.Outcome.Version);

        return result.Succeeded ? 0 : 1;
    }

    /// <summary>Why a run stopped before uploading anything, as plain text; <c>null</c> when it went ahead. Also used by the background push.</summary>
    internal static string? FailureMessage(AgentPushRunResult result, IHarnessCatalog? catalog)
    {
        var authority = result.Registry?.GetLeftPart(UriPartial.Authority) ?? string.Empty;
        return result.Failure switch
        {
            AgentPushRunFailure.None => null,
            AgentPushRunFailure.UnknownHarness => $"Unknown harness '{result.Detail}'. Known: {catalog?.KnownIds}",
            AgentPushRunFailure.Unsupported => $"Harness '{result.Detail}' has no custom agents.",
            AgentPushRunFailure.AgentNotFound => $"No agent named '{result.Detail}' was found. Agents are named by the 'name' in their front matter, not their file name.",
            AgentPushRunFailure.NotLoggedIn => SignInPresenter.NotSignedIn(authority),
            AgentPushRunFailure.SessionExpired => result.Detail ?? $"Your session for {authority} has expired. Run `protostar auth login` again.",
            AgentPushRunFailure.RegistryUnreachable => $"Could not reach the registry at {authority}.",
            AgentPushRunFailure.ListFailed => $"Could not list the agents in {authority} to confirm what is backed up: {result.Detail}",
            AgentPushRunFailure.SyncStateFailed => Skills.SkillPullPresenter.SyncStateFailure("agents", authority, result.Detail),
            _ => result.Detail,
        };
    }

    /// <summary>The ways out of "changed here and in the registry" for the agent <paramref name="name"/>.</summary>
    /// <remarks>Each way out is one command, as for skills: keep both pushes this copy as a new agent, after which the pull puts the registry's back.</remarks>
    internal static void ResolutionHelp(string name, int? registryVersion)
    {
        AnsiConsole.MarkupLine($"[{Theme.Warn}]'{Markup.Escape(name)}' changed here and in the registry.[/] Choose one:");
        foreach (var way in SkillPushPresenter.WaysOut("agent", name, registryVersion))
            Theme.Line($"  {way}");
    }

    internal static string Describe(AgentPushOutcome outcome) =>
        outcome.Status is not (AgentPushStatus.Created or AgentPushStatus.Unchanged) ? $"{Outcome(outcome)}: {Markup.Escape(outcome.Message ?? string.Empty)}"
        : outcome is { Status: AgentPushStatus.Created, Message: { } note } ? $"{Outcome(outcome)} {Markup.Escape(note)}"
        : Outcome(outcome);

    // What a push did, as markup, without the message that explains it, which a table prints under itself.
    private static string Outcome(AgentPushOutcome outcome) => outcome.Status switch
    {
        // An edit pushed is an update; only a first version is new (council wave 5: "1 new" for an edit read as a second agent).
        AgentPushStatus.Created when outcome.Version > 1 => $"[{Theme.Ok}]updated to v{outcome.Version}[/]",
        AgentPushStatus.Created => $"[{Theme.Ok}]new (v{outcome.Version ?? 1})[/]",
        AgentPushStatus.Unchanged => $"[{Theme.Muted}]unchanged (v{outcome.Version})[/]",
        AgentPushStatus.Stale => $"[{Theme.Fail}]changed here and in the registry[/]",
        AgentPushStatus.Removed when outcome.RenamedTo is { } renamedTo => $"[{Theme.Warn}]renamed to {Markup.Escape(renamedTo)} in the registry[/]",
        AgentPushStatus.Removed => $"[{Theme.Warn}]deleted in the registry[/]",
        AgentPushStatus.Skipped => $"[{Theme.Warn}]skipped[/]",
        AgentPushStatus.OffDefaultBranch => $"[{Theme.Warn}]not synced here[/]",
        AgentPushStatus.Refused => $"[{Theme.Fail}]refused[/]",
        AgentPushStatus.Conflict => $"[{Theme.Fail}]conflict[/]",
        _ => $"[{Theme.Fail}]failed[/]",
    };

    private static string Scope(AgentPushEntry entry) =>
        entry.Outcome.ProjectName is { } project ? $"project ({project})" : AgentPushService.Describe(entry.Agent.Scope);
}
