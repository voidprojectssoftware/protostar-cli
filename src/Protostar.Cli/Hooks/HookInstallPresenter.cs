using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Spectre.Console;

namespace Protostar.Cli.Hooks;

/// <summary>
/// The console face of <see cref="HookInstallService"/>: the interactive harness picker (the service's
/// injected selector) and the rendering of a <see cref="HookRunResult"/>. Kept out of the service so
/// the orchestration stays pure and testable, and shared by every command that installs or removes
/// hooks (<c>install-hooks</c>, <c>install</c>, <c>uninstall</c>) so the output is written one way.
/// </summary>
internal static class HookInstallPresenter
{
    // Multiselect over the detected harnesses, all pre-selected. Used as the service's HarnessSelector
    // only when the command is running interactively.
    public static IReadOnlyList<HarnessTarget> Prompt(IReadOnlyList<HarnessTarget> detected)
    {
        var prompt = new MultiSelectionPrompt<string>()
            .Title("Install protostar capture hooks into which harness(es)?")
            .NotRequired()
            .InstructionsText($"[{Theme.Muted}](space to toggle, enter to confirm)[/]");
        foreach (var target in detected)
            prompt.AddChoice(target.Harness.DisplayName).Select();

        var chosen = Terminal.Prompt(prompt);
        return detected.Where(t => chosen.Contains(t.Harness.DisplayName)).ToList();
    }

    /// <summary>Render a run's outcome and return the process exit code (0 success, 1 any failure).</summary>
    public static int Render(HookRunResult result, bool dryRun, IHarnessCatalog catalog)
    {
        if (FailureMessage(result, catalog) is { } failure)
        {
            AnsiConsole.MarkupLine(failure);
            return 1;
        }

        if (result.Results.Count == 0)
        {
            AnsiConsole.MarkupLine($"[{Theme.Muted}]No supported harnesses detected. Nothing to do.[/]");
            return 0;
        }

        var failed = false;
        foreach (var entry in result.Results)
        {
            if (entry.Failed)
            {
                failed = true;
                AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(entry.Harness.DisplayName)}: {Markup.Escape(entry.Error!)}[/]");
                continue;
            }

            var tag = dryRun ? $"[{Theme.Muted}](dry-run)[/] " : string.Empty;
            AnsiConsole.MarkupLine(
                $"{tag}[{Theme.Accent}]{Markup.Escape(entry.Harness.DisplayName)}[/]: " +
                $"{Markup.Escape(entry.Change!.Detail)} [{Theme.Muted}]({Markup.Escape(entry.Change.SettingsPath)})[/]");
        }

        return failed ? 1 : 0;
    }

    /// <summary>Why a run stopped before touching any harness, as markup; <c>null</c> when it went ahead. Also used by <c>setup</c>.</summary>
    internal static string? FailureMessage(HookRunResult result, IHarnessCatalog catalog) => result.Failure switch
    {
        HookRunFailure.UnknownHarness =>
            $"[{Theme.Fail}]Unknown harness '{Markup.Escape(result.OffendingHarnessId!)}'.[/] Known: {catalog.KnownIds}",
        HookRunFailure.Unsupported =>
            $"[{Theme.Fail}]Harness '{Markup.Escape(result.OffendingHarnessId!)}' does not support capture hooks.[/]",
        HookRunFailure.MissingExecutable => $"[{Theme.Fail}]Could not determine the protostar binary for the hook command.[/]",
        _ => null,
    };
}
