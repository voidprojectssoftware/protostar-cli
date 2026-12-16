using System.Runtime.CompilerServices;
using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Mcp;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Protostar.Cli.Sync;
using Spectre.Console;

namespace Protostar.Cli.Setup;

/// <summary>The console face of <see cref="ISetupService"/>: one line per step as it finishes, the backup prompt and progress, and the closing line.</summary>
/// <remarks>
/// Each step line reads "Label: done", "already done", "needs a decision", "skipped" or "failed", then what moved, with zeros left out. Failure wording comes
/// from the presenters of the commands each step shares a service with, so a failure reads the same either way.
/// </remarks>
internal static class SetupPresenter
{
    private const int MaxSkillLines = 20;

    private const string HeldBack = "not pushed: changed, deleted or renamed in the registry";

    private const string RegistryUnreachable = "Needs the registry, which could not be reached.";

    // Nothing without hooks, where it is not true, or with a read-only access token, which backs nothing up.
    private static string[] HooksNote(SetupStepResult step) =>
        step.NoHooks || step.Skip == SetupSkip.ReadOnlyToken ? [] : [$"[{Theme.Muted}]The capture hooks back up new activity from here on.[/]"];

    /// <summary>The interaction a setup run reports to, printing each step and prompting on this console.</summary>
    /// <param name="catalog">Names harnesses in failure messages.</param>
    /// <param name="pushCommand">The exact command that backs up sessions later, printed when the backup is skipped.</param>
    /// <param name="registry">The <c>--registry</c> option, to name the registry while the backup waits for it.</param>
    /// <param name="record">Takes the capture record of each backup a step ran that left nothing failed (<see cref="RecordSettled"/>).</param>
    public static SetupInteraction Interaction(IHarnessCatalog catalog, FormattableString pushCommand, string? registry, Action<CaptureRecord> record) => new(
        step =>
        {
            RecordSettled(step, record);
            Step(step, catalog, pushCommand);
        },
        ConfirmBackup,
        RunBackupAsync(catalog, registry));

    /// <summary>The interaction of <c>setup --json</c>: nothing printed and nothing asked, only the records <c>status</c> reads.</summary>
    /// <remarks>Sessions are backed up only with <c>--yes</c>, without a progress bar, since standard output holds the JSON alone.</remarks>
    public static SetupInteraction Quiet(Action<CaptureRecord> record) => new(step => RecordSettled(step, record), _ => false, (_, sync) => sync(null));

    /// <summary>Records each backup <paramref name="step"/> ran that left nothing failed, as the push commands do, so <c>status</c> sees it.</summary>
    /// <remarks>
    /// Skills, agents, memory, this machine's setup and sessions: without it <c>status</c> said "no backup recorded yet" just
    /// after setup said it backed them up (cli#307). Also how <c>sync</c> records its steps.
    /// </remarks>
    internal static void RecordSettled(SetupStepResult step, Action<CaptureRecord> record)
    {
        if (step.SkillPush is { } skills)
            CapturePresenter.RecordSettled(skills, record);
        if (step.AgentPush is { } agents)
            CapturePresenter.RecordSettled(agents, record);
        if (step.MemoryPush is { } memory)
            CapturePresenter.RecordSettled(memory, record);
        if (step.ConfigPush is { } setup)
            CapturePresenter.RecordSettled(setup, record);
        if (step.Backup is { } sessions)
            CapturePresenter.RecordSettled(sessions, record);
    }

    /// <summary>What a running step is doing, for the waiting line; also used by <c>protostar sync</c>, whose steps these are.</summary>
    internal static string Doing(SetupStep step, string registry) => step switch
    {
        SetupStep.SignIn => $"Checking your sign-in with {registry}",
        SetupStep.Plan => $"Working out what setup will change here, with {registry}",
        SetupStep.Hooks => "Installing the capture hooks",
        SetupStep.Cluster => $"Looking for this machine's cluster on {registry}",
        SetupStep.Checkouts => $"Looking for checkouts of your projects and asking {registry} which they are",
        SetupStep.Skills => $"Syncing skills with {registry} (1 of 3)",
        SetupStep.Agents => $"Syncing agents with {registry} (2 of 3)",
        SetupStep.Memory => $"Syncing memory with {registry} (3 of 3)",
        SetupStep.ClusterConfiguration => $"Comparing this machine with its cluster's configuration on {registry}",
        SetupStep.Configuration => $"Backing up this machine's setup to {registry}",
        SetupStep.Mcp => "Registering the MCP server with Claude Code",
        _ => "Looking for sessions to back up",
    };

    /// <summary>The <c>sessions push</c> command matching the options setup ran with.</summary>
    public static FormattableString PushCommand(string? registry, string? harnessHome) => (registry, harnessHome) switch
    {
        ({ Length: > 0 }, { Length: > 0 }) => $"protostar sessions push --registry {registry} --harness-home {harnessHome}",
        ({ Length: > 0 }, _) => $"protostar sessions push --registry {registry}",
        (_, { Length: > 0 }) => $"protostar sessions push --harness-home {harnessHome}",
        _ => $"protostar sessions push",
    };

    /// <summary>How setup shows its plan on this console: printed, then asked about once when there is someone to ask (cli#336).</summary>
    /// <param name="yes"><c>--yes</c>, which the line under an unasked plan names as the reason it goes ahead.</param>
    /// <param name="verbose"><c>--verbose</c>: settings entries by their keys, with their values in full.</param>
    public static Func<SetupPlan, bool, PlanAnswer> ShowPlan(bool yes, bool verbose = false) => (plan, ask) =>
    {
        if (plan.IsEmpty)
            return PlanAnswer.Yes;
        using var paused = Waiting.Pause();
        AnsiConsole.WriteLine();
        var view = PlanView(plan, verbose);
        if (ask)
        {
            // Another machine's settings are a line of the plan, off, and one more answer to its one question turns them on.
            var answer = plan.Offers ? view.Ask(OfferQuestion(plan.Offer!.Machine), also: BringSettings)
                : view.Ask("Go ahead?", yesByDefault: true) ? PlanAnswer.Yes : PlanAnswer.No;
            AnsiConsole.WriteLine();
            return answer;
        }

        // Without a person to ask, only --yes goes ahead; the closing line says what to run (cli#352).
        view.Print(yes ? "Going ahead: --yes was given." : "Not going ahead without --yes.");
        AnsiConsole.WriteLine();
        return PlanAnswer.Yes;
    };

    // The answer to the plan's question that also brings the offered machine's settings: s for settings.
    private const string BringSettings = "s";

    /// <summary>The plan's question when it offers another machine's settings, with what each answer means on the same line.</summary>
    /// <remarks>Council wave 6: the meaning of <c>s</c> was only above a long preview, and Jun "had no idea what s meant until I scrolled up".</remarks>
    internal static string OfferQuestion(string machine)
    {
        var dot = Theme.Glyphs ? " · " : ", ";
        return $"Go ahead? y yes{dot}{BringSettings} also bring [{Theme.Accent}]{Markup.Escape(machine)}[/]'s settings{dot}n stop";
    }

