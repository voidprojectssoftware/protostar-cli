using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;
using Protostar.Cli.Mcp;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Spectre.Console;

namespace Protostar.Cli.Setup;

/// <summary>The console face of <see cref="ISetupService"/>: one line per step as it finishes, the backup prompt and progress, and the closing line.</summary>
/// <remarks>
/// Each step line reads "Label: done", "already done", "needs a decision", "skipped" or "failed", then what happened. Failure wording comes
/// from the presenters of the commands each step shares a service with, so a failure reads the same either way.
/// </remarks>
internal static class SetupPresenter
{
    private const int MaxSkillLines = 20;

    private const string RegistryUnreachable = "Needs the registry, which could not be reached.";

    private const string HooksNote = "[grey]The capture hooks back up new activity from here on.[/]";

    /// <summary>The interaction a setup run reports to, printing each step and prompting on this console.</summary>
    /// <param name="catalog">Names harnesses in failure messages.</param>
    /// <param name="pushCommand">The exact command that backs up sessions later, printed when the backup is skipped.</param>
    /// <param name="record">Takes the agent push's capture record when it left nothing failed, as <c>agents push</c> does.</param>
    public static SetupInteraction Interaction(IHarnessCatalog catalog, string pushCommand, Action<CaptureRecord> record) => new(
        step =>
        {
            if (step.AgentPush is { } agentPush)
                CapturePresenter.RecordSettled(agentPush, record);
            Step(step, catalog, pushCommand);
        },
        ConfirmBackup,
        RunBackupAsync(catalog));

    /// <summary>The <c>sessions push</c> command matching the options setup ran with.</summary>
    public static string PushCommand(string? registry, string? harnessHome) =>
        "protostar sessions push" +
        (registry is { Length: > 0 } ? $" --registry {Quote(registry)}" : string.Empty) +
        (harnessHome is { Length: > 0 } ? $" --harness-home {Quote(harnessHome)}" : string.Empty);

