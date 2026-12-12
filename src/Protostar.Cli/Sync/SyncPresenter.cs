using Protostar.Cli.Agents;
using Protostar.Cli.Capture;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Setup;
using Protostar.Cli.Skills;
using Spectre.Console;

namespace Protostar.Cli.Sync;

/// <summary>The console face of <see cref="ISyncService"/>: each step as <c>setup</c> prints it, then one summary and the exit code.</summary>
internal static class SyncPresenter
{
    /// <summary>Prints each step as it finishes, as setup does, and records a settled agent push as <c>agents push</c> does.</summary>
    public static Action<SetupStepResult> StepFinished(IHarnessCatalog catalog, Action<CaptureRecord> record) => step =>
    {
        if (step.AgentPush is { } agentPush)
            CapturePresenter.RecordSettled(agentPush, record);
        SetupPresenter.Step(step, catalog);
    };

    /// <summary>Prints the summary and returns the exit code: 0 when the machine is level, 1 when anything failed or needs a decision.</summary>
    public static int Render(SyncResult result)
    {
        var authority = result.Registry is { } registry ? Markup.Escape(registry.GetLeftPart(UriPartial.Authority)) : "";
        switch (result.Stop)
        {
            case SyncStop.InvalidRegistry:
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(result.Detail ?? "Invalid registry URL.")}[/]");
                return 1;
            case SyncStop.NotSignedIn:
                AnsiConsole.MarkupLine($"[red]Not signed in to[/] [grey]{authority}[/]. Run [blue]protostar setup[/] to sign in and set this machine up, then sync.");
                return 1;
            case SyncStop.RegistryUnreachable:
                AnsiConsole.MarkupLine($"[red]Could not reach the registry at[/] [grey]{authority}[/]. Nothing was synced; try again when it is up.");
                return 1;
        }

        var steps = result.Steps;
        var skills = steps.Where(s => s.Step == SetupStep.Skills).ToList();
        var agents = steps.Where(s => s.Step == SetupStep.Agents).ToList();
        var memory = steps.Where(s => s.Step == SetupStep.Memory).ToList();

        var up = Items(
            skills.Sum(s => s.SkillPush?.Entries.Count(e => e.Outcome.Status == SkillPushStatus.Created) ?? 0),
            agents.Sum(s => s.AgentPush?.Entries.Count(e => e.Outcome.Status == AgentPushStatus.Created) ?? 0),
            memory.Sum(s => s.MemoryPush?.Folders.Sum(f => f.Uploaded + f.Deleted) ?? 0));
        var down = Items(
            skills.Sum(s => s.Skills?.Entries.Count(e => e.Status is SkillPullStatus.Installed or SkillPullStatus.Updated or SkillPullStatus.FollowedRename) ?? 0),
            agents.Sum(s => s.AgentPull?.Entries.Count(e => e.Status is AgentPullStatus.Installed or AgentPullStatus.Updated or AgentPullStatus.FollowedRename) ?? 0),
            memory.Sum(s => (s.MemoryPull?.Written ?? 0) + (s.MemoryPull?.Updated ?? 0)));
        var failed = steps.Where(s => s.Outcome == SetupOutcome.Failed).Select(s => s.Step.ToString()).ToList();
        var decisions = steps.SelectMany(SetupPresenter.DecisionLines).ToList();
        var decisionCount = steps.Sum(s => s.Decisions);

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[bold]Summary[/] [grey]({authority})[/]");
        AnsiConsole.MarkupLine($"  Up: {up ?? "nothing"}.");
        AnsiConsole.MarkupLine($"  Down: {down ?? "nothing"}.");
        if (decisionCount > 0)
        {
            AnsiConsole.MarkupLine($"  [yellow]Needs a decision ({decisionCount}):[/]");
            foreach (var line in decisions)
                AnsiConsole.MarkupLine($"    {line}");
        }
        if (failed.Count > 0)
            AnsiConsole.MarkupLine($"  [red]Failed:[/] {string.Join(", ", failed)} (see above). The other steps still ran.");

        AnsiConsole.MarkupLine(
            failed.Count > 0 ? "[red]Not level yet.[/] Fix what failed and run [blue]protostar sync[/] again; what already synced is not repeated."
            : decisionCount > 0 ? "[yellow]Synced, but some items need your decision.[/] The commands above settle each one."
            : up is null && down is null ? "[green]Nothing to do.[/] This machine is level with the registry."
            : "[green]This machine is level with the registry.[/]");
        return result.Level ? 0 : 1;
    }

    // "1 skill, 2 agents and 3 memory files", or null when all are zero.
    private static string? Items(int skills, int agents, int memoryFiles)
    {
        var parts = new[] { (skills, "skill"), (agents, "agent"), (memoryFiles, "memory file") }
            .Where(p => p.Item1 > 0)
            .Select(p => p.Item1 == 1 ? $"1 {p.Item2}" : $"{p.Item1} {p.Item2}s")
            .ToList();
        return parts.Count switch
        {
            0 => null,
            1 => parts[0],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1],
        };
    }
}