    /// <summary>Setup's plan as a <see cref="Cli.PlanView"/>: what comes down to this machine, what goes into each checkout, the hooks, and the settings.</summary>
    /// <param name="plan">What setup found it would write.</param>
    /// <param name="verbose"><c>--verbose</c>: settings entries by their keys, with their values in full, instead of in words.</param>
    internal static PlanView PlanView(SetupPlan plan, bool verbose = false)
    {
        var view = new PlanView("Here is what setup will change on this machine.");
        static string Kind(PlannedKind kind, int n, bool project) => (kind, project) switch
        {
            (PlannedKind.Memory, _) => Count(n, "memory file"),
            (PlannedKind.Skill, true) => Count(n, "project skill"),
            (PlannedKind.Skill, false) => Count(n, "skill"),
            (_, true) => Count(n, "project agent"),
            _ => Count(n, "agent"),
        };
        // A memory folder's name is its checkout's whole path, encoded, so it is written as the harness's projects folder.
        static string Where(PlannedWrite w) => w.Kind == PlannedKind.Memory && Path.GetDirectoryName(Path.GetDirectoryName(w.Directory)) is { } projects
            ? $"{Cli.PlanView.Path(projects)}{Path.DirectorySeparatorChar}…{Path.DirectorySeparatorChar}memory"
            : Cli.PlanView.Path(w.Directory);
        PlanItem Item(PlannedWrite w) => new(
            Kind(w.Kind, w.New + w.Updated, w.Project is not null) + (w.Updated > 0 ? $" [{Theme.Muted}]({w.Updated} to update)[/]" : ""),
            Where(w));

        view.Group("From the registry", plan.Writes.Where(w => w.Project is null).Select(Item));
        static string IntoCheckout(string project) => $"Into your checkout of [{Theme.Accent}]{Markup.Escape(project)}[/]";
        foreach (var project in plan.Writes.Where(w => w.Project is not null).GroupBy(w => w.Project!))
            view.Group(IntoCheckout(project.Key), project.OrderBy(w => w.Kind).Select(Item));
        // A checkout found with nothing to bring is named too, so the plan shows every checkout setup found (cli#346).
        foreach (var checkout in plan.Checkouts.Where(c => plan.Writes.All(w => w.Project != c.ProjectName)))
            view.Group(IntoCheckout(checkout.ProjectName), new PlanItem("nothing new", Cli.PlanView.Path(checkout.Directory)));
        view.Group("New since this machine last synced", plan.New.Where(i => !i.Declined).Select(i => new PlanItem(
            $"{(i.Kind == ClusterItemKind.Agent ? "agent" : "skill")} [{Theme.Accent}]{Markup.Escape(i.Project is { } p ? $"{i.Name} ({p})" : i.Name)}[/]",
            $"from {Markup.Escape(i.Machine ?? "another machine")}")));
        view.Group("Claude Code", plan.Hooks.Select(h => new PlanItem("capture hooks", Cli.PlanView.Path(h))));

        if (plan.Settings is { } settings)
        {
            var name = $"[{Theme.Accent}]{Markup.Escape(settings.Machine)}[/]";
            if (settings.Planned?.Value is { } pull)
            {
                if (pull.Chosen(force: false, flagged: true).Count == 0)
                    view.Group($"Settings from {name}", new PlanItem($"nothing to change: this machine already has them, version {pull.Version}"));
                else
                {
                    view.Group($"Settings from {name} ({Markup.Escape(pull.Source.Describe)}, version {pull.Version})",
                        new PlanItem(Markup.Escape(string.Join(", ", ConfigurationPresenter.PlanCounts(pull))), Cli.PlanView.Path(pull.Location.SettingsPath)));
                    ConfigurationPresenter.AddPlan(view, pull, force: false, depth: 1, verbose);
                }
            }
            else if (settings.Planned is { } failed)
            {
                view.Group($"Settings from {name}", new PlanItem($"[{Theme.Warn}]could not be compared:[/] {Markup.Escape(failed.Refusal?.Title ?? failed.Detail ?? "the registry did not say why")}"));
            }
        }
        else if (plan is { Offers: true, Offer: { Planned.Value: { } offered } offer })
        {
            // Off by default: the plan's one question turns it on, with its own answer (council wave 5).
            var name = $"[{Theme.Accent}]{Markup.Escape(offer.Machine)}[/]";
            view.Group($"Also bring settings from {name}: [{Theme.Warn}]off[/] ({Markup.Escape(offered.Source.Describe)}, version {offered.Version})",
                new PlanItem(Markup.Escape(string.Join(", ", ConfigurationPresenter.PlanCounts(offered))), Cli.PlanView.Path(offered.Location.SettingsPath)));
            ConfigurationPresenter.AddPlan(view, offered, force: false, depth: 1, verbose);
        }
        else
        {
            view.Note("Your Claude Code settings stay as they are. `--settings-from NAME` brings another machine's too.");
        }

        return view;
    }