    /// <summary>Prints the closing line and returns the exit code: 0 when no step failed, otherwise 1.</summary>
    /// <remarks>A skill that needs a decision leaves the exit code at 0, like a skipped step, but the line never says the machine is already set up while one does.</remarks>
    public static int Render(SetupResult result)
    {
        if (result.InvalidRegistry is { } invalid)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(invalid)}[/]");
            return 1;
        }

        var failed = result.Steps.Count(s => s.Outcome == SetupOutcome.Failed);
        // Configuration is skipped on every run until it exists, so it does not make a run "partly set up".
        var skipped = result.Steps.Count(s => s.Outcome == SetupOutcome.Skipped && s.Skip != SetupSkip.NotAvailableYet);
        var decisions = result.SkillDecisions + result.AgentDecisions + result.MemoryDecisions;
        var (needDecision, where, says) = Decisions(result.SkillDecisions, result.AgentDecisions, result.MemoryDecisions);
        var alsoDecisions = decisions > 0 ? $" [yellow]{needDecision}[/]; the {where} {says} how to settle {(decisions == 1 ? "it" : "each")}." : "";
        AnsiConsole.MarkupLine(
            failed > 0 ? $"[red]Setup finished with {failed} failed step{(failed == 1 ? "" : "s")}.[/] Fix it and run `protostar setup` again; finished steps are not repeated.{alsoDecisions}"
            : skipped > 0 ? $"[yellow]Setup finished; {skipped} step{(skipped == 1 ? " was" : "s were")} skipped.[/] See above for how to finish {(skipped == 1 ? "it" : "them")}.{alsoDecisions}"
            : decisions > 0 ? $"[yellow]Set up, but {needDecision}.[/] The {where} above {says} how to settle {(decisions == 1 ? "it" : "each one")}."
            : result.NothingChanged ? "[green]This machine is already set up.[/] Nothing changed."
            : "[green]This machine is set up.[/] Running `protostar setup` again changes nothing.");
        return failed > 0 ? 1 : 0;
    }

    // "1 skill needs a decision" / "2 agents need a decision" / "1 skill and 1 memory file need a decision", and which steps say how.
    internal static (string Need, string Where, string Says) Decisions(int skills, int agents, int memory)
    {
        var parts = new List<(int N, string Noun, string Step)> { (skills, "skill", "Skills"), (agents, "agent", "Agents"), (memory, "memory file", "Memory") }
            .Where(p => p.N > 0).ToList();
        var total = parts.Sum(p => p.N);
        string Join(IEnumerable<string> items)
        {
            var list = items.ToList();
            return list.Count <= 1 ? list.FirstOrDefault() ?? "" : string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1];
        }
        return ($"{Join(parts.Select(p => Count(p.N, p.Noun)))} {(total == 1 ? "needs" : "need")} a decision",
            $"{Join(parts.Select(p => p.Step))} step{(parts.Count == 1 ? "" : "s")}",
            parts.Count == 1 ? "says" : "say");
    }

    /// <summary>One step's line and its continuation lines, as setup prints them; also how <c>protostar sync</c> prints its steps.</summary>
    /// <param name="pushCommand">The <c>sessions push</c> command, for the Sessions step only.</param>
    internal static void Step(SetupStepResult step, IHarnessCatalog catalog, string pushCommand = "")
    {
        var label = step.Step switch
        {
            SetupStep.SignIn => "Sign-in",
            SetupStep.Hooks => "Hooks",
            SetupStep.Skills => "Skills",
            SetupStep.Agents => "Agents",
            SetupStep.Memory => "Memory",
            SetupStep.Configuration => "Configuration",
            SetupStep.Mcp => "MCP server",
            _ => "Sessions",
        };
        var outcome = step.Outcome switch
        {
            SetupOutcome.Done => "[green]done[/]",
            SetupOutcome.AlreadyDone => "[green]already done[/]",
            SetupOutcome.NeedsDecision => "[yellow]needs a decision[/]",
            SetupOutcome.Skipped => "[yellow]skipped[/]",
            _ => "[red]failed[/]",
        };

        var lines = step.Step switch
        {
            SetupStep.SignIn => SignIn(step),
            SetupStep.Hooks => Hooks(step, catalog),
            SetupStep.Skills => Skills(step, catalog),
            SetupStep.Agents => Agents(step, catalog),
            SetupStep.Memory => Memory(step, catalog),
            SetupStep.Configuration => ["Not available yet: syncing harness configuration is still to come."],
            SetupStep.Mcp => Mcp(step),
            _ => Sessions(step, catalog, pushCommand),
        };

        AnsiConsole.MarkupLine($"[bold]{label}[/]: {outcome}. {lines[0]}");
        foreach (var line in lines.Skip(1))
            AnsiConsole.MarkupLine($"  {line}");

        // Written raw, like the sign-in URL, so a long command is never wrapped and stays copy-pasteable.
        if (step is { Step: SetupStep.Sessions, Outcome: SetupOutcome.Skipped, Skip: not SetupSkip.ReadOnlyToken })
        {
            AnsiConsole.MarkupLine("  Back them up with:");
            Console.WriteLine($"    {pushCommand}");
            AnsiConsole.MarkupLine($"  {HooksNote}");
        }
        if (step.McpRegistration is { Outcome: McpRegistrationOutcome.NoClaudeCommand or McpRegistrationOutcome.Failed } mcp)
            Console.WriteLine($"    {mcp.Command}");
    }

    /// <summary>Every item in <paramref name="step"/> only the user can settle, each named with its kind, then the commands that settle it.</summary>
    /// <remarks>The closing summary of <c>protostar sync</c>; the Skills and Agents steps list the same items under their own heading.</remarks>
    internal static List<string> DecisionLines(SetupStepResult step) =>
    [
        .. step.SkillDecisions.SelectMany(d => SkillDecision(d, showHarness: false, step.SkillPush is not null).Select((l, i) => i == 0 ? $"Skill {l}" : l)),
        .. step.AgentDecisions.SelectMany(d => AgentDecision(d, step.AgentPush is not null).Select((l, i) => i == 0 ? $"Agent {l}" : l)),
        .. step.MemoryDecisions.SelectMany(MemoryDecision),
    ];

    private static IEnumerable<string> MemoryDecision(MemoryConflict conflict) =>
    [
        $"Memory conflict in [aqua]{Markup.Escape(conflict.Directory)}[/]: {Markup.Escape(conflict.Copy)} is another machine's version of a file kept here.",
        $"  Merge [blue]{Markup.Escape(Path.Combine(conflict.MemoryFolder, conflict.Copy))}[/] into the file it is beside, then delete the copy.",
    ];

    // A skill that needs a decision, then its way out when its description does not already give one.
    // canPush is false with a read-only access token, when advice to push would only lead to a refusal.
    private static IEnumerable<string> SkillDecision(SkillPullEntry decision, bool showHarness, bool canPush)
    {
        yield return SkillLine(decision, showHarness);
        if ((canPush ? WayOut(decision) : PullOnlyWayOut("skills", decision.Name, decision.Status is SkillPullStatus.ChangedBoth or SkillPullStatus.LocalChanges)) is { } wayOut)
            yield return $"  {wayOut}";
    }

    private static string? PullOnlyWayOut(string kind, string name, bool edited) => !edited ? null
        : $"It cannot be backed up with a read-only access token. Take the registry's: [blue]protostar {kind} pull {Markup.Escape(name.Any(char.IsWhiteSpace) ? $"\"{name}\"" : name)} --force[/].";

    // The agents' copy of SkillDecision.
    private static IEnumerable<string> AgentDecision(AgentPullEntry decision, bool canPush)
    {
        yield return AgentLine(decision);
        var name = Markup.Escape(decision.Name.Any(char.IsWhiteSpace) ? $"\"{decision.Name}\"" : decision.Name);
        var wayOut = !canPush ? PullOnlyWayOut("agents", decision.Name, decision.Status is AgentPullStatus.ChangedBoth or AgentPullStatus.LocalChanges) : decision.Status switch
        {
            AgentPullStatus.ChangedBoth => $"Keep yours: [blue]protostar agents push {name} --force[/]; theirs: [blue]protostar agents pull {name} --force[/].",
            AgentPullStatus.LocalChanges => $"Back it up: [blue]protostar agents push {name}[/]; or overwrite it: [blue]protostar agents pull {name} --force[/].",
            _ => null,
        };
        if (wayOut is not null)
            yield return $"  {wayOut}";
    }

    private static List<string> SignIn(SetupStepResult step)
    {
        var check = step.SessionCheck!;
        var authority = Markup.Escape(check.Registry.GetLeftPart(UriPartial.Authority));
        if (step.SignIn is { } signIn)
        {
            if (!signIn.Succeeded)
                return [.. SignInPresenter.Problem(signIn)];
            return [$"Signed in to [grey]{authority}[/]{As(signIn.Login)}."];
        }

        if (check.Token is { } token)
            return [$"Using the {Markup.Escape(AccessTokenPresenter.Describe(token))} for [grey]{authority}[/]{As(check.Login)}."];
        if (check is { Verification: SessionVerification.Rejected, Problem: { } problem })
            return [$"[red]{Markup.Escape(problem)}[/]"];

        return check.Verification == SessionVerification.Unreachable
            ? [$"[red]Could not reach the registry at[/] [grey]{authority}[/] to check your session."]
            : [$"Signed in to [grey]{authority}[/]{As(check.Login)}."];
    }

    private static List<string> Hooks(SetupStepResult step, IHarnessCatalog catalog)
    {
        var result = step.Hooks!;
        if (HookInstallPresenter.FailureMessage(result, catalog) is { } failure)
            return [failure];
        if (result.Results.Count == 0)
            return ["No supported harness was found on this machine."];

        return result.Results
            .Select(r => r.Failed
                ? $"[aqua]{Markup.Escape(r.Harness.DisplayName)}[/]: [red]{Markup.Escape(r.Error!)}[/]"
                : $"[aqua]{Markup.Escape(r.Harness.DisplayName)}[/]: {Markup.Escape(r.Change!.Detail)} [grey]({Markup.Escape(r.Change.SettingsPath)})[/]")
            .ToList();
    }

    private static List<string> Skills(SetupStepResult step, IHarnessCatalog catalog)
    {
        if (step.Skip == SetupSkip.NotSignedIn)
            return ["Needs sign-in."];
        if (step.Skip == SetupSkip.RegistryUnreachable)
            return [RegistryUnreachable];

        // The push ran first; its line comes first, then the pull's. With a read-only access token there was none.
        var (pushed, pushLines) = step.SkillPush is { } push ? Pushed(push, catalog) : ("", []);
        var result = step.Skills!;
        if (SkillPullPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } failure)
            return [$"{pushed} Pull: [red]{Markup.Escape(failure)}[/]".TrimStart(), .. pushLines];

        int Of(SkillPullStatus status) => result.Entries.Count(e => e.Status == status);
        var summary = result.Entries.Count == 0
            ? "Pulled: no skills in the registry yet."
            : $"Pulled: {Of(SkillPullStatus.Installed)} installed, {Of(SkillPullStatus.Updated)} updated, {Of(SkillPullStatus.UpToDate)} already up to date" +
            (Of(SkillPullStatus.LocalChanges) is > 0 and var held ? $", [yellow]{held} kept because of local changes[/]" : "") +
            (Of(SkillPullStatus.ChangedBoth) is > 0 and var both ? $", [yellow]{both} kept because they changed here and in the registry[/]" : "") +
            (Of(SkillPullStatus.Conflict) is > 0 and var conflicts ? $", [red]{conflicts} skipped as conflicts[/]" : "") +
            (Of(SkillPullStatus.Failed) is > 0 and var failed ? $", [red]{failed} failed[/]" : "") +
            (Of(SkillPullStatus.OtherProject) is > 0 and var elsewhere ? $", [grey]{elsewhere} left for other projects' checkouts[/]" : "") +
            (Of(SkillPullStatus.FollowedRename) is > 0 and var followed ? $", {followed} renamed here to follow the registry" : "") +
            (result.Entries.Count(e => e is { Status: SkillPullStatus.RemovedInRegistry, Dismissed: false }) is > 0 and var gone
                ? $", [yellow]{gone} kept although deleted or renamed in the registry[/]" : "") +
            (result.Entries.Count(e => e.Dismissed) is > 0 and var dismissed ? $", [grey]{dismissed} dismissed (kept here unsynced)[/]" : "") + ".";

        // Condensed: one line per skill that changed, capped. Up-to-date and other projects' skills are only counted.
        // Every skill that needs a decision is listed, uncapped, with its way out, since setup cannot settle it.
        var showHarness = result.Entries.Select(e => e.Harness.Id).Distinct().Count() > 1;
        string Line(SkillPullEntry e) => SkillLine(e, showHarness);
        var decisions = step.SkillDecisions;
        var changed = result.Entries.Where(e => e.Status is not (SkillPullStatus.UpToDate or SkillPullStatus.OtherProject) && !decisions.Contains(e)).ToList();
        var lines = new List<string> { $"{pushed} {summary}".TrimStart() };
        lines.AddRange(pushLines);
        lines.AddRange(changed.Take(MaxSkillLines).Select(Line));
        if (changed.Count > MaxSkillLines)
            lines.Add($"[grey]... and {changed.Count - MaxSkillLines} more. `protostar skills remote` lists them all.[/]");
        lines.AddRange(decisions.SelectMany(d => SkillDecision(d, showHarness, step.SkillPush is not null)));
        return lines;
    }

    private static string SkillLine(SkillPullEntry e, bool showHarness) =>
        (showHarness ? $"[grey]{Markup.Escape(e.Harness.Id)}[/] " : "") +
        Markup.Escape(e.Project is { } project ? $"{e.Name} ({project})" : e.Name) + ": " + SkillPullPresenter.Describe(e);

    private static string AgentLine(AgentPullEntry e) =>
        Markup.Escape(e.Project is { } project ? $"{e.Name} ({project})" : e.Name) + ": " + AgentPullPresenter.Describe(e);

    // The way out of a decision whose pull message does not already give it. A conflict's and a removed skill's
    // message say what to do; changed both ways and local changes come with no message.
    private static string? WayOut(SkillPullEntry entry)
    {
        var name = Markup.Escape(entry.Name.Any(char.IsWhiteSpace) ? $"\"{entry.Name}\"" : entry.Name);
        return entry.Status switch
        {
            SkillPullStatus.ChangedBoth =>
                $"Keep yours: [blue]protostar skills push {name} --force[/]; theirs: [blue]protostar skills pull {name} --force[/]; " +
                $"both: [blue]protostar skills push {name} --as NEW-NAME[/].",
            SkillPullStatus.LocalChanges =>
                $"Back it up: [blue]protostar skills push {name}[/]; or overwrite it: [blue]protostar skills pull {name} --force[/].",
            _ => null,
        };
    }

    // The push's summary sentence, and one line per skill it pushed or could not back up. A skill refused as changed here
    // and in the registry, or left out as deleted or renamed in the registry, is only counted: the pull that follows lists
    // it, as kept or as renamed to follow.
    private static (string Summary, List<string> Lines) Pushed(SkillPushRunResult push, IHarnessCatalog catalog)
    {
        if (SkillPushPresenter.FailureMessage(push, catalog) is { } failure)
            return ($"Push: [red]{Markup.Escape(failure)}[/]", []);
        if (push.Entries.Count == 0)
            return ("Pushed: no skills on this machine.", []);

        int Of(SkillPushStatus status) => push.Entries.Count(e => e.Outcome.Status == status);
        var problems = push.Entries.Count(e => e.Outcome.Status is SkillPushStatus.Refused or SkillPushStatus.Conflict or SkillPushStatus.Failed);
        var summary = $"Pushed: {Of(SkillPushStatus.Created)} backed up, {Of(SkillPushStatus.Unchanged)} already backed up" +
            (Of(SkillPushStatus.Stale) is > 0 and var stale ? $", [yellow]{stale} not pushed because they changed here and in the registry[/]" : "") +
            (Of(SkillPushStatus.Removed) is > 0 and var removed ? $", [yellow]{removed} not pushed because they were deleted or renamed in the registry[/]" : "") +
            (problems > 0 ? $", [red]{problems} not backed up[/]" : "") + ".";

        var notable = push.Entries
            .Where(e => e.Outcome.Status is not (SkillPushStatus.Unchanged or SkillPushStatus.Skipped or SkillPushStatus.Stale or SkillPushStatus.Removed))
            .ToList();
        var lines = notable.Take(MaxSkillLines).Select(e =>
            Markup.Escape(e.Outcome.ProjectName is { } project ? $"{e.Skill.Name} ({project})" : e.Skill.Name) + ": " +
            SkillPushPresenter.Describe(e.Outcome)).ToList();
        if (notable.Count > MaxSkillLines)
            lines.Add($"[grey]... and {notable.Count - MaxSkillLines} more pushed. `protostar skills remote` lists them all.[/]");
        return (summary, lines);
    }

    // The agents' copy of Skills: the push's line, then the pull's, one line per agent that changed, and every decision with
    // its way out. A project agent is named with its project, as the Skills step names a project skill.
    private static List<string> Agents(SetupStepResult step, IHarnessCatalog catalog)
    {
        if (step.Skip == SetupSkip.NotSignedIn)
            return ["Needs sign-in."];
        if (step.Skip == SetupSkip.RegistryUnreachable)
            return [RegistryUnreachable];

        var push = step.AgentPush;
        var pushed = push is null ? ""
            : AgentPushPresenter.FailureMessage(push, catalog) is { } pushFailure
            ? $"Push: [red]{Markup.Escape(pushFailure)}[/]"
            : push.Entries.Count == 0
                ? "Pushed: no agents on this machine."
                : $"Pushed: {push.Entries.Count(e => e.Outcome.Status == AgentPushStatus.Created)} backed up, " +
                  $"{push.Entries.Count(e => e.Outcome.Status == AgentPushStatus.Unchanged)} already backed up" +
                  (push.Entries.Count(e => e.Outcome.Status is AgentPushStatus.Stale or AgentPushStatus.Removed) is > 0 and var held
                      ? $", [yellow]{held} not pushed because they changed in the registry too, or were deleted or renamed there[/]" : "") +
                  (push.Entries.Count(e => e.Outcome.Status is AgentPushStatus.Refused or AgentPushStatus.Conflict or AgentPushStatus.Failed) is > 0 and var problems
                      ? $", [red]{problems} not backed up[/]" : "") + ".";
        var pushLines = (push?.Entries ?? [])
            .Where(e => e.Outcome.Status is AgentPushStatus.Created or AgentPushStatus.Refused or AgentPushStatus.Conflict or AgentPushStatus.Failed)
            .Select(e => Markup.Escape(e.Outcome.ProjectName is { } project ? $"{e.Agent.Name} ({project})" : e.Agent.Name ?? e.Agent.RelativePath) + ": " + AgentPushPresenter.Describe(e.Outcome));

        var pull = step.AgentPull!;
        if (AgentPullPresenter.FailureMessage(pull.Failure, pull.Detail, pull.Registry, catalog) is { } failure)
            return [$"{pushed} Pull: {(step.Skip == SetupSkip.RegistryTooOld ? "[yellow]" : "[red]")}{Markup.Escape(failure)}[/]".TrimStart(), .. pushLines];

        var summary = pull.Entries.Count == 0 ? "Pulled: no agents in the registry yet." : $"Pulled: {AgentPullPresenter.Summary(pull)}.";
        string Line(AgentPullEntry e) => AgentLine(e);
        var decisions = step.AgentDecisions;
        var changed = pull.Entries.Where(e => e.Status is not (AgentPullStatus.UpToDate or AgentPullStatus.OtherProject) && !decisions.Contains(e)).ToList();
        var lines = new List<string> { $"{pushed} {summary}".TrimStart() };
        lines.AddRange(pushLines);
        lines.AddRange(changed.Take(MaxSkillLines).Select(Line));
        if (changed.Count > MaxSkillLines)
            lines.Add($"[grey]... and {changed.Count - MaxSkillLines} more. `protostar agents remote` lists them all.[/]");
        lines.AddRange(decisions.SelectMany(d => AgentDecision(d, step.AgentPush is not null)));
        return lines;
    }

    private static List<string> Memory(SetupStepResult step, IHarnessCatalog catalog)
    {
        if (step.Skip == SetupSkip.NotSignedIn)
            return ["Needs sign-in."];
        if (step.Skip == SetupSkip.RegistryUnreachable)
            return [RegistryUnreachable];

        // The push ran first; its line comes first, then the pull's.
        var push = step.MemoryPush;
        var pushed = push is null ? ""
            : SessionsPresenter.FailureMessage(push.Failure, push.Detail, push.Registry, catalog) is { } pushFailure
            ? $"Push: [red]{Markup.Escape(pushFailure)}[/]"
            : push.Folders.Count == 0
                ? (push.Skipped.Count == 0 ? "Pushed: no memory on this machine." : $"Pushed: nothing, [yellow]{Count(push.Skipped.Count, "memory folder")} skipped[/].")
                : $"Pushed: {Count(push.Folders.Sum(f => f.Uploaded), "file")} backed up" +
                  (push.Folders.Sum(f => f.Deleted) is > 0 and var deleted ? $", {Count(deleted, "deletion")} recorded" : "") +
                  $", {push.Folders.Sum(f => f.UpToDate)} already backed up" +
                  (push.Folders.Count(f => f.Error is not null) is > 0 and var failed ? $", [red]{Count(failed, "project")} not backed up[/]" : "") +
                  (push.Skipped.Count > 0 ? $", [yellow]{Count(push.Skipped.Count, "memory folder")} skipped[/]" : "") + ".";
        var pushLines = (push?.Folders ?? []).Where(f => f.Error is not null)
            .Select(f => $"[aqua]{Markup.Escape(f.ProjectName ?? f.Directory)}[/]: [red]{Markup.Escape(f.Error!)}[/]")
            .Concat(push is null ? [] : MemoryPresenter.ProblemLines(push))
            .Concat(step.MemoryDecisions.Where(c => !c.FromThisPull).SelectMany(MemoryDecision));

        var pull = step.MemoryPull!;
        if (SessionsPresenter.FailureMessage(pull.Failure, pull.Detail, pull.Registry, catalog) is { } failure)
            return [$"{pushed} Pull: [red]{Markup.Escape(failure)}[/]".TrimStart(), .. pushLines];

        // The pull's own lines are indented for `memory pull`; setup indents continuation lines itself.
        var pulled = MemoryPresenter.PullLines(pull).Select(l => l.StartsWith("  ", StringComparison.Ordinal) ? l[2..] : l).ToList();
        return [$"{pushed} {pulled[0]}".TrimStart(), .. pushLines, .. pulled.Skip(1)];
    }

    private static List<string> Mcp(SetupStepResult step)
    {
        var mcp = step.McpRegistration!;
        return mcp.Outcome switch
        {
            McpRegistrationOutcome.Registered => ["Registered `protostar mcp` with Claude Code (user scope), so agents can search your history and memory."],
            McpRegistrationOutcome.AlreadyRegistered => ["Claude Code already has a server named protostar; left as it is."],
            McpRegistrationOutcome.NoClaudeCommand => ["The `claude` command was not found. To let Claude Code use protostar, run:"],
            _ => [$"[red]claude could not register it:[/] {Markup.Escape(mcp.Detail ?? "")}", "Run it yourself with:"],
        };
    }

    private static List<string> Sessions(SetupStepResult step, IHarnessCatalog catalog, string pushCommand)
    {
        var status = step.SessionStatus!;
        if (SessionsPresenter.FailureMessage(status.Failure, status.Detail, status.Registry, catalog) is { } failure)
            return [$"[red]{Markup.Escape(failure)}[/]"];

        var backlog = step.Backlog!;
        if (step.Backup is { } backup)
        {
            // The backup's own summary was printed when it finished; this line only places it among the steps.
            return backup.Complete
                ? [$"Backed up {Count(backlog.Sessions, "session")} ({SessionsPresenter.Bytes(backlog.Bytes)}).", HooksNote]
                : backup.Stopped
                    ? [$"Stopped part way. Nothing is lost: run `{Markup.Escape(pushCommand)}` to carry on.", HooksNote]
                    : [$"Not everything was backed up. Run `{Markup.Escape(pushCommand)}` to retry.", HooksNote];
        }

        if (backlog.Transcripts == 0)
            return [status.Transcripts.Count == 0 ? "No session transcripts on this machine yet." : $"All {Count(status.Transcripts.Count, "transcript")} backed up.", HooksNote];

        var pending = $"{Pending(backlog)}.";
        var reason = step.Skip switch
        {
            SetupSkip.NotSignedIn => "Needs sign-in.",
            SetupSkip.RegistryUnreachable => RegistryUnreachable,
            SetupSkip.ReadOnlyToken => AccessTokenPresenter.ReadOnly,
            SetupSkip.Declined => "You chose not to back them up now.",
            _ => "No terminal to ask on, and --yes was not given.",
        };
        return [$"{reason} {pending}"];
    }

    private static bool ConfirmBackup(SessionBacklog backlog)
    {
        AnsiConsole.MarkupLine($"{Pending(backlog)}.");
        return AnsiConsole.Confirm("Back up now?", defaultValue: false);
    }

    private static Func<SessionBacklog, Func<IProgress<SessionSyncProgress>?, Task<SessionSyncResult>>, Task<SessionSyncResult>> RunBackupAsync(
        IHarnessCatalog catalog) => async (backlog, sync) =>
    {
        AnsiConsole.MarkupLine($"{Pending(backlog)}. Backing them up now, newest first; Ctrl+C stops cleanly and the next push carries on.");
        var result = await SessionsPresenter.WithProgressAsync(sync);
        SessionsPresenter.RenderSync(result, catalog);
        return result;
    };

    private static string Pending(SessionBacklog backlog) =>
        $"{Count(backlog.Sessions, "session")}, {SessionsPresenter.Bytes(backlog.Bytes)} not backed up yet";

    private static string As(string? login) => login is { Length: > 0 } ? $" as [aqua]{Markup.Escape(login)}[/]" : string.Empty;

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    private static string Quote(string value) => value.Contains(' ') ? $"\"{value}\"" : value;
}
