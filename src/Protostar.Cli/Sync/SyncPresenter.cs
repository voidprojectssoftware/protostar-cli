using Protostar.Cli.Agents;
using Protostar.Cli.Capture;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Setup;
using Protostar.Cli.Skills;
using Spectre.Console;

namespace Protostar.Cli.Sync;

/// <summary>The console face of <see cref="ISyncService"/>: what moved, step by step as <c>setup</c> prints it, then one summary and the exit code.</summary>
/// <remarks>What is left to the user (decisions, items not backed up or left out) is named in the summary only.</remarks>
internal static class SyncPresenter
{
    private const string ReadOnlyToken = "because the access token in use is read-only.";

    /// <summary>Prints each step as it finishes, as setup does, and records each settled backup as the push commands do.</summary>
    /// <param name="json">With <c>--json</c> nothing is printed until the end, when <see cref="SyncJson"/> prints every step at once.</param>
    public static Action<SetupStepResult> StepFinished(IHarnessCatalog catalog, Action<CaptureRecord> record, bool json = false) => step =>
    {
        SetupPresenter.RecordSettled(step, record);
        if (!json)
            SetupPresenter.Step(step, catalog, summaryFollows: true);
    };

    /// <summary>How <c>sync</c> asks about what another machine added since this machine last synced: a plan of them, then one question, yes by default (cli#307).</summary>
    /// <remarks>Only called on a terminal without <c>--yes</c>: otherwise the items are installed, and the steps name each one with its machine.</remarks>
    public static bool AskNew(IReadOnlyList<NewItem> items)
    {
        var machines = items.Select(i => i.Machine).Distinct().Count();
        var view = new PlanView($"{(machines == 1 ? "Another machine" : "Your other machines")} added {(items.Count == 1 ? "1 item" : $"{items.Count} items")} since this machine last synced.")
            .Group("New in the registry", items.Select(NewItem));
        if (items.Any(i => Machines.MachineLabels.NamesUnregistered(i.Machine)))
            view.Note(Markup.Escape(Machines.MachineLabels.UnregisteredNote));
        return view.Ask(items.Count == 1 ? "Install it here?" : $"Install these {items.Count} here?", yesByDefault: true);
    }

    // "skill sofia-sql-style", with "from sofia-laptop" beside it, as markup.
    private static PlanItem NewItem(NewItem item)
    {
        var kind = item.Kind == ClusterItemKind.Agent ? "agent" : "skill";
        var name = Markup.Escape(item.Project is { } project ? $"{item.Name} ({project})" : item.Name);
        return new PlanItem($"{kind} [{Theme.Accent}]{name}[/]", $"from {Markup.Escape(item.Machine ?? "another machine")}");
    }

    /// <summary>Prints the summary and returns the exit code: 0 when nothing went wrong, 1 when anything failed, was refused or needs a decision.</summary>
    public static int Render(SyncResult result, ClusterPick pick)
    {
        var authority = result.Registry is { } registry ? Markup.Escape(registry.GetLeftPart(UriPartial.Authority)) : "";
        switch (result.Stop)
        {
            case SyncStop.InvalidRegistry:
                AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(result.Detail ?? "Invalid registry URL.")}[/]");
                return 1;
            case SyncStop.NoHarness:
                Array.ForEach(SetupPresenter.NoHarness("nothing was synced", "protostar sync" + (pick.Name is { } name ? $" {Markup.Escape(name)}" : pick.All ? " --all" : "")), Theme.Line);
                return 1;
            case SyncStop.NotSignedIn when result.Detail is { } problem:
                Theme.Line($"[{Theme.Fail}]{Markup.Escape(problem)}[/] Nothing was synced.");
                return 1;
            case SyncStop.NotSignedIn:
                AnsiConsole.MarkupLine($"[{Theme.Fail}]Not signed in to[/] [{Theme.Muted}]{authority}[/]. Run [{Theme.Accent}]`protostar setup`[/] to sign in and set this machine up.");
                return 1;
            case SyncStop.NoCluster:
                ClusterPresenter.ProblemLines(result.ClusterProblem!, "Nothing was synced.").ForEach(Theme.Line);
                return 1;
            case SyncStop.RegistryUnreachable:
                AnsiConsole.MarkupLine($"[{Theme.Fail}]Could not reach the registry at[/] [{Theme.Muted}]{authority}[/]. Nothing was synced; try again when it is up.");
                return 1;
        }

