using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Spectre.Console;

namespace Protostar.Cli.Configurations;

/// <summary>The console face of <c>configs pull</c>: the preview, the questions and what was done.</summary>
internal static partial class ConfigurationPresenter
{
    /// <summary>Says why there is no plan to show and returns the exit code; <c>null</c> when there is one, which <see cref="ConfirmPull"/> shows.</summary>
    /// <param name="run">The plan, or why there is none.</param>
    /// <param name="catalog">The harnesses, for failure messages.</param>
    public static int? RenderPullPlan(ConfigRun<PullPlan> run, IHarnessCatalog catalog)
    {
        if (run.Refusal?.Secrets is { Count: > 0 } secrets)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not compared: the registry found values in this machine's setup it never takes. Nothing was written.[/]");
            foreach (var secret in secrets)
                Theme.Line($"  {Markup.Escape(secret.Key)}  [{Theme.Muted}]{Markup.Escape(secret.Type)}[/]");
            Theme.Line($"Update protostar with {Command("protostar update")}.");
            return 1;
        }

        return Failed(run, catalog);
    }

    /// <summary>The preview of a pull as a <see cref="Cli.PlanView"/>: where it comes from, then each entry under what the pull does with it, then the counts.</summary>
    /// <param name="plan">The pull.</param>
    /// <param name="force"><c>--force</c>.</param>
    /// <param name="verbose"><c>--verbose</c>: each entry by its key, with its value in full, instead of in words.</param>
    internal static PlanView PlanView(PullPlan plan, bool force, bool verbose = false)
    {
        var view = new PlanView(
            $"This pulls [{Theme.Accent}]{Markup.Escape(plan.Source.Name)}[/] ({Markup.Escape(plan.Source.Describe)}, version {plan.Version}) " +
            $"onto this machine ({Markup.Escape(plan.ThisMachine.OperatingSystem)}).");
        AddPlan(view, plan, force, verbose: verbose);
        return view.Note(Markup.Escape(string.Join(", ", PlanCounts(plan)) + "."));
    }

    /// <summary>Adds a pull's entries to <paramref name="view"/>, one group per thing the pull does with them, as <c>configs pull</c> shows them and setup's plan repeats them.</summary>
    /// <param name="view">The plan to add to.</param>
    /// <param name="plan">The pull.</param>
    /// <param name="force"><c>--force</c>: conflicts are written as the source has them.</param>
    /// <param name="depth">How far under the group before its groups sit: 1 in setup's plan, under the settings they come from.</param>
    /// <param name="verbose"><c>--verbose</c>: each entry by its key, with its value in full, as JSON; otherwise in a few words (<see cref="EntryWords"/>).</param>
    /// <remarks>Every entry has a line either way, and every held-back value this machine lacks is named: only how they read changes (council wave 6).</remarks>
    internal static void AddPlan(PlanView view, PullPlan plan, bool force, int depth = 0, bool verbose = false)
    {
        var source = plan.Source.Name;
        var sections = new (ApplyStep Step, string Heading)[]
        {
            (ApplyStep.Add, "To add"),
            (ApplyStep.Change, "To change"),
            (ApplyStep.Remove, $"To remove (an earlier pull of {source} wrote them, and they are unchanged here)"),
            (ApplyStep.Conflict, force
                ? $"Conflicts, changed here and on {source} since the last pull ({source}'s side is written, --force)"
                : $"Conflicts, changed here and on {source} since the last pull (written only with --force)"),
            (ApplyStep.KeptHere, "Kept as they are here"),
            (ApplyStep.NotWritten, "Not written"),
        };
        foreach (var (step, heading) in sections)
            view.Group(Markup.Escape(heading), plan.Items.Where(i => i.Step == step).Select(i => PlanItem(i, source, verbose)), depth);

        if (plan.MissingSecrets.Count > 0)
        {
            view.Group(Markup.Escape($"Secret values {source} has and this machine does not (the registry never holds them)"),
                plan.MissingSecrets.Select(key => verbose ? new PlanItem(Markup.Escape(key)) : SecretItem(key)), depth);
            view.Note($"Set them here with {Command("protostar configs secrets")}.");
        }
    }

    /// <summary>A pull's counts, "4 to add, 9 already the same", zeros left out.</summary>
    internal static IEnumerable<string> PlanCounts(PullPlan plan) => new[]
    {
        (plan.Items.Count(i => i.Step == ApplyStep.Add), "to add"),
        (plan.Items.Count(i => i.Step == ApplyStep.Change), "to change"),
        (plan.Items.Count(i => i.Step == ApplyStep.Remove), "to remove"),
        (plan.Items.Count(i => i.Step == ApplyStep.Conflict), "in conflict"),
        (plan.Items.Count(i => i.Step == ApplyStep.KeptHere), "kept as they are here"),
        (plan.Items.Count(i => i.Step == ApplyStep.NotWritten), "not written"),
        (plan.Equal, "already the same"),
    }.Where(c => c.Item1 > 0).Select(c => $"{c.Item1} {c.Item2}");

    /// <summary>How <c>sync</c> and <c>setup</c> ask about the configuration of the cluster they keep to: the preview, then the question <c>configs pull</c> asks.</summary>
    /// <param name="yes"><c>--yes</c>: write without asking, as a container does.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <param name="json"><c>--json</c>: standard output holds only the result, so nothing is shown and nothing asked; <paramref name="yes"/> alone decides.</param>
    /// <param name="verbose"><c>--verbose</c>: the preview's values in full.</param>
    public static Func<PullPlan, Sync.PullAnswer> AskForCluster(bool yes, bool inputRedirected, bool json = false, bool verbose = false) => plan =>
    {
        if (json)
            return yes ? Sync.PullAnswer.Write : Sync.PullAnswer.NoTerminal;

        using var paused = Waiting.Pause();
        AnsiConsole.WriteLine();
        var (exit, flagged) = ConfirmPull(plan, yes, inputRedirected, force: false, verbose);
        return exit switch
        {
            null => flagged ? Sync.PullAnswer.Write : Sync.PullAnswer.WriteUntied,
            0 => Sync.PullAnswer.Declined,
            _ => Sync.PullAnswer.NoTerminal,
        };
    };

    /// <summary>Shows the plan and asks whether to write it; returns the answers, or the exit code when nothing is to be written.</summary>
    /// <param name="plan">The plan to show.</param>
    /// <param name="yes"><c>--yes</c>: write everything chosen, entries tied to the source's machine included, without asking.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <param name="force"><c>--force</c>.</param>
    /// <param name="verbose"><c>--verbose</c>: the preview's values in full.</param>
    /// <returns><c>Exit</c> to stop with that code; otherwise whether to write the entries tied to the source's machine.</returns>
    /// <remarks>The plan is the question's: printed whole, then the question under it, as every plan is (cli#336).</remarks>
    public static (int? Exit, bool Flagged) ConfirmPull(PullPlan plan, bool yes, bool inputRedirected, bool force, bool verbose = false)
    {
        var view = PlanView(plan, force, verbose);
        var plain = plan.Chosen(force, flagged: false).Count;
        var flagged = plan.Chosen(force, flagged: true).Count - plain;
        if (plain + flagged == 0 || yes)
        {
            view.Print();
            return (null, true);
        }

        if (inputRedirected)
        {
            view.Print();
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Nothing was written: confirmation is needed and {Terminal.WhyNotAsked}. Pass --yes to write without asking.[/]");
            return (1, false);
        }

        var source = Markup.Escape(plan.Source.Name);
        // Only entries tied to the source: the one question is about them.
        if (plain == 0)
        {
            if (view.Ask($"Write the {flagged} entr{(flagged == 1 ? "y" : "ies")} tied to {source} (marked above)?", yesByDefault: false))
                return (null, true);
            AnsiConsole.MarkupLine("Nothing was written.");
            return (0, false);
        }

        if (!view.Ask(plain == 1 ? "Write this change to this machine?" : $"Write these {plain} changes to this machine?", yesByDefault: false))
        {
            AnsiConsole.MarkupLine("Nothing was written.");
            return (0, false);
        }

        var also = $"Also write the {flagged} entr{(flagged == 1 ? "y" : "ies")} tied to {source} (marked above)?";
        var withFlagged = flagged > 0 && Terminal.Confirm(Cli.PlanView.Question(also, yesByDefault: false), also);
        return (null, withFlagged);
    }

    /// <summary>Says what the pull wrote, what it could not, what is left to decide, and how the backup that followed went.</summary>
    /// <param name="pulled">What the pull did.</param>
    /// <param name="backup">The backup of this machine's setup after the pull (<see cref="IConfigurationService.BackUpAsync"/>); <c>null</c> when nothing was written, so none was tried.</param>
    /// <param name="catalog">The harnesses, for a failed backup's message.</param>
    public static int RenderPulled(ConfigPulled pulled, ConfigRun<ConfigPush>? backup = null, IHarnessCatalog? catalog = null)
    {
        var plan = pulled.Plan;
        var source = plan.Source.Name;
        var steps = plan.Items.ToDictionary(i => i.Key, i => i.Step, StringComparer.Ordinal);
        var done = pulled.Outcomes.Where(o => o.Done).ToList();
        var failed = pulled.Failed;
        var skipped = pulled.Skipped;

        if (pulled.Outcomes.Count == 0 && plan.Items.Any(i => i.Write is not null))
        {
            AnsiConsole.MarkupLine("Nothing was written.");
        }
        else if (pulled.Outcomes.Count == 0)
        {
            AnsiConsole.MarkupLine($"{Theme.Done}Nothing to write: this machine already has [{Theme.Accent}]{Markup.Escape(source)}[/]'s setup, version {plan.Version}, where it can.");
        }
        else if (done.Count > 0)
        {
            var counts = new[]
            {
                (done.Count(o => steps[o.Key] == ApplyStep.Add), "added"),
                (done.Count(o => steps[o.Key] is ApplyStep.Change or ApplyStep.Conflict), "changed"),
                (done.Count(o => steps[o.Key] == ApplyStep.Remove), "removed"),
            }.Where(c => c.Item1 > 0).Select(c => $"{c.Item1} {c.Item2}");
            AnsiConsole.MarkupLine(
                $"{Theme.Done}Pulled [{Theme.Accent}]{Markup.Escape(source)}[/]'s setup, version {plan.Version}: {Markup.Escape(string.Join(", ", counts))}.");
            foreach (var outcome in done)
            {
                Theme.Line($"  {Markup.Escape(outcome.Key)}");
                foreach (var command in outcome.Commands)
                    Theme.Line($"    [{Theme.Muted}]ran[/] {Markup.Escape(command)}");
            }
        }

        foreach (var outcome in pulled.Outcomes.Where(o => !o.Done))
        {
            Theme.Line(NotApplied(outcome));
            if (outcome.Commands.Count > 0)
            {
                AnsiConsole.MarkupLine(outcome.Commands.Any(c => c.Contains(ConfigApply.SecretPlaceholder, StringComparison.Ordinal))
                    ? "  To apply it by hand, with this machine's secret values in place of the placeholders:"
                    : "  To apply it by hand:");
                foreach (var command in outcome.Commands)
                    Theme.Line($"    {Markup.Escape(command)}");
            }
        }

        // A partly applied pull is not a broken setup: say what stands and what the next run does.
        if (failed.Count > 0)
        {
            Theme.Line(done.Count > 0
                ? $"{Theme.Warning}[{Theme.Warn}]{failed.Count} of {done.Count + failed.Count} entries not applied;[/] the {(done.Count == 1 ? "1 entry" : $"{done.Count} entries")} written above {(done.Count == 1 ? "is" : "are")} in place. " +
                    $"Run {Command(plan.Source.Again)} again once each is fixed: it writes only what is still missing."
                : $"{Theme.Warning}[{Theme.Warn}]Nothing was applied.[/] Run {Command(plan.Source.Again)} again once each is fixed.");
        }

        // Left only for want of an optional tool: amber, exit 0, and the one thing to do later.
        if (skipped.Count > 0)
            Theme.Line(SkippedLine(skipped.Count, failed.Count > 0 ? 0 : done.Count, plan.Source.Again));

        var exit = failed.Count > 0 ? 1 : 0;
        var conflicts = plan.Items.Count(i => i.Step == ApplyStep.Conflict && i.Write is not null);
        if (conflicts > 0 && !pulled.Force)
        {
            Theme.Line($"{Theme.Decision}{conflicts} conflict{(conflicts == 1 ? " is" : "s are")} left as {(conflicts == 1 ? "it is" : "they are")} here. To write {Markup.Escape(source)}'s side:");
            Theme.Line($"  {Command(plan.Source.Command)}");
            exit = 1;
        }

        var flagged = plan.Items.Count(i => i.Write is not null && i.Flags.Count > 0 && (i.Step != ApplyStep.Conflict || pulled.Force));
        if (flagged > 0 && !pulled.Flagged)
            Theme.Line($"{Theme.NothingYet}{flagged} entr{(flagged == 1 ? "y" : "ies")} tied to {Markup.Escape(source)} not written, as you chose.");

        if (!pulled.LedgerWritten)
            Theme.Line($"{Theme.Warning}[{Theme.Warn}]Could not record this pull in config-ledger.json, so the next pull cannot tell what this one wrote.[/]");

        // Backed up in the same run, so `status` reads the pulled settings as in step and `sync` has nothing to send (council
        // wave 6). A read-only access token backs nothing up, which is what it is for: nothing to say.
        if (backup is { Ok: true, Value: { Created: true } push })
            Theme.Line($"{Theme.Done}{Setup.SetupPresenter.BackedUp(push)}");
        else if (backup is { Ok: false } && backup.Failure != Sessions.SessionSyncFailure.ReadOnlyToken)
            Theme.Line($"{Theme.Warning}[{Theme.Warn}]Not backed up: {Markup.Escape(backup.Refusal?.Title ?? (catalog is null ? null : Sessions.SessionsPresenter.FailureMessage(backup.Failure, backup.Detail, backup.Registry, catalog)) ?? "the registry did not say why")}[/] " +
                $"{Command("protostar sync")} backs it up later.");

        return exit;
    }

    /// <summary>The line for an entry a pull did not write: amber and "skipped" when only an optional tool is missing, otherwise red.</summary>
    internal static string NotApplied(ConfigurationWriteOutcome outcome) => outcome.Optional
        ? $"{Theme.Warning}[{Theme.Warn}]Skipped: {Markup.Escape(outcome.Key)}: {Markup.Escape(outcome.Problem ?? "")}[/]"
        : $"{Theme.Failed}[{Theme.Fail}]Not applied: {Markup.Escape(outcome.Key)}: {Markup.Escape(outcome.Problem ?? "")}[/]";

    /// <summary>What a pull left for an optional tool, and the one thing to do later: what went in, what was skipped, the command to run again.</summary>
    /// <param name="skipped">Entries skipped (<see cref="ConfigPulled.Skipped"/>).</param>
    /// <param name="written">Entries written.</param>
    /// <param name="again">The command that writes them once the tool is there.</param>
    internal static string SkippedLine(int skipped, int written, string again) =>
        $"{Theme.Warning}[{Theme.Warn}]{(written > 0 ? $"{Entries(written)} written; " : "")}{Entries(skipped)} skipped, as {(skipped == 1 ? "it needs" : "they need")} Claude Code's `claude` command.[/] " +
        $"Install Claude Code, then run {Command(again)} again: it writes only what is still missing.";

    private static string Entries(int n) => n == 1 ? "1 entry" : $"{n} entries";

    // One entry: by its name and its value in words, or with --verbose by its key and its value in full.
    private static PlanItem PlanItem(ApplyItem item, string source, bool verbose)
    {
        string? Shown(JsonObject entry) => verbose ? Value(entry) : EntryWords.Value(entry) is { } words ? Markup.Escape(words) : null;
        var aside = item.Step switch
        {
            ApplyStep.KeptHere or ApplyStep.NotWritten => Markup.Escape(item.Reason ?? ""),
            ApplyStep.Remove => item.Here is { } here ? Shown(here) : null,
            ApplyStep.Add => item.There is { } there ? Shown(there) : null,
            _ => null,
        };

        var details = new List<string>();
        if (item.Step is ApplyStep.Change or ApplyStep.Conflict)
        {
            if (item.TextDiff is { Length: > 0 } text)
            {
                details.AddRange(text.TrimEnd('\n').Split('\n').Select(DiffLine));
            }
            else
            {
                var width = Math.Max("this machine".Length, source.Length);
                details.Add($"[{Theme.Muted}]{Markup.Escape("this machine".PadRight(width))}[/]  {(item.Here is { } here ? Shown(here) ?? "" : $"[{Theme.Muted}]removed[/]")}");
                details.Add($"[{Theme.Muted}]{Markup.Escape(source.PadRight(width))}[/]  {(item.There is { } there ? Shown(there) ?? "" : $"[{Theme.Muted}]none[/]")}");
            }
        }

        if (item.Kind == PluginEntries.PluginKind && item.Write is not null && !item.Write.Remove)
        {
            var recorded = PluginEntries.Version(item.There) is { } version ? $", not the {version} recorded on {source}" : "";
            details.Add($"[{Theme.Muted}]installs its marketplace's current version{Markup.Escape(recorded)}[/]");
        }

        details.AddRange(item.Flags.Select(flag => $"[{Theme.Warn}]tied to {Markup.Escape(source)}: {Markup.Escape(flag)}[/]"));
        details.AddRange(item.MissingSecrets.Select(missing =>
            $"[{Theme.Muted}]written without {Markup.Escape(verbose ? missing : EntryWords.Secret(missing).Name)}, which this machine has no value for[/]"));
        return new PlanItem(Markup.Escape(verbose ? item.Key : EntryWords.Name(item.Key)), aside) { Details = details };
    }

    // A held-back value this machine lacks: its name, and beside it where it goes.
    private static PlanItem SecretItem(string key)
    {
        var (name, where) = EntryWords.Secret(key);
        return new PlanItem(Markup.Escape(name), where is null ? null : Markup.Escape(where));
    }
}
