using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Spectre.Console;

namespace Protostar.Cli.Configurations;

/// <summary>The console face of <c>configs pull</c>: the preview, the questions and what was done.</summary>
internal static partial class ConfigurationPresenter
{
    /// <summary>Shows what the pull would do, entry by entry; returns the exit code when there is nothing to go on with.</summary>
    /// <param name="run">The plan, or why there is none.</param>
    /// <param name="force"><c>--force</c>: conflicts are written as the source has them.</param>
    /// <param name="catalog">The harnesses, for failure messages.</param>
    public static int? RenderPullPlan(ConfigRun<PullPlan> run, bool force, IHarnessCatalog catalog)
    {
        if (run.Refusal?.Secrets is { Count: > 0 } secrets)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not compared: the registry found values in this machine's setup it never takes. Nothing was written.[/]");
            foreach (var secret in secrets)
                Theme.Line($"  {Markup.Escape(secret.Key)}  [{Theme.Muted}]{Markup.Escape(secret.Type)}[/]");
            Theme.Line($"Update protostar with {Command("protostar update")}.");
            return 1;
        }

        if (Failed(run, catalog) is { } failed)
            return failed;

        RenderPlan(run.Value!, force);
        return null;
    }

    /// <summary>Shows what a plan would do, entry by entry, as <c>configs pull</c> and a sync of a cluster with a configuration show it.</summary>
    public static void RenderPlan(PullPlan plan, bool force)
    {
        var source = plan.Source.Name;
        AnsiConsole.MarkupLine(
            $"Pulling [{Theme.Accent}]{Markup.Escape(source)}[/] ({Markup.Escape(plan.Source.Describe)}, version {plan.Version}) " +
            $"onto this machine ({Markup.Escape(plan.ThisMachine.OperatingSystem)}).");

        var sections = new (ApplyStep Step, string Heading)[]
        {
            (ApplyStep.Add, "To add:"),
            (ApplyStep.Change, "To change:"),
            (ApplyStep.Remove, $"To remove (an earlier pull of {source} wrote them, and they are unchanged here):"),
            (ApplyStep.Conflict, force
                ? $"Conflicts, changed here and on {source} since the last pull ({source}'s side is written, --force):"
                : $"Conflicts, changed here and on {source} since the last pull (written only with --force):"),
            (ApplyStep.KeptHere, "Kept as they are here:"),
            (ApplyStep.NotWritten, "Not written:"),
        };
        foreach (var (step, heading) in sections)
        {
            var items = plan.Items.Where(i => i.Step == step).ToList();
            if (items.Count == 0)
                continue;

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine(Markup.Escape(heading));
            foreach (var item in items)
                PlanItem(item, source);
        }

        if (plan.MissingSecrets.Count > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"Secret values {Markup.Escape(source)} has and this machine does not (the registry never holds them):");
            foreach (var key in plan.MissingSecrets)
                Theme.Line($"  {Markup.Escape(key)}");
            Theme.Line($"Set them here with {Command("protostar configs secrets")}.");
        }

        var counts = new[]
        {
            (plan.Items.Count(i => i.Step == ApplyStep.Add), "to add"),
            (plan.Items.Count(i => i.Step == ApplyStep.Change), "to change"),
            (plan.Items.Count(i => i.Step == ApplyStep.Remove), "to remove"),
            (plan.Items.Count(i => i.Step == ApplyStep.Conflict), "in conflict"),
            (plan.Items.Count(i => i.Step == ApplyStep.KeptHere), "kept as they are here"),
            (plan.Items.Count(i => i.Step == ApplyStep.NotWritten), "not written"),
            (plan.Equal, "already the same"),
        }.Where(c => c.Item1 > 0).Select(c => $"{c.Item1} {c.Item2}");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine(Markup.Escape(string.Join(", ", counts) + "."));
    }

    /// <summary>How <c>sync</c> and <c>setup</c> ask about the configuration of the cluster they keep to: the preview, then the question <c>configs pull</c> asks.</summary>
    /// <param name="yes"><c>--yes</c>: write without asking, as a container does.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <param name="json"><c>--json</c>: standard output holds only the result, so nothing is shown and nothing asked; <paramref name="yes"/> alone decides.</param>
    public static Func<PullPlan, Sync.PullAnswer> AskForCluster(bool yes, bool inputRedirected, bool json = false) => plan =>
    {
        if (json)
            return yes ? Sync.PullAnswer.Write : Sync.PullAnswer.NoTerminal;

        using var paused = Waiting.Pause();
        AnsiConsole.WriteLine();
        RenderPlan(plan, force: false);
        var (exit, flagged) = ConfirmPull(plan, yes, inputRedirected, force: false);
        return exit switch
        {
            null => flagged ? Sync.PullAnswer.Write : Sync.PullAnswer.WriteUntied,
            0 => Sync.PullAnswer.Declined,
            _ => Sync.PullAnswer.NoTerminal,
        };
    };

    /// <summary>How <c>setup</c> offers the one other machine's setup: the preview <c>configs pull --machine NAME</c> shows, then one question, no by default (cli#307).</summary>
    public static Sync.PullAnswer OfferSetup(PullPlan plan)
    {
        using var paused = Waiting.Pause();
        AnsiConsole.WriteLine();
        RenderPlan(plan, force: false);
        var (exit, flagged) = ConfirmPull(plan, yes: false, inputRedirected: false, force: false, question: $"Apply {Markup.Escape(plan.Source.Name)}'s settings here?");
        return exit is null ? flagged ? Sync.PullAnswer.Write : Sync.PullAnswer.WriteUntied : Sync.PullAnswer.Declined;
    }

    /// <summary>Asks whether to write the plan; returns the answers, or the exit code when nothing is to be written.</summary>
    /// <param name="plan">The plan shown.</param>
    /// <param name="yes"><c>--yes</c>: write everything chosen, entries tied to the source's machine included, without asking.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <param name="force"><c>--force</c>.</param>
    /// <returns><c>Exit</c> to stop with that code; otherwise whether to write the entries tied to the source's machine.</returns>
    /// <param name="question">The first question; <c>null</c> asks whether to write the changes, as <c>configs pull</c> does.</param>
    public static (int? Exit, bool Flagged) ConfirmPull(PullPlan plan, bool yes, bool inputRedirected, bool force, string? question = null)
    {
        var plain = plan.Chosen(force, flagged: false).Count;
        var flagged = plan.Chosen(force, flagged: true).Count - plain;
        if (plain + flagged == 0 || yes)
            return (null, true);

        if (inputRedirected)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Nothing was written: confirmation is needed and there is no terminal to ask on. Pass --yes to write without asking.[/]");
            return (1, false);
        }

        var source = Markup.Escape(plan.Source.Name);
        if (plain > 0 && !AnsiConsole.Confirm(question ?? (plain == 1 ? "Write this change to this machine?" : $"Write these {plain} changes to this machine?"), defaultValue: false))
        {
            AnsiConsole.MarkupLine("Nothing was written.");
            return (0, false);
        }

        var withFlagged = flagged > 0 && AnsiConsole.Confirm(
            $"Also write the {flagged} entr{(flagged == 1 ? "y" : "ies")} tied to {source} (marked above)?", defaultValue: false);
        if (plain == 0 && !withFlagged)
        {
            AnsiConsole.MarkupLine("Nothing was written.");
            return (0, false);
        }

        return (null, withFlagged);
    }

    /// <summary>Says what the pull wrote, what it could not, and what is left to decide.</summary>
    public static int RenderPulled(ConfigPulled pulled)
    {
        var plan = pulled.Plan;
        var source = plan.Source.Name;
        var steps = plan.Items.ToDictionary(i => i.Key, i => i.Step, StringComparer.Ordinal);
        var done = pulled.Outcomes.Where(o => o.Done).ToList();
        var failed = pulled.Outcomes.Where(o => !o.Done).ToList();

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

        foreach (var outcome in failed)
        {
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not applied: {Markup.Escape(outcome.Key)}: {Markup.Escape(outcome.Problem ?? "")}[/]");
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

        return exit;
    }

    private static void PlanItem(ApplyItem item, string source)
    {
        var tail = item.Step switch
        {
            ApplyStep.KeptHere or ApplyStep.NotWritten => $"  [{Theme.Muted}]{Markup.Escape(item.Reason ?? "")}[/]",
            ApplyStep.Remove => item.Here is { } here ? $"  {Value(here)}" : "",
            ApplyStep.Add => item.There is { } there ? $"  {Value(there)}" : "",
            _ => "",
        };
        Theme.Line($"  {Markup.Escape(item.Key)}{tail}");

        if (item.Step is ApplyStep.Change or ApplyStep.Conflict)
        {
            if (item.TextDiff is { Length: > 0 } text)
            {
                foreach (var line in text.TrimEnd('\n').Split('\n'))
                    Theme.Line($"    {DiffLine(line)}");
            }
            else
            {
                var width = Math.Max("this machine".Length, source.Length);
                Theme.Line($"    [{Theme.Muted}]{Markup.Escape("this machine".PadRight(width))}[/]  {(item.Here is { } here ? Value(here) : $"[{Theme.Muted}]removed[/]")}");
                Theme.Line($"    [{Theme.Muted}]{Markup.Escape(source.PadRight(width))}[/]  {(item.There is { } there ? Value(there) : $"[{Theme.Muted}]none[/]")}");
            }
        }

        if (item.Kind == PluginEntries.PluginKind && item.Write is not null && !item.Write.Remove)
        {
            var recorded = PluginEntries.Version(item.There) is { } version ? $", not the {version} recorded on {source}" : "";
            Theme.Line($"    [{Theme.Muted}]installs its marketplace's current version{Markup.Escape(recorded)}[/]");
        }

        foreach (var flag in item.Flags)
            Theme.Line($"    [{Theme.Warn}]tied to {Markup.Escape(source)}: {Markup.Escape(flag)}[/]");
        foreach (var missing in item.MissingSecrets)
            Theme.Line($"    [{Theme.Muted}]written without {Markup.Escape(missing)}, which this machine has no value for[/]");
    }
}