        AnsiConsole.WriteLine();
        foreach (var line in Summary(result))
            Theme.Line(line);
        return result.Succeeded ? 0 : 1;
    }

    /// <summary>The summary of a sync that ran its steps, as markup lines, ending with the closing line.</summary>
    internal static List<string> Summary(SyncResult result)
    {
        var steps = result.Steps;
        var up = Items(
            steps.Sum(s => s.SkillPush?.Entries.Count(e => e.Outcome.Status == SkillPushStatus.Created) ?? 0),
            steps.Sum(s => s.AgentPush?.Entries.Count(e => e.Outcome.Status == AgentPushStatus.Created) ?? 0),
            steps.Sum(s => s.MemoryPush?.Folders.Sum(f => f.Uploaded + f.Deleted) ?? 0));
        // This machine's own setup, by name: it is one snapshot, not a count of entries.
        var setup = steps.Select(s => s.ConfigPush?.Value).FirstOrDefault(p => p is { Created: true });
        var items = up;
        if (setup is not null)
            up = up is null ? "this machine's setup" : $"{up} and this machine's setup";
        var down = Items(
            steps.Sum(s => s.Skills?.Entries.Count(e => e.Status is SkillPullStatus.Installed or SkillPullStatus.Updated or SkillPullStatus.FollowedRename) ?? 0),
            steps.Sum(s => s.AgentPull?.Entries.Count(e => e.Status is AgentPullStatus.Installed or AgentPullStatus.Updated or AgentPullStatus.FollowedRename) ?? 0),
            steps.Sum(s => (s.MemoryPull?.Written ?? 0) + (s.MemoryPull?.Updated ?? 0)),
            steps.Sum(s => s.ClusterConfiguration?.Pulled?.Outcomes.Count(o => o.Done) ?? 0));
        var failed = steps.Where(s => s.Outcome == SetupOutcome.Failed).Select(s => SetupPresenter.Part(s.Step)).ToList();
        var decisionCount = steps.Sum(s => s.Decisions);
        var notBackedUp = result.NotBackedUp;
        var leftOut = LeftOut(steps);
        var kept = steps.SelectMany(s => s.KeptSkills.Select(e => $"skill {e.Name}").Concat(s.KeptAgents.Select(e => $"agent {e.Name}"))).ToList();

        var registry = $"[{Theme.Muted}]({Markup.Escape(result.Registry!.GetLeftPart(UriPartial.Authority))})[/]";
        var cluster = result.Cluster;
        var level = cluster is null ? "level with the registry" : $"level with the cluster {ClusterPresenter.Name(cluster.Name)}";
        var has = cluster is null ? "has everything the registry has for it" : $"has everything in the cluster {ClusterPresenter.Name(cluster.Name)} for it";
        List<string> clusterNews =
        [
            .. cluster is null ? [] : ClusterPresenter.NewsLines(cluster),
            .. result.ForgotCluster is { } forgot ? new[] { $"This machine no longer keeps to the cluster {ClusterPresenter.Name(forgot)}: it syncs everything." } : [],
        ];
        if (up is null && down is null && failed.Count + decisionCount + notBackedUp.Count + leftOut.Count + kept.Count == 0)
        {
            return result.PullOnly
                ? [$"{Theme.Done}[{Theme.Ok}]Nothing to do.[/] This machine {has} {registry}.", $"Nothing was uploaded, {ReadOnlyToken}", .. clusterNews]
                : [$"{Theme.Done}[{Theme.Ok}]Nothing to do.[/] This machine is {level} {registry}.", .. clusterNews];
        }

        // Something moved and nothing is left to the user: the milestone says what, in counts, and what happens next.
        if ((up is not null || down is not null) && failed.Count + decisionCount + notBackedUp.Count + leftOut.Count + kept.Count == 0)
        {
            var moved = string.Join("; ", new[] { up is null ? null : $"{up.Replace("this machine's setup", "its setup", StringComparison.Ordinal)} went up", down is null ? null : $"{down} came down" }.OfType<string>());
            return Theme.Milestone(
                $"This machine {(result.PullOnly ? has : $"is {level}")}: {moved}.",
                [
                    .. clusterNews,
                    .. result.PullOnly ? new[] { $"Nothing was uploaded, {ReadOnlyToken}" } : [],
                    items is not null
                        ? $"Your other machines get {Them(items)} with [{Theme.Accent}]`protostar sync`[/]."
                        : setup is not null
                            ? $"Another machine applies it after a preview with [{Theme.Accent}]`{Markup.Escape(ShellWord.Line($"protostar configs pull --machine {setup.Machine.Name}") ?? "protostar configs pull --machine NAME")}`[/]."
                            : $"New Claude Code sessions here pick {Them(down!)} up.",
                ]).ToList();
        }

        var lines = new List<string> { $"[bold]Summary[/] {registry}{(cluster is null ? "" : $", cluster {ClusterPresenter.Name(cluster.Name)}")}" };
        if (result.PullOnly)
            lines.Add($"  Up: nothing was uploaded, {ReadOnlyToken}");
        if (kept.Count > 0)
            lines.Add($"  Kept here: {Markup.Escape(string.Join(", ", kept))}, with local changes that stay on this machine.");
        if (up is not null)
            lines.Add($"  Up: {up}.");
        if (down is not null)
            lines.Add($"  Down: {down}.");
        lines.AddRange(clusterNews.Select(l => $"  {l}"));
        if (decisionCount > 0)
        {
            lines.Add($"  [{Theme.Warn}]Needs a decision ({decisionCount}):[/]");
            lines.AddRange(steps.SelectMany(SetupPresenter.DecisionLines).Select(l => $"    {l}"));
        }
        if (notBackedUp.Count > 0)
        {
            lines.Add($"  [{Theme.Fail}]Not backed up ({notBackedUp.Count}):[/]");
            lines.AddRange(notBackedUp.Select(l => $"    {Markup.Escape(l)}"));
        }
        if (leftOut.Count > 0)
        {
            lines.Add($"  [{Theme.Warn}]Left out:[/]");
            lines.AddRange(leftOut.Select(l => $"    {l}"));
        }
        if (failed.Count > 0)
            lines.Add($"  [{Theme.Fail}]Failed:[/] {string.Join(", ", failed)} (see above). The other steps still ran.");

        lines.Add(
            failed.Count > 0 ? $"{Theme.Failed}[{Theme.Fail}]Not level yet.[/] Fix what failed and run [{Theme.Accent}]`protostar sync`[/] again; what already synced is not repeated."
            : notBackedUp.Count > 0 ? $"{Theme.Failed}[{Theme.Fail}]Not level yet.[/] Some items could not be backed up."
            : decisionCount > 0 ? $"{Theme.Decision}[{Theme.Warn}]Synced, but {(decisionCount == 1 ? "1 item needs" : $"{decisionCount} items need")} your decision.[/]"
            : leftOut.Count > 0 ? $"{Theme.Warning}[{Theme.Warn}]Synced, except for what was left out.[/]"
            : result.PullOnly ? $"{Theme.Done}[{Theme.Ok}]This machine {has}.[/]"
            : $"{Theme.Done}[{Theme.Ok}]This machine is {level}.[/]");
        return lines;
    }

    // What this run did not cover, on this machine or in the registry, so the closing line never claims the two are level.
    private static List<string> LeftOut(IReadOnlyList<SetupStepResult> steps)
    {
        var lines = new List<string>();
        foreach (var step in steps.Where(s => s.Outcome == SetupOutcome.Skipped && s.Skip != SetupSkip.ReadOnlyToken))
        {
            if (step.Step == SetupStep.Configuration)
            {
                lines.Add(step.Skip == SetupSkip.RegistryTooOld
                    ? "Setup backup: the registry is too old to back up this machine's setup. Update the registry to back it up."
                    : "Setup backup: Claude Code was not found on this machine, so there is no setup to back up.");
                continue;
            }

            lines.Add($"{(step.Step == SetupStep.ClusterConfiguration ? "Configuration" : step.Step)}: " + step.Skip switch
            {
                SetupSkip.RegistryTooOld => "the registry does not support them yet.",
                SetupSkip.Declined => $"you chose not to apply {Markup.Escape(step.ClusterConfiguration?.Configuration ?? "the configuration")}, so it was not written.",
                SetupSkip.NoClaudeCommand when SetupPresenter.WaitingForClaude(step) is var (count, of) =>
                    $"{(count == 1 ? "1 entry" : $"{count} entries")} of {of} {(count == 1 ? "needs" : "need")} Claude Code's `claude` command. Install Claude Code, then run [{Theme.Accent}]`protostar sync`[/] again.",
                _ => "no supported harness was found on this machine.",
            });
        }

        lines.AddRange(steps.SelectMany(SetupPresenter.HeldLines));

        foreach (var push in steps.Select(s => s.MemoryPush).OfType<MemoryPushResult>())
            lines.AddRange(MemoryPresenter.ProblemLines(push));

        foreach (var pull in steps.Select(s => s.MemoryPull).OfType<MemoryPullResult>())
        {
            lines.AddRange(pull.Folders.SelectMany(f => f.Notes.Where(n => n.Kind == MemoryPullNoteKind.Refused)
                .Select(n => $"Memory file {Markup.Escape(n.Path)} of {Markup.Escape(f.ProjectName)}: refused by a safety check, so not written.")));
            lines.AddRange(SetupPresenter.NotHere(pull.NotHere));
        }

        if (Items(
            steps.Sum(s => s.Skills?.Entries.Count(e => e.Status == SkillPullStatus.OtherProject && !e.InACheckout) ?? 0),
            steps.Sum(s => s.AgentPull?.Entries.Count(e => e.Status == AgentPullStatus.OtherProject && !e.InACheckout) ?? 0), 0) is { } elsewhere)
        {
            lines.Add($"{elsewhere} of other projects. Run [{Theme.Accent}]`protostar sync`[/] in their checkouts.");
        }

        return lines;
    }

    // "it" for one item, "them" for more: the counts read "1 skill" or "2 skills and 1 agent".
    private static string Them(string items) => items.StartsWith("1 ", StringComparison.Ordinal) && !items.Contains(" and ", StringComparison.Ordinal) ? "it" : "them";

    // "1 skill, 2 agents and 3 memory files", or null when all are zero.
    private static string? Items(int skills, int agents, int memoryFiles, int configurationEntries = 0)
    {
        var parts = new[] { (skills, "skill", "skills"), (agents, "agent", "agents"), (memoryFiles, "memory file", "memory files"), (configurationEntries, "configuration entry", "configuration entries") }
            .Where(p => p.Item1 > 0)
            .Select(p => p.Item1 == 1 ? $"1 {p.Item2}" : $"{p.Item1} {p.Item3}")
            .ToList();
        return parts.Count switch
        {
            0 => null,
            1 => parts[0],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1],
        };
    }
}
