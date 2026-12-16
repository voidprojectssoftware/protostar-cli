using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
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

    /// <summary>Prints <c>install-hooks --json</c> and returns the exit code: the <see cref="Record"/>, or the error object when the run stopped before any harness.</summary>
    /// <remarks>The exit code is 1 when a harness failed, as without <c>--json</c>; its record's <c>error</c> says why.</remarks>
    public static int RenderJson(HookRunResult result, bool dryRun, IHarnessCatalog catalog)
    {
        if (FailureMessage(result, catalog) is { } failure)
            return SessionsJson.Error(FailureCode(result.Failure), Markup.Remove(failure));
        SessionsJson.WriteObject(Record(result, dryRun, catalog));
        return result.Results.Any(r => r.Failed) ? 1 : 0;
    }

    /// <summary>A hook run as <c>--json</c> prints it: <c>dryRun</c> with <c>--dry-run</c>, and <c>harnesses</c>, one record per harness acted on.</summary>
    /// <remarks>
    /// Each harness has <c>harness</c> (its id), <c>change</c> (<c>added</c>, <c>updated</c>, <c>removed</c> or <c>unchanged</c>) and
    /// <c>settings</c> (the file), or <c>error</c>. <c>install</c> and <c>uninstall</c> put it under <c>hooks</c>, where a run that
    /// stopped before any harness is <c>error</c> (<c>code</c>, <c>message</c>) instead.
    /// </remarks>
    internal static JsonObject Record(HookRunResult result, bool dryRun, IHarnessCatalog catalog)
    {
        if (FailureMessage(result, catalog) is { } failure)
            return new JsonObject { ["error"] = new JsonObject { ["code"] = FailureCode(result.Failure), ["message"] = Markup.Remove(failure) } };

        var record = new JsonObject();
        if (dryRun)
            record["dryRun"] = true;
        var harnesses = new JsonArray();
        foreach (var entry in result.Results)
        {
            var harness = new JsonObject { ["harness"] = entry.Harness.Id };
            if (entry.Change is { } change)
            {
                harness["change"] = JsonNamingPolicy.CamelCase.ConvertName(change.Change.ToString());
                harness["settings"] = change.SettingsPath;
            }

            if (entry.Error is { } error)
                harness["error"] = error;
            harnesses.Add(harness);
        }

        record["harnesses"] = harnesses;
        return record;
    }

    // A run stopped before any harness: a --harness no harness has, or one without hooks, is unknown_harness, as for sessions.
    private static string FailureCode(HookRunFailure failure) =>
        failure is HookRunFailure.UnknownHarness or HookRunFailure.Unsupported ? SessionsJson.UnknownHarness : "failed";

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