    /// <summary>Prints the closing line and returns the exit code: 0 when no step failed and there is a harness, otherwise 1.</summary>
    /// <remarks>A skill that needs a decision leaves the exit code at 0, like a skipped step, but the line never says the machine is already set up while one does.</remarks>
    public static int Render(SetupResult result)
    {
        if (result.InvalidRegistry is { } invalid)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(invalid)}[/]");
            return 1;
        }

        if (result.Declined)
        {
            Theme.Line($"Nothing was written, as you chose. Run [{Theme.Accent}]`protostar setup`[/] again when you are ready.");
            return 0;
        }

        if (result.NeedsYes)
        {
            Theme.Line(NeedsYes(result));
            return 1;
        }

        AnsiConsole.WriteLine();
        var (clean, lines) = Closing(result);
        if (clean)
            Mark.Print(lines);
        else
            Array.ForEach(lines, Theme.Line);
        return result.Succeeded ? 0 : 1;
    }

    /// <summary>The closing line of a setup that had no one to ask and no <c>--yes</c>, so it wrote nothing after the sign-in (cli#352).</summary>
    /// <remarks>"Nothing else" after a sign-in that worked, which is what was asked for; "Nothing" after one that failed.</remarks>
    internal static string NeedsYes(SetupResult result) =>
        $"{Theme.Warning}[{Theme.Warn}]Nothing {(SignedIn(result) ? "else " : "")}was written:[/] {Markup.Escape(Terminal.WhyNotAsked)}. Run [{Theme.Accent}]`protostar setup --yes`[/] to go ahead.";

    private static bool SignedIn(SetupResult result) => result.Steps.Any(s => s is { Step: SetupStep.SignIn, Outcome: SetupOutcome.Done or SetupOutcome.AlreadyDone });

    // Whether nothing failed, was skipped or needs a decision, and the closing lines; a clean run's are short, to fit beside the
    // mark. The last line always says what is on this machine now and what was left, and why.
    internal static (bool Clean, string[] Lines) Closing(SetupResult result)
    {
        var failed = result.Steps.Count(s => s.Outcome == SetupOutcome.Failed);
        var skipped = result.Steps.Count(s => s.Outcome == SetupOutcome.Skipped && !Expected(s.Skip));
        var decisions = result.SkillDecisions + result.AgentDecisions + result.MemoryDecisions + result.ConfigurationDecisions;
        var (needDecision, where, says) = Decisions(result.SkillDecisions, result.AgentDecisions, result.MemoryDecisions, result.ConfigurationDecisions);
        var alsoDecisions = decisions > 0 ? $" [{Theme.Warn}]{needDecision}[/]; the {where} {says} how to settle {(decisions == 1 ? "it" : "each")}." : "";
        string[] after = [.. Untracked(result), NowAndLeft(result)];
        if (failed + skipped + decisions == 0)
        {
            // A milestone when this run set something up: the one next step, then, last as always, what is here now and what was left.
            if (!result.NothingChanged)
                return (true, Theme.Milestone("This machine is set up.", [NextStep(result), .. after]));
            return (true, [$"{Theme.Done}[{Theme.Ok}]This machine is already set up.[/]", "Nothing changed.", .. after]);
        }

        if (failed == 0 && result.NoHarness)
            return (false, NoHarness("this machine is not set up", "protostar setup"));

        // Only what needs the claude command was left: setup is finished, and the steps above say what to run once it is there.
        if (failed + decisions == 0 && result.Steps.Where(s => s.Outcome == SetupOutcome.Skipped && !Expected(s.Skip)).All(s => s.Skip == SetupSkip.NoClaudeCommand))
            return (false, [$"{Theme.Warning}[{Theme.Warn}]Setup finished. Only what needs Claude Code's `claude` command was skipped.[/] Install Claude Code, then run the commands above.", .. after]);

        return (false,
        [
            failed > 0 ? $"{Theme.Failed}[{Theme.Fail}]Setup finished with {failed} failed step{(failed == 1 ? "" : "s")}.[/] Fix it and run `protostar setup` again; finished steps are not repeated.{alsoDecisions}"
            : skipped > 0 ? $"{Theme.Warning}[{Theme.Warn}]Setup finished; {skipped} step{(skipped == 1 ? " was" : "s were")} skipped.[/] See above for how to finish {(skipped == 1 ? "it" : "them")}.{alsoDecisions}"
            : $"{Theme.Decision}[{Theme.Warn}]Set up, but {needDecision}.[/] The {where} above {says} how to settle {(decisions == 1 ? "it" : "each one")}.",
            .. after,
        ]);
    }

    // What to do next on a machine just set up: work, since the hooks back it up, and sync to bring in other machines' changes.
    private static string NextStep(SetupResult result)
    {
        var sync = $"[{Theme.Accent}]`protostar sync`[/] brings in what your other machines add.";
        var backsUp = !result.Steps.Any(s => s.NoHooks || s.Skip == SetupSkip.ReadOnlyToken || (s.SignIn?.Token ?? s.SessionCheck?.Token) is { ReadOnly: true });
        return backsUp ? $"The hooks back up your work from here. {sync}" : sync;
    }

    // Project skills and agents this run wrote into a checkout are new files there, which git lists as untracked. Said once.
    private static IEnumerable<string> Untracked(SetupResult result)
    {
        var wrote = result.Steps.Any(s =>
            (s.Skills?.Entries ?? []).Any(e => e.Project is not null && e.Status is SkillPullStatus.Installed or SkillPullStatus.FollowedRename) ||
            (s.AgentPull?.Entries ?? []).Any(e => e.Project is not null && e.Status is AgentPullStatus.Installed or AgentPullStatus.FollowedRename));
        return wrote
            ? [$"[{Theme.Muted}]Project skills and agents written into a checkout show up in `git status` as untracked files. You need not commit them: protostar keeps them in step on each checkout's default branch.[/]"]
            : [];
    }

    /// <summary>The last line of a setup: what this machine has from the registry now, then what was left and why.</summary>
    internal static string NowAndLeft(SetupResult result)
    {
        int Tally<T>(Func<SetupStepResult, IEnumerable<T>?> entries, Func<T, bool> here) => result.Steps.Sum(s => entries(s)?.Count(here) ?? 0);
        var skills = Tally(s => s.Skills?.Entries, e => e.Status is SkillPullStatus.Installed or SkillPullStatus.Updated or SkillPullStatus.UpToDate or SkillPullStatus.FollowedRename);
        var agents = Tally(s => s.AgentPull?.Entries, e => e.Status is AgentPullStatus.Installed or AgentPullStatus.Updated or AgentPullStatus.UpToDate or AgentPullStatus.FollowedRename);
        var memory = result.Steps.SelectMany(s => s.MemoryPull?.Folders ?? []).Where(f => f.Error is null).Select(f => f.ProjectName).Distinct(StringComparer.Ordinal).ToList();
        var have = new List<string>();
        if (skills > 0)
            have.Add(Count(skills, "skill"));
        if (agents > 0)
            have.Add(Count(agents, "agent"));
        if (memory.Count > 0)
            have.Add($"the memory of {JoinAnd(memory.Select(m => $"[{Theme.Accent}]{Markup.Escape(m)}[/]"))}");
        if (result.Steps.FirstOrDefault(s => s.Step == SetupStep.ClusterConfiguration && s.Outcome is SetupOutcome.Done or SetupOutcome.AlreadyDone)?.ClusterConfiguration is { } applied)
            have.Add($"the configuration [{Theme.Accent}]{Markup.Escape(applied.Configuration)}[/]");
        // What came down is known only from the steps that ran: a skipped or failed one says nothing about what an earlier run
        // brought, so "nothing is here" would be a guess (cli#307).
        var looked = result.Steps.Where(s => s.Step is SetupStep.Skills or SetupStep.Agents or SetupStep.Memory)
            .All(s => s.Outcome is not (SetupOutcome.Skipped or SetupOutcome.Failed) || s.Skip == SetupSkip.NoHarness);
        var now = have.Count > 0 ? $"On this machine now: {JoinAnd(have)} from the registry."
            : looked ? "Nothing from the registry is on this machine yet."
            : "What this machine has from the registry was not checked.";

        var left = new List<string>();
        foreach (var step in result.Steps)
        {
            if (step.Outcome == SetupOutcome.Failed)
                left.Add($"{Part(step.Step)} (failed, see above)");
            else if (WaitingForClaude(step) is var (count, of) && count > 0)
                left.Add($"{Entries(count)} of {of} ({Why(SetupSkip.NoClaudeCommand)})");
            else if (step.Outcome == SetupOutcome.Skipped && !Expected(step.Skip) && Why(step.Skip) is { } why)
                left.Add($"{Part(step.Step)} ({why})");
        }
        if (result.Steps.Any(s => (s.SignIn?.Token ?? s.SessionCheck?.Token) is { ReadOnly: true }))
            left.Add("nothing was backed up from here (the access token is read-only)");
        if (result.Steps.Sum(s => s.HeldNew.Count()) is var held and > 0)
            left.Add($"{(held == 1 ? "1 new item" : $"{held} new items")} from other machines, as you chose");
        if (result.Steps.SelectMany(s => s.MemoryPull?.NotHere ?? []).Count() is var absent and > 0)
            left.Add($"the memory of {Count(absent, "project")} with no checkout here");
        var carried = result.Steps.Select(s => s.CarriedConfiguration).FirstOrDefault(c => c is not null);
        // An other machine's setup applied here is no longer left.
        var appliedMachine = result.Steps.Select(s => s.Offer).FirstOrDefault(o => o is { Applied: true })?.Machine;
        if (result.Steps.Select(s => s.OtherSetups?.Value).OfType<ConfigListing>().FirstOrDefault() is { } listing &&
            listing.Snapshots.Count(m => m.MachineName != appliedMachine) is var machines &&
            Theme.Counts((Named(listing, carried).Count, Named(listing, carried).Count == 1 ? "configuration" : "configurations", null),
                (machines, machines == 1 ? "other machine's setup" : "other machines' setups", null)) is { } setups)
            left.Add($"{setups} in the registry, not applied here{(machines > 0 ? " (`--settings-from NAME` brings a machine's)" : "")}");
        return left.Count == 0 ? $"{now} Nothing was left." : $"{now} Left: {string.Join("; ", left)}.";
    }

    /// <summary>A step as people name it, in a closing line or an error message: "sign-in", never the enum's <c>SignIn</c>.</summary>
    internal static string Part(SetupStep step) => step switch
    {
        SetupStep.SignIn => "sign-in",
        SetupStep.Hooks => "the capture hooks",
        SetupStep.Cluster => "the cluster",
        SetupStep.Checkouts => "finding checkouts",
        SetupStep.Skills => "skills",
        SetupStep.Agents => "agents",
        SetupStep.Memory => "memory",
        SetupStep.ClusterConfiguration => "the cluster's configuration",
        SetupStep.Configuration => "the backup of this machine's setup",
        SetupStep.Mcp => "the MCP server",
        _ => "the session backup",
    };

    // Why a step was skipped, in a few words for the closing line; null for a skip the step's own line explains well enough.
    private static string? Why(SetupSkip skip) => skip switch
    {
        SetupSkip.NotSignedIn => "needs sign-in",
        SetupSkip.RegistryUnreachable => "the registry could not be reached",
        SetupSkip.NoHarness => "no supported harness here",
        SetupSkip.RegistryTooOld => "the registry is too old for it",
        SetupSkip.Declined => "you chose not to",
        SetupSkip.NoTerminal => Terminal.NoInput is null ? "no terminal to ask on, and no --yes" : $"{Terminal.WhyNotAsked}, and no --yes",
        SetupSkip.NoClaudeCommand => "the `claude` command was not found",
        SetupSkip.NoCluster => "the cluster could not be used",
        _ => null,
    };

    // The configurations left for the person to choose: all but the one the cluster carries, which setup applies itself.
    private static IReadOnlyList<RemoteConfiguration> Named(ConfigListing listing, string? carried = null) =>
        [.. (listing.Configurations?.Configurations ?? []).Where(c => !string.Equals(c.Name, carried, StringComparison.Ordinal))];

    private static string JoinAnd(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count <= 1 ? list.FirstOrDefault() ?? "" : string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1];
    }

    /// <summary>How <c>setup</c> and <c>sync</c> end when there is no harness: one closing line, then the command to run again on a line of its own.</summary>
    internal static string[] NoHarness(string consequence, string command) =>
    [
        $"{Theme.Failed}[{Theme.Fail}]No supported harness was found on this machine, so {consequence}.[/] Install Claude Code, or name its folder with --harness-home or CLAUDE_CONFIG_DIR, then run:",
        $"  [{Theme.Accent}]{command}[/]",
    ];

    // A skip that is how things are meant to be, so it neither warns nor makes a run "partly set up": the backup with a
    // read-only access token, and no checkouts found in the folders looked in.
    private static bool Expected(SetupSkip skip) => skip is SetupSkip.ReadOnlyToken or SetupSkip.NoCheckouts;

    // "1 skill needs a decision" / "2 agents need a decision" / "1 skill and 1 memory file need a decision", and which steps say how.
    internal static (string Need, string Where, string Says) Decisions(int skills, int agents, int memory, int configuration = 0)
    {
        var parts = new List<(int N, string Noun, string Step)>
            {
                (skills, "skill", "Skills"), (agents, "agent", "Agents"), (memory, "memory file", "Memory"), (configuration, "configuration choice", "Configuration"),
            }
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
    /// <param name="summaryFollows">Whether a summary will name what is left to the user, as sync's does, so the step only counts it.</param>
    internal static void Step(SetupStepResult step, IHarnessCatalog catalog, FormattableString? pushCommand = null, bool summaryFollows = false)
    {
        pushCommand ??= $"protostar sessions push";
        using var paused = Waiting.Pause();
        foreach (var line in StepLines(step, catalog, pushCommand, summaryFollows))
            Theme.Line(line);

        // Written raw, like the sign-in URL, so a long command is never wrapped and stays copy-pasteable.
        if (step is { Step: SetupStep.Sessions, Outcome: SetupOutcome.Skipped, Skip: not SetupSkip.ReadOnlyToken })
        {
            AnsiConsole.MarkupLine("  Back them up with:");
            Console.WriteLine($"    {ShellWord.Line(pushCommand) ?? ShellWord.Words(pushCommand)}");
            foreach (var note in HooksNote(step))
                AnsiConsole.MarkupLine($"  {note}");
        }
        if (step.McpRegistration is { Outcome: McpRegistrationOutcome.NoClaudeCommand or McpRegistrationOutcome.Failed } mcp)
            Console.WriteLine($"    {mcp.Command}");
    }

    // The step's line and its continuation lines, as markup.
    internal static List<string> StepLines(SetupStepResult step, IHarnessCatalog catalog, FormattableString pushCommand, bool summaryFollows)
    {
        var label = Label(step.Step);
        var (symbol, outcome) = step.Outcome switch
        {
            SetupOutcome.Done => (Theme.Done, $"[{Theme.Ok}]done[/]"),
            // "Already done" only where there was something to do: a machine with no sessions has none (cli#307).
            SetupOutcome.AlreadyDone when step is { Step: SetupStep.Sessions, SessionStatus.Transcripts.Count: 0 } => (Theme.Done, $"[{Theme.Ok}]nothing to do[/]"),
            SetupOutcome.AlreadyDone => (Theme.Done, $"[{Theme.Ok}]already done[/]"),
            SetupOutcome.NeedsDecision => (Theme.Decision, $"[{Theme.Warn}]needs a decision ({step.Decisions})[/]"),
            SetupOutcome.Skipped when Expected(step.Skip) => (Theme.NothingYet, $"[{Theme.Muted}]skipped[/]"),
            // Settings written, only the entries that need the claude command left: say what is in, not "skipped".
            SetupOutcome.Skipped when Applied(step) => (Theme.Warning, $"[{Theme.Warn}]done, except what needs `claude`[/]"),
            SetupOutcome.Skipped => (Theme.Warning, $"[{Theme.Warn}]skipped[/]"),
            _ => (Theme.Failed, $"[{Theme.Fail}]failed[/]"),
        };

        var lines = Body(step, catalog, pushCommand, summaryFollows);

        // Finding checkouts changes nothing, so its line says what was found rather than "done".
        var head = step.Step == SetupStep.Checkouts && step.Outcome != SetupOutcome.Failed ? "" : $"{outcome}. ";
        return [$"{symbol}[bold]{label}[/]: {head}{lines[0]}", .. lines.Skip(1).Select(l => $"  {l}")];
    }

    /// <summary>What a step says after its label and outcome, as markup lines; also the <c>message</c> of <c>setup --json</c>.</summary>
    internal static List<string> Body(SetupStepResult step, IHarnessCatalog catalog, FormattableString pushCommand, bool summaryFollows) =>
        step.Step switch
        {
            SetupStep.SignIn => SignIn(step),
            SetupStep.Hooks => Hooks(step, catalog),
            SetupStep.Cluster => Cluster(step),
            SetupStep.Skills => Skills(step, catalog, summaryFollows),
            SetupStep.Agents => Agents(step, catalog, summaryFollows),
            SetupStep.Memory => Memory(step, catalog, summaryFollows),
            SetupStep.Checkouts => Checkouts(step),
            SetupStep.Configuration => Configuration(step, catalog),
            SetupStep.ClusterConfiguration => ClusterConfiguration(step, catalog, summaryFollows),
            SetupStep.Mcp => Mcp(step),
            _ => Sessions(step, catalog, pushCommand),
        };

    private static string Label(SetupStep step) => step switch
    {
        SetupStep.SignIn => "Sign-in",
        SetupStep.Hooks => "Hooks",
        SetupStep.Cluster => "Cluster",
        SetupStep.Checkouts => "Checkouts",
        SetupStep.Skills => "Skills",
        SetupStep.Agents => "Agents",
        SetupStep.Memory => "Memory",
        SetupStep.ClusterConfiguration => "Cluster configuration",
        SetupStep.Configuration => "Configuration",
        SetupStep.Mcp => "MCP server",
        _ => "Sessions",
    };

    private static List<string> Checkouts(SetupStepResult step)
    {
        var search = step.Checkouts!;
        var where = JoinAnd(search.Roots.Select(r => $"[{Theme.Muted}]{Markup.Escape(r)}[/]"));
        if (search.Error is { } error)
            return [$"[{Theme.Fail}]Could not ask the registry which project each checkout is in:[/] {Markup.Escape(error)}"];
        if (search.Found.Count == 0)
            return [$"None of your registry's projects is checked out in {where}, or two levels below. `--projects DIR` names another folder to look in."];
        return
        [
            $"found {Count(search.Found.Count, "checkout")} of your projects in {where}; each gets its project's skills, agents and memory.",
            .. search.Found.Select(c => $"[{Theme.Accent}]{Markup.Escape(c.ProjectName)}[/] [{Theme.Muted}]({Markup.Escape(c.Directory)})[/]"),
        ];
    }

    // The backup of this machine's setup, then the other machines' setups and the command that previews applying one.
    private static List<string> Configuration(SetupStepResult step, IHarnessCatalog catalog)
    {
        if (NotRun(step) is { } reason)
            return [reason];
        if (step.Skip == SetupSkip.NoHarness)
            return ["Claude Code was not found on this machine, so there is no setup to back up or apply."];

        var push = step.ConfigPush;
        var others = step.OtherSetups;
        string Problem<T>(ConfigRun<T> run) => $"[{(step.Skip == SetupSkip.RegistryTooOld ? Theme.Warn : Theme.Fail)}]" +
            Markup.Escape(run.Refusal?.Title ?? SessionsPresenter.FailureMessage(run.Failure, run.Detail, run.Registry, catalog) ?? "") + "[/]";
        if (push is { Ok: false })
            return [push.Refusal?.Secrets is { Count: > 0 } ? $"[{Theme.Fail}]Not backed up: the registry found values it never stores.[/] `protostar configs push` lists them." : Problem(push)];
        if (others is { Ok: false })
            return [Problem(others)];

        var backedUp = BackedUp(push?.Value);
        // Sync backs up and lists nothing: applying another setup is setup's and configs pull's to offer.
        if (others is null)
            return [backedUp];
        var offered = OfferLines(step.Offer, catalog);
        var listing = others.Value!;
        var named = Named(listing, step.CarriedConfiguration);
        var machines = step.Offer is { Applied: true } offer ? [.. listing.Snapshots.Where(m => m.MachineName != offer.Machine)] : listing.Snapshots;
        if (named.Count + machines.Count == 0)
            return [.. offered, step.CarriedConfiguration is null
                ? $"{backedUp} No {(offered.Count > 0 ? "other " : "")}configuration and no other machine's setup is in the registry{(offered.Count > 0 ? "" : " yet")}."
                : $"{backedUp} No other configuration and no other machine's setup is in the registry."];

        string Names(IEnumerable<string> names) => JoinAnd(names.Select(n => $"[{Theme.Accent}]{Markup.Escape(n)}[/]"));
        var found = new List<string>();
        if (named.Count > 0)
            found.Add($"{(named.Count == 1 ? "the configuration" : "the configurations")} {Names(named.Select(c => c.Name))}");
        if (machines.Count > 0)
            found.Add($"{(machines.Count == 1 ? "the setup of" : "the setups of")} {Names(machines.Select(s => s.MachineName))}");

        // A configuration is made to be shared, so it is the example when there is one. Otherwise the fullest machine's setup:
        // a machine just set up has little in its own yet.
        var fullest = machines.OrderByDescending(s => s.Entries).ThenByDescending(s => s.PushedAt).FirstOrDefault()?.MachineName;
        var example = named.Count > 0
            ? ShellWord.Line($"protostar configs pull {named.OrderByDescending(c => c.Entries).ThenByDescending(c => c.PushedAt).First().Name}") ?? "protostar configs pull NAME"
            : ShellWord.Line($"protostar configs pull --machine {fullest}") ?? "protostar configs pull --machine NAME";
        // Setup never applies another machine's settings unless named, so the hint says how to name one (council wave 4).
        var withSetup = fullest is not null ? ShellWord.Line($"protostar setup --settings-from {fullest}") : null;
        // --settings-from named the machine already: its lines say what came of it, and how to pick another would be noise.
        if (step.Offer is { Asked: true })
            return [.. offered, $"{backedUp} In the registry: {string.Join("; ", found)}."];
        return
        [
            .. offered,
            $"{backedUp} In the registry: {string.Join("; ", found)}.",
            step.CarriedConfiguration is { } carried
                ? $"Setup applies only the configuration your cluster carries ([{Theme.Accent}]{Markup.Escape(carried)}[/]); another is yours to choose. To see what one would change here, then apply it:"
                : step.Offer is { Answer: PullAnswer.Declined } ? "Not applied, as you chose. To see what one would change here, then apply it:"
                : "Setup applies another machine's settings only when you name it with --settings-from. To see what they would change here, then apply them:",
            $"  [{Theme.Accent}]{Markup.Escape(example)}[/]",
            .. withSetup is not null && step.CarriedConfiguration is null ? new[] { $"Or bring them with setup: [{Theme.Accent}]{Markup.Escape(withSetup)}[/]" } : [],
        ];
    }

    // What setup did with the other machine's setup it offered: what it wrote, what it could not, and the secrets still to set.
    private static List<string> OfferLines(SetupOffer? offer, IHarnessCatalog catalog)
    {
        if (offer?.Planned is not { } planned)
            return [];
        var name = $"[{Theme.Accent}]{Markup.Escape(offer.Machine)}[/]";
        if (planned.Value is not { } plan)
            return [$"[{(offer.Asked ? Theme.Fail : Theme.Warn)}]Could not compare {name}'s settings with this machine:[/] {Markup.Escape(planned.Refusal?.Title ?? SessionsPresenter.FailureMessage(planned.Failure, planned.Detail, planned.Registry, catalog) ?? "")}"];
        if (offer.Pulled is not { } pulled)
            return offer.Answer is null ? [$"This machine already has {name}'s settings, version {plan.Version}, where it can."] : [];

        var steps = plan.Items.ToDictionary(i => i.Key, i => i.Step, StringComparer.Ordinal);
        var done = pulled.Outcomes.Where(o => o.Done).ToList();
        var counts = Theme.Counts(
            (done.Count(o => steps[o.Key] == ApplyStep.Add), "added", null),
            (done.Count(o => steps[o.Key] is ApplyStep.Change or ApplyStep.Conflict), "changed", null),
            (done.Count(o => steps[o.Key] == ApplyStep.Remove), "removed", null));
        var lines = new List<string> { done.Count > 0 ? $"Applied {name}'s settings here, version {plan.Version}: {counts}." : $"Nothing of {name}'s settings was applied." };
        foreach (var failed in pulled.Outcomes.Where(o => !o.Done))
        {
            lines.Add(ConfigurationPresenter.NotApplied(failed));
            lines.AddRange(failed.Commands.Select(c => $"  To apply it by hand: {Markup.Escape(c)}"));
        }
        if (plan.MissingSecrets.Count > 0)
            lines.Add($"{Count(plan.MissingSecrets.Count, "secret value")} {name} has {(plan.MissingSecrets.Count == 1 ? "is" : "are")} not set here. Set {(plan.MissingSecrets.Count == 1 ? "it" : "them")} with [{Theme.Accent}]`protostar configs secrets`[/].");
        return lines;
    }

    /// <summary>What a backup of this machine's setup did, in one sentence, for <c>setup</c> and <c>sync</c>.</summary>
    /// <param name="push">The backup; <c>null</c> when none was tried, with a read-only access token.</param>
    internal static string BackedUp(ConfigPush? push) => push switch
    {
        null => "Not backed up: the access token is read-only.",
        // Why it went up, so a sync run only to check does not read as one that changed something (council wave 5), and what
        // changed, in a few words, so a version nobody expected is not a silent upload (council wave 6).
        { Created: true, Version: > 1, Changes: { } changes } when EntryWords.Changes(changes) is { } what =>
            $"Backed up this machine's Claude Code setup as version {push.Version}: {Markup.Escape(what)} changed since version {push.Version - 1}.",
        { Created: true, Version: > 1 } => $"Backed up this machine's Claude Code setup as version {push.Version}: its settings changed since version {push.Version - 1}.",
        { Created: true } => $"Backed up this machine's Claude Code setup as version {push.Version}.",
        // Unchanged since the last backup here, or already in the registry as that version: nothing was sent either way.
        _ => $"Settings unchanged since version {push.Version}, so nothing was backed up.",
    };

    /// <summary>Every item in <paramref name="step"/> only the user can settle, each named with its kind, then the commands that settle it.</summary>
    /// <remarks>The closing summary of <c>protostar sync</c>; the Skills and Agents steps list the same items under their own heading.</remarks>
    internal static List<string> DecisionLines(SetupStepResult step) =>
    [
        .. step.SkillDecisions.SelectMany(d => SkillDecision(d, showHarness: false, step.SkillPush is not null).Select((l, i) => i == 0 ? $"Skill {l}" : l)),
        .. step.AgentDecisions.SelectMany(d => AgentDecision(d, step.AgentPush is not null).Select((l, i) => i == 0 ? $"Agent {l}" : l)),
        .. step.MemoryDecisions.SelectMany(MemoryDecision),
        .. ConfigurationDecision(step.ClusterConfiguration),
    ];

    private static IEnumerable<string> MemoryDecision(MemoryConflict conflict) =>
    [
        $"Memory conflict in [{Theme.Accent}]{Markup.Escape(conflict.Directory)}[/]: {Markup.Escape(conflict.Copy)} is another machine's version of a file kept here.",
        $"  Merge it into the file it is beside, then delete it: [{Theme.Accent}]{Markup.Escape(Path.Combine(conflict.MemoryFolder, conflict.Copy))}[/]",
    ];

    // canPush is false with a read-only access token, when advice to push would only lead to a refusal.
    private static IEnumerable<string> SkillDecision(SkillPullEntry decision, bool showHarness, bool canPush, CheckoutSearch? found = null) =>
    [
        SkillLine(decision, showHarness),
        .. RunIn(decision.Path, found, WaysOut("skill", decision.Name, decision.Version, decision.Status == SkillPullStatus.ChangedBoth, decision.Status == SkillPullStatus.LocalChanges, canPush)),
    ];

    private static IEnumerable<string> AgentDecision(AgentPullEntry decision, bool canPush, CheckoutSearch? found = null) =>
    [
        AgentLine(decision),
        .. RunIn(decision.Path, found, WaysOut("agent", decision.Name, decision.Version, decision.Status == AgentPullStatus.ChangedBoth, decision.Status == AgentPullStatus.LocalChanges, canPush)),
    ];

    // The ways out of a decision in a checkout setup found work from that checkout, not the folder setup ran in: say where.
    private static IEnumerable<string> RunIn(string path, CheckoutSearch? found, IEnumerable<string> ways)
    {
        var list = ways.ToList();
        var checkout = found?.Found.FirstOrDefault(c => CheckoutScan.Holds(c.Directory, path));
        return checkout is null || list.Count == 0 ? list : [$"  [{Theme.Muted}]in {Markup.Escape(checkout.Directory)}:[/]", .. list];
    }

    // The ways out of a decision whose pull message does not already give them. A conflict's and a removed item's message
    // say what to do; changed both ways and local changes come with no message.
    private static IEnumerable<string> WaysOut(string kind, string name, int? version, bool changedBoth, bool localChanges, bool canPush)
    {
        string Way(string format) => Markup.Escape(ShellWord.Line(FormattableStringFactory.Create(format, name)) ?? ShellWord.Words(FormattableStringFactory.Create(format, name)));
        string[] ways = !canPush ? (!changedBoth && !localChanges ? [] :
            [
                "It cannot be backed up with a read-only access token.",
                $"take the registry's:  [{Theme.Accent}]{Way($"protostar {kind}s pull {{0}} --force")}[/] [{Theme.Muted}](overwrites your copy here)[/]",
            ])
            : changedBoth ? SkillPushPresenter.WaysOut(kind, name, version)
            : localChanges ?
            [
                $"back it up:    [{Theme.Accent}]{Way($"protostar {kind}s push {{0}}")}[/]",
                $"overwrite it:  [{Theme.Accent}]{Way($"protostar {kind}s pull {{0}} --force")}[/]",
            ]
            : [];
        return ways.Select(w => $"  {w}");
    }

    private static List<string> SignIn(SetupStepResult step)
    {
        var check = step.SessionCheck!;
        var authority = Markup.Escape(check.Registry.GetLeftPart(UriPartial.Authority));
        var account = SignInPresenter.Account(step.AccountMachines);
        if (step.TokenOverridden)
            return [$"[{Theme.Fail}]{AuthConstants.TokenEnvVar} is set[/], and its access token is used instead of any sign-in, so the one given was not stored. Unset it, or leave out --token."];
        if (step.SignIn is { } signIn)
        {
            if (!signIn.Succeeded)
                return [.. SignInPresenter.Problem(signIn)];
            if (signIn.Token is { } given)
                return [$"Signed in to [{Theme.Muted}]{authority}[/]{As(signIn.Login)} with the {Markup.Escape(AccessTokenPresenter.Describe(given))}.{account}"];
            return [$"Signed in to [{Theme.Muted}]{authority}[/]{As(signIn.Login)}.{account}"];
        }

        if (check.Token is { } token)
            return [$"Using the {Markup.Escape(AccessTokenPresenter.Describe(token))} for [{Theme.Muted}]{authority}[/]{As(check.Login)}.{account}"];
        if (check is { Verification: SessionVerification.Rejected or SessionVerification.Unreadable, Problem: { } problem })
            return [$"[{Theme.Fail}]{Markup.Escape(problem)}[/]"];

        return check.Verification == SessionVerification.Unreachable
            ? [$"[{Theme.Fail}]Could not reach the registry at[/] [{Theme.Muted}]{authority}[/] to check your session."]
            : [$"Signed in to [{Theme.Muted}]{authority}[/]{As(check.Login)}.{account}"];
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
                ? $"[{Theme.Accent}]{Markup.Escape(r.Harness.DisplayName)}[/]: [{Theme.Fail}]{Markup.Escape(r.Error!)}[/]"
                : $"[{Theme.Accent}]{Markup.Escape(r.Harness.DisplayName)}[/]: {Markup.Escape(r.Change!.Detail)} [{Theme.Muted}]({Markup.Escape(r.Change.SettingsPath)})[/]")
            .ToList();
    }

    // Why a step that talks to the registry did not run; null when it did.
    private static string? NotRun(SetupStepResult step) => step.Skip switch
    {
        SetupSkip.NotSignedIn => "Needs sign-in.",
        SetupSkip.RegistryUnreachable => RegistryUnreachable,
        SetupSkip.NoCluster => "Needs the cluster.",
        _ => null,
    };

    // What the run did with the cluster's configuration. Without one (setup on a machine that keeps to no cluster, or to one
    // that carries none) there is nothing to say yet.
    private static List<string> ClusterConfiguration(SetupStepResult step, IHarnessCatalog catalog, bool summaryFollows)
    {
        if (step.ClusterConfiguration is not { } applied)
            return ["No cluster's configuration to apply."];

        var name = $"[{Theme.Accent}]{Markup.Escape(applied.Configuration)}[/]";
        var of = $"the configuration {name} of the cluster {ClusterPresenter.Name(applied.Cluster)}";
        if (applied.Planned is not { Value: { } plan } planned)
        {
            var run = applied.Planned!;
            var message = run.Refusal?.Title ?? SessionsPresenter.FailureMessage(run.Failure, run.Detail, run.Registry, catalog) ?? "The registry could not be asked.";
            return [$"[{Theme.Fail}]{Markup.Escape(message)}[/] Nothing of {of} was written."];
        }

        var lines = new List<string>();
        if (applied.Pulled is { } pulled)
        {
            var steps = plan.Items.ToDictionary(i => i.Key, i => i.Step, StringComparer.Ordinal);
            var done = pulled.Outcomes.Where(o => o.Done).ToList();
            var counts = Theme.Counts(
                (done.Count(o => steps[o.Key] == ApplyStep.Add), "added", null),
                (done.Count(o => steps[o.Key] is ApplyStep.Change or ApplyStep.Conflict), "changed", null),
                (done.Count(o => steps[o.Key] == ApplyStep.Remove), "removed", null));
            lines.Add(done.Count > 0 ? $"Applied {of}, version {plan.Version}: {counts}." : $"Nothing of {of} was applied.");
            lines.AddRange(done.Select(o => $"  {Markup.Escape(o.Key)}"));
            foreach (var failed in pulled.Outcomes.Where(o => !o.Done))
            {
                lines.Add(ConfigurationPresenter.NotApplied(failed));
                lines.AddRange(failed.Commands.Select(c => $"  To apply it by hand: {Markup.Escape(c)}"));
            }

            var untied = plan.Items.Count(i => i.Write is not null && i.Flags.Count > 0 && i.Step != ApplyStep.Conflict);
            if (untied > 0 && !pulled.Flagged)
                lines.Add($"{Entries(untied)} tied to its machine not written, as you chose.");
            if (!pulled.LedgerWritten)
                lines.Add($"[{Theme.Warn}]Could not record this apply in config-ledger.json, so the next one cannot tell what it wrote.[/]");
        }
        else
        {
            lines.Add(applied.Answer switch
            {
                PullAnswer.NoTerminal => $"Nothing was written: {of} would change {Entries(applied.Unasked)} here, and {Terminal.WhyNotAsked}.",
                PullAnswer.Declined => $"Nothing of {of} was written, as you chose.",
                _ => $"This machine already has {of}, version {plan.Version}{(applied.Conflicts > 0 ? ", except where it differs here" : "")}.",
            });
        }

        if (applied.Conflicts > 0 && summaryFollows)
            lines.Add($"{Entries(applied.Conflicts)} changed here and in {name} since the last apply {(applied.Conflicts == 1 ? "is" : "are")} left as {(applied.Conflicts == 1 ? "it is" : "they are")} here.");
        if (!summaryFollows)
            lines.AddRange(ConfigurationDecision(applied));
        if (plan.MissingSecrets.Count > 0)
            lines.Add($"{Count(plan.MissingSecrets.Count, "secret value")} {name} names {(plan.MissingSecrets.Count == 1 ? "is" : "are")} not set here. Set them with [{Theme.Accent}]`protostar configs secrets`[/].");
        return lines;
    }

    // What the cluster's configuration leaves to the person, each with the command that settles it.
    private static IEnumerable<string> ConfigurationDecision(ClusterConfigurationResult? applied)
    {
        if (applied?.Planned?.Value is not { } plan)
            yield break;

        var name = $"[{Theme.Accent}]{Markup.Escape(applied.Configuration)}[/]";
        var pull = ShellWord.Line($"protostar configs pull {applied.Configuration}") ?? ShellWord.Words($"protostar configs pull {applied.Configuration}");
        if (applied.Unasked > 0)
        {
            yield return $"Configuration {name}: {Count(applied.Unasked, "change")} to this machine not written, as {Terminal.WhyNotAsked}.";
            yield return $"  apply it after a preview:  [{Theme.Accent}]{Markup.Escape(pull)}[/]";
            yield return $"  apply it without asking:   [{Theme.Accent}]{Markup.Escape(pull)} --yes[/]";
        }

        if (applied.Conflicts > 0)
        {
            yield return $"Configuration {name}: {Entries(applied.Conflicts)} changed here and in it since the last apply.";
            yield return $"  take the configuration's:  [{Theme.Accent}]{Markup.Escape(plan.Source.Command)}[/] [{Theme.Muted}](overwrites them here)[/]";
        }
    }

    private static List<string> Cluster(SetupStepResult step) => step.ClusterProblem is { } problem
        ? ClusterPresenter.ProblemLines(problem, "Skills, agents and memory were not synced.")
        : [$"Skills, agents and memory keep to the cluster {ClusterPresenter.Name(step.Cluster!.Name)}.", .. ClusterPresenter.NewsLines(step.Cluster)];

    private static string? Counts(string verb, params (int N, string What, string? Style)[] counts) =>
        Theme.Counts(counts) is { } text ? $"{verb}: {text}." : null;

    private static string Moved(string? pushed, string? pulled, int decisions, bool canPush) =>
        pushed is null && pulled is null
            ? $"Nothing {(decisions > 0 ? "else " : "")}to {(canPush ? "push or " : "")}pull."
            : string.Join(' ', new[] { pushed, pulled }.OfType<string>());

    private static string OtherProjects(int count) => count > 0 ? $" [{Theme.Muted}]{count} left for other projects' checkouts.[/]" : "";

    // The first lines of a long list, then how many more there are and the command that shows them.
    private static IEnumerable<string> Capped(IReadOnlyCollection<string> lines, string listCommand) =>
        lines.Count <= MaxSkillLines ? lines
            : lines.Take(MaxSkillLines).Append($"[{Theme.Muted}]... and {lines.Count - MaxSkillLines} more. `{listCommand}` lists them all.[/]");

    // What moved, then a line per skill that was pushed, pulled or had a problem. A skill the push held back because it
    // changed, was deleted or was renamed in the registry is left to the pull, which lists it, so it is counted here only
    // when the pull did not run. A project skill held back because its checkout is off the default branch (cli#78) is said
    // once: by the pull when it compared that copy, otherwise (a skill new on the branch, say) by the push.
    // Decisions are listed uncapped, each with its way out, unless a summary will list them.
    private static List<string> Skills(SetupStepResult step, IHarnessCatalog catalog, bool summaryFollows)
    {
        if (NotRun(step) is { } reason)
            return [reason];

        var (push, pull, decisions) = (step.SkillPush, step.Skills!, step.SkillDecisions);
        var saidByPull = pull.Entries.Where(e => e.Status == SkillPullStatus.OffDefaultBranch).Select(e => e.Path).ToHashSet(StringComparer.Ordinal);
        bool PushOnly(SkillPushEntry e) => e.Outcome.Status == SkillPushStatus.OffDefaultBranch && !saidByPull.Contains(e.Skill.Path);
        int Pushed(params SkillPushStatus[] any) => push?.Entries.Count(e => any.Contains(e.Outcome.Status)) ?? 0;
        int Pulled(SkillPullStatus status) => pull.Entries.Count(e => e.Status == status);
        var pullFailure = SkillPullPresenter.FailureMessage(pull.Failure, pull.Detail, pull.Registry, catalog);

        var pushed = push is not null && SkillPushPresenter.FailureMessage(push, catalog) is { } pushFailure
            ? $"Push: [{Theme.Fail}]{Markup.Escape(pushFailure)}[/]"
            : Counts("Pushed",
                (Pushed(SkillPushStatus.Created), "backed up", null),
                (pullFailure is null ? 0 : Pushed(SkillPushStatus.Stale, SkillPushStatus.Removed), HeldBack, Theme.Warn),
                (push?.Entries.Count(PushOnly) ?? 0, "not uploaded from this branch", Theme.Warn),
                (Pushed(SkillPushStatus.Refused, SkillPushStatus.Conflict, SkillPushStatus.Failed), "not backed up", Theme.Fail));
        var pulled = pullFailure is not null
            ? $"Pull: [{Theme.Fail}]{Markup.Escape(pullFailure)}[/]"
            : Counts("Pulled",
                (Pulled(SkillPullStatus.Installed), "installed", null),
                (Pulled(SkillPullStatus.Updated), "updated", null),
                (Pulled(SkillPullStatus.FollowedRename), "renamed here to follow the registry", null),
                (Pulled(SkillPullStatus.OffDefaultBranch), "not written on this branch", Theme.Warn),
                (Pulled(SkillPullStatus.Failed), "failed", Theme.Fail),
                (Pulled(SkillPullStatus.Unknown), "left as they are: the registry gave no answer about them", Theme.Fail));

        var showHarness = pull.Entries.Select(e => e.Harness.Id).Distinct().Count() > 1;
        var pushLines = (push?.Entries ?? [])
            .Where(e => e.Outcome.Status is SkillPushStatus.Created or SkillPushStatus.Failed ||
                PushOnly(e) ||
                (!summaryFollows && e.Outcome.Status is SkillPushStatus.Refused or SkillPushStatus.Conflict))
            .Select(e => Markup.Escape(e.Outcome.ProjectName is { } project ? $"{e.Skill.Name} ({project})" : e.Skill.Name) + ": " +
                SkillPushPresenter.Describe(e.Outcome));
        var pullLines = pull.Entries
            .Where(e => e.Status is not (SkillPullStatus.UpToDate or SkillPullStatus.OtherProject) && !e.Dismissed && !decisions.Contains(e))
            .Select(e => SkillLine(e, showHarness) + NewFrom(step, e.Name, e.Project, e.Status == SkillPullStatus.Installed));
        return
        [
            Moved(pushed, pulled, decisions.Count, push is not null) + (summaryFollows ? "" : OtherProjects(pull.Entries.Count(e => e.Status == SkillPullStatus.OtherProject && !e.InACheckout))),
            .. Capped(pushLines.ToList(), "protostar skills list"),
            .. Capped(pullLines.ToList(), "protostar skills list"),
            .. new[] { push?.Warning, pull.Warning }.OfType<string>().Distinct().Select(w => $"[{Theme.Warn}]{Markup.Escape(w)}[/]"),
            .. summaryFollows ? [] : decisions.SelectMany(d => SkillDecision(d, showHarness, push is not null, step.Checkouts)),
            .. summaryFollows ? [] : HeldLines(step),
        ];
    }

    private static string SkillLine(SkillPullEntry e, bool showHarness) =>
        (showHarness ? $"[{Theme.Muted}]{Markup.Escape(e.Harness.Id)}[/] " : "") +
        Markup.Escape(e.Project is { } project ? $"{e.Name} ({project})" : e.Name) + ": " + SkillPullPresenter.Describe(e);

    private static string AgentLine(AgentPullEntry e) =>
        Markup.Escape(e.Project is { } project ? $"{e.Name} ({project})" : e.Name) + ": " + AgentPullPresenter.Describe(e);

    // The agents' copy of Skills. A registry too old for agents is skipped, not failed, so it reads as a warning.
    private static List<string> Agents(SetupStepResult step, IHarnessCatalog catalog, bool summaryFollows)
    {
        if (NotRun(step) is { } reason)
            return [reason];

        var (push, pull, decisions) = (step.AgentPush, step.AgentPull!, step.AgentDecisions);
        var saidByPull = pull.Entries.Where(e => e.Status == AgentPullStatus.OffDefaultBranch).Select(e => e.Path).ToHashSet(StringComparer.Ordinal);
        bool PushOnly(AgentPushEntry e) => e.Outcome.Status == AgentPushStatus.OffDefaultBranch && !saidByPull.Contains(e.Agent.Path);
        int Pushed(params AgentPushStatus[] any) => push?.Entries.Count(e => any.Contains(e.Outcome.Status)) ?? 0;
        int Pulled(AgentPullStatus status) => pull.Entries.Count(e => e.Status == status);
        var pullFailure = AgentPullPresenter.FailureMessage(pull.Failure, pull.Detail, pull.Registry, catalog);

        var pushed = push is not null && AgentPushPresenter.FailureMessage(push, catalog) is { } pushFailure
            ? $"Push: [{Theme.Fail}]{Markup.Escape(pushFailure)}[/]"
            : Counts("Pushed",
                (Pushed(AgentPushStatus.Created), "backed up", null),
                (pullFailure is null ? 0 : Pushed(AgentPushStatus.Stale, AgentPushStatus.Removed), HeldBack, Theme.Warn),
                (push?.Entries.Count(PushOnly) ?? 0, "not uploaded from this branch", Theme.Warn),
                (Pushed(AgentPushStatus.Refused, AgentPushStatus.Conflict, AgentPushStatus.Failed), "not backed up", Theme.Fail));
        var pulled = pullFailure is not null
            ? $"Pull: [{(step.Skip == SetupSkip.RegistryTooOld ? Theme.Warn : Theme.Fail)}]{Markup.Escape(pullFailure)}[/]"
            : Counts("Pulled",
                (Pulled(AgentPullStatus.Installed), "installed", null),
                (Pulled(AgentPullStatus.Updated), "updated", null),
                (Pulled(AgentPullStatus.FollowedRename), "renamed here to follow the registry", null),
                (Pulled(AgentPullStatus.OffDefaultBranch), "not written on this branch", Theme.Warn),
                (Pulled(AgentPullStatus.Failed), "failed", Theme.Fail),
                (Pulled(AgentPullStatus.Unknown), "left as they are: the registry gave no answer about them", Theme.Fail));

        var pushLines = (push?.Entries ?? [])
            .Where(e => e.Outcome.Status is AgentPushStatus.Created or AgentPushStatus.Failed ||
                PushOnly(e) ||
                (!summaryFollows && e.Outcome.Status is AgentPushStatus.Refused or AgentPushStatus.Conflict))
            .Select(e => Markup.Escape(e.Outcome.ProjectName is { } project ? $"{e.Agent.Name} ({project})" : e.Agent.Name ?? e.Agent.RelativePath) + ": " +
                AgentPushPresenter.Describe(e.Outcome));
        var pullLines = pull.Entries
            .Where(e => e.Status is not (AgentPullStatus.UpToDate or AgentPullStatus.OtherProject) && !e.Dismissed && !decisions.Contains(e))
            .Select(e => AgentLine(e) + NewFrom(step, e.Name, e.Project, e.Status == AgentPullStatus.Installed));
        return
        [
            Moved(pushed, pulled, decisions.Count, push is not null) + (summaryFollows ? "" : OtherProjects(pull.Entries.Count(e => e.Status == AgentPullStatus.OtherProject && !e.InACheckout))),
            .. Capped(pushLines.ToList(), "protostar agents list"),
            .. Capped(pullLines.ToList(), "protostar agents list"),
            .. new[] { push?.Warning, pull.Warning }.OfType<string>().Distinct().Select(w => $"[{Theme.Warn}]{Markup.Escape(w)}[/]"),
            .. summaryFollows ? [] : decisions.SelectMany(d => AgentDecision(d, push is not null, step.Checkouts)),
            .. summaryFollows ? [] : HeldLines(step),
        ];
    }

    // After an item the pull installed that another machine added since this machine last synced: which machine (cli#307).
    private static string NewFrom(SetupStepResult step, string name, string? project, bool installed) =>
        installed && step.New.FirstOrDefault(i => i.Name == name && i.Project == project) is { } item
            ? $" [{Theme.Muted}](new, from {Markup.Escape(item.Machine ?? "another machine")})[/]"
            : "";

    /// <summary>One line for each new item left in the registry because the person said no, with the command that installs it.</summary>
    /// <remarks>
    /// Also in the summary of <c>sync</c>, which says what was left out. An item declined on an earlier sync says so: it is
    /// not asked about again until the registry has a later version, or until its pull installs it (cli#316).
    /// </remarks>
    internal static IEnumerable<string> HeldLines(SetupStepResult step) => step.HeldNew.Select(i =>
    {
        var kind = i.Kind == ClusterItemKind.Agent ? "agents" : "skills";
        var name = Markup.Escape(i.Project is { } project ? $"{i.Name} ({project})" : i.Name);
        var pull = Markup.Escape(ShellWord.Inline($"protostar {kind} pull {i.Name}"));
        var from = Markup.Escape(i.Machine ?? "another machine");
        return i.DeclinedBefore
            ? $"{name}: [{Theme.Warn}]not installed, as you chose before[/] (from {from}); not asked again until it changes. {pull} installs it."
            : $"{name}: [{Theme.Warn}]not installed, as you chose[/] (new, from {from}); not asked again until it changes. {pull} installs it.";
    });

    private static List<string> Memory(SetupStepResult step, IHarnessCatalog catalog, bool summaryFollows)
    {
        if (NotRun(step) is { } reason)
            return [reason];

        var (push, pull) = (step.MemoryPush, step.MemoryPull!);
        var pushed = push is null ? null
            : SessionsPresenter.FailureMessage(push.Failure, push.Detail, push.Registry, catalog) is { } pushFailure
            ? $"Push: [{Theme.Fail}]{Markup.Escape(pushFailure)}[/]"
            : Counts("Pushed",
                (push.Folders.Sum(f => f.Uploaded), "backed up", null),
                (push.Folders.Sum(f => f.Deleted), "recorded as deleted", null),
                (push.Folders.Count(f => f.Error is not null), push.Folders.Count(f => f.Error is not null) == 1 ? "project not backed up" : "projects not backed up", Theme.Fail));
        var pulled = pull.NoHarness ? "No supported harness that keeps agent memory was found on this machine."
            : SessionsPresenter.FailureMessage(pull.Failure, pull.Detail, pull.Registry, catalog) is { } pullFailure
            ? $"Pull: [{Theme.Fail}]{Markup.Escape(pullFailure)}[/]"
            : Counts("Pulled", (pull.Written, "written", null), (pull.Updated, "updated", null));

        // A file deleted on purpose stays deleted on every run, so only `memories pull` mentions it. The summary of sync
        // lists conflicts, refused files and what was left out.
        bool Show(MemoryPullNote note) => note.Kind is not (MemoryPullNoteKind.DeletedHere or MemoryPullNoteKind.DeletedEverywhere) &&
            !(summaryFollows && note.Kind is MemoryPullNoteKind.Conflicted or MemoryPullNoteKind.Refused);
        List<string> lines =
        [
            Moved(pushed, pulled, step.MemoryDecisions.Count, push is not null),
            .. (push?.Folders ?? []).Where(f => f.Error is not null)
                .Select(f => $"[{Theme.Accent}]{Markup.Escape(f.ProjectName ?? f.Directory)}[/]: [{Theme.Fail}]{Markup.Escape(f.Error!)}[/]"),
            .. MemoryPresenter.FolderLines(pull, Show),
        ];
        if (summaryFollows)
            return lines;
        if (push is not null)
            lines.AddRange(MemoryPresenter.ProblemLines(push));
        lines.AddRange(step.MemoryDecisions.Where(c => !c.FromThisPull).SelectMany(MemoryDecision));
        lines.AddRange(NotHere(pull.NotHere));
        return lines;
    }

    /// <summary>The projects with memory and no checkout on this machine, and what to do about it. Also in the summary of <c>sync</c>.</summary>
    internal static IEnumerable<string> NotHere(IReadOnlyList<MemoryPullAbsent> projects) => projects.Count == 0 ? [] :
    [
        $"Memory with no checkout on this machine: {MemoryPresenter.Names(projects)}.",
        $"  Clone one, then run [{Theme.Accent}]`protostar sync`[/] in it. If one is cloned already, name the folder it is in with [{Theme.Accent}]`protostar setup --projects DIR`[/].{MemoryPresenter.AllNames(projects)}",
    ];

    private static List<string> Mcp(SetupStepResult step)
    {
        var mcp = step.McpRegistration!;
        return mcp.Outcome switch
        {
            McpRegistrationOutcome.Registered => ["Registered `protostar mcp` with Claude Code (user scope), so agents can search your history and memory."],
            McpRegistrationOutcome.AlreadyRegistered => ["Claude Code already has a server named protostar; left as it is."],
            McpRegistrationOutcome.NoClaudeCommand => ["The `claude` command was not found. To let Claude Code use protostar, run:"],
            _ => [$"[{Theme.Fail}]claude could not register it:[/] {Markup.Escape(mcp.Detail ?? "")}", "Run it yourself with:"],
        };
    }

    private static List<string> Sessions(SetupStepResult step, IHarnessCatalog catalog, FormattableString pushCommand)
    {
        var status = step.SessionStatus!;
        if (SessionsPresenter.FailureMessage(status.Failure, status.Detail, status.Registry, catalog) is { } failure)
            return [$"[{Theme.Fail}]{Markup.Escape(failure)}[/]"];

        var backlog = step.Backlog!;
        if (step.Backup is { } backup)
        {
            // The backup's own summary was printed when it finished; this line only places it among the steps.
            return backup.Complete
                ? [$"Backed up {Count(backlog.Sessions, "session")} ({SessionsPresenter.Bytes(backlog.Bytes)}).", .. HooksNote(step)]
                : backup.Stopped
                    ? [$"Stopped part way. Nothing is lost: run {Markup.Escape(ShellWord.Inline(pushCommand))} to carry on.", .. HooksNote(step)]
                    : [$"Not everything was backed up. Run {Markup.Escape(ShellWord.Inline(pushCommand))} to retry.", .. HooksNote(step)];
        }

        if (backlog.Transcripts == 0)
            return status.Transcripts.Count == 0 ? ["No session transcripts on this machine yet.", .. HooksNote(step)] : [$"All {Count(status.Transcripts.Count, "transcript")} backed up."];

        var pending = $"{Pending(backlog)}.";
        var reason = step.Skip switch
        {
            SetupSkip.NotSignedIn => "Needs sign-in.",
            SetupSkip.RegistryUnreachable => RegistryUnreachable,
            SetupSkip.ReadOnlyToken => AccessTokenPresenter.ReadOnly,
            SetupSkip.Declined => "You chose not to back them up now.",
            _ when Terminal.NoInput is not null => $"Not backed up now, the default, as {Terminal.WhyNotAsked}.",
            _ => "No terminal to ask on, and --yes was not given.",
        };
        return [$"{reason} {pending}"];
    }

    private static bool ConfirmBackup(SessionBacklog backlog)
    {
        using var paused = Waiting.Pause();
        AnsiConsole.MarkupLine($"{Pending(backlog)}.");
        return Terminal.Confirm("Back up now?", safeDefault: false);
    }

    private static Func<SessionBacklog, Func<IProgress<SessionSyncProgress>?, Task<SessionSyncResult>>, Task<SessionSyncResult>> RunBackupAsync(
        IHarnessCatalog catalog, string? registry) => async (backlog, sync) =>
    {
        using var paused = Waiting.Pause();
        AnsiConsole.MarkupLine($"{Pending(backlog)}. Backing them up now, newest first; Ctrl+C stops cleanly and the next push carries on.");
        var result = await SessionsPresenter.WithProgressAsync(registry, sync);
        SessionsPresenter.RenderSync(result, catalog);
        return result;
    };

    private static string Pending(SessionBacklog backlog) =>
        $"{Count(backlog.Sessions, "session")}, {SessionsPresenter.Bytes(backlog.Bytes)} not backed up yet";

    private static string As(string? login) => login is { Length: > 0 } ? $" as [{Theme.Accent}]{Markup.Escape(login)}[/]" : string.Empty;

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    private static string Entries(int n) => n == 1 ? "1 entry" : $"{n} entries";

    // A settings step that wrote something and left only what needs the claude command.
    private static bool Applied(SetupStepResult step) => step is { Outcome: SetupOutcome.Skipped, Skip: SetupSkip.NoClaudeCommand }
        && (step.Offer?.Applied == true || step.ClusterConfiguration?.Pulled?.Outcomes.Any(o => o.Done) == true);

    /// <summary>For a settings step skipped for want of the <c>claude</c> command, how many entries wait for it and whose they are.</summary>
    internal static (int Count, string Of) WaitingForClaude(SetupStepResult step) => step switch
    {
        { Skip: not SetupSkip.NoClaudeCommand } => (0, ""),
        { Offer: { Pulled: { } pulled } offer } => (pulled.Skipped.Count, $"[{Theme.Accent}]{Markup.Escape(offer.Machine)}[/]'s settings"),
        { ClusterConfiguration: { Pulled: { } pulled } applied } => (pulled.Skipped.Count, $"the configuration [{Theme.Accent}]{Markup.Escape(applied.Configuration)}[/]"),
        _ => (0, ""),
    };
}
