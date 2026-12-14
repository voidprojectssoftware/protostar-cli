using System.Text.Json;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Update;

/// <summary>Prints what <c>protostar update</c> did, and the notice that a newer version exists.</summary>
internal static class UpdatePresenter
{
    private const string Scripts = "https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts";

    /// <summary>The installation docs, which say how to pin a version in an image or on a CI runner.</summary>
    public const string InstallationDocs = "https://docs.voidprojects.ai/cli/get-started/installation";

    /// <summary>The end of <c>update --help</c>: how to pin a version without a browser, with both install lines.</summary>
    /// <remarks>Help is often read where there is no browser, such as a container being built (cli#326), so it carries the exact lines.</remarks>
    public static HelpSection PinHelp => new(
        "Pin a version",
        "A container image or CI runner installs exactly one version with the install script, and sets PROTOSTAR_NO_UPDATE_CHECK=1:",
        [Pinned(windows: false, "VERSION"), Pinned(windows: true, "VERSION") + "    (PowerShell)", "More in " + InstallationDocs]);

    /// <summary>Runs <paramref name="update"/> under a download bar on a terminal. Redirected output gets only the result.</summary>
    /// <param name="json">With <c>--json</c> there is no bar.</param>
    public static async Task<UpdateResult> WithProgressAsync(Func<IProgress<DownloadProgress>?, Task<UpdateResult>> update, bool json = false)
    {
        if (json || !AnsiConsole.Profile.Capabilities.Interactive || Console.IsOutputRedirected)
            return await update(null);

        UpdateResult? result = null;
        await AnsiConsole.Progress()
            .AutoClear(true)
            .Columns(new TaskDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn(), new DownloadedColumn())
            .StartAsync(async context =>
            {
                var task = context.AddTask("Looking for a newer version");
                task.IsIndeterminate = true;
                result = await update(new Reporter(p =>
                {
                    task.IsIndeterminate = false;
                    task.MaxValue = p.Total;
                    task.Value = p.Done;
                    task.Description = p.Done < p.Total ? "Downloading" : "Checking the download";
                }));
            });
        return result!;
    }

    /// <summary>The exit code when there is a newer version and only a check was asked for.</summary>
    /// <remarks>As <c>dnf check-update</c> has it: not 0, so a script can act on it, and not 1, which is a failure to check.</remarks>
    public const int UpdateAvailable = 100;

    /// <summary>The exit code when this protostar cannot update itself where it is, or check for one: a development build, or a folder it cannot write to.</summary>
    public const int CannotUpdate = 3;

    /// <summary>The exit code for <paramref name="result"/>: 0 updated or already the newest, 100 a newer version found by <c>--check</c>, 3 refused here, 1 failed or stopped.</summary>
    public static int ExitCode(UpdateResult result) => result.Outcome switch
    {
        UpdateOutcome.Updated or UpdateOutcome.AlreadyNewest or UpdateOutcome.AlreadyInstalled => 0,
        UpdateOutcome.Available => UpdateAvailable,
        UpdateOutcome.Refused => CannotUpdate,
        _ => 1,
    };

    /// <summary>Prints <c>update --json</c>: one object on standard output and, when it did not update or check, the error object on standard error.</summary>
    public static int RenderJson(UpdateResult result)
    {
        SessionsJson.WriteObject(JsonSerializer.SerializeToNode(new
        {
            outcome = result.Outcome,
            channel = ReleaseFeed.Name(result.Channel),
            from = result.From,
            to = result.To?.Text,
            path = result.Path,
            problem = result.Problem,
            installer = result.OfferInstaller ? Installer(result.Channel, OperatingSystem.IsWindows(), result.Asked) : null,
        }, TranscriptJson.Options)!);
        var exit = ExitCode(result);
        return result.Outcome switch
        {
            UpdateOutcome.Refused => SessionsJson.Error("cannot_update", result.Problem!, exit),
            UpdateOutcome.Failed => SessionsJson.Error("update_failed", result.Problem!, exit),
            UpdateOutcome.Stopped => SessionsJson.Error(SessionsJson.Interrupted, $"Stopped. protostar {result.From} is still installed.", exit),
            _ => exit,
        };
    }

    /// <param name="chosen">The track given with <c>--channel</c>, which the printed command has to repeat.</param>
    /// <param name="check">Whether only a check was asked for (<c>--check</c>), so nothing is said to be "not updated".</param>
    /// <param name="pinned">Whether a version was asked for with <c>--version</c>, which the printed command has to repeat.</param>
    public static int Render(UpdateResult result, ReleaseChannel? chosen, bool check, bool pinned = false)
    {
        var exit = RenderResult(result, chosen, check, pinned);
        if (check && result.Outcome is not UpdateOutcome.Stopped)
            RenderPin(result);
        return exit;
    }

    // How to install exactly one version where protostar does not update itself: in an image, on a CI runner (cli#326).
    private static void RenderPin(UpdateResult result)
    {
        var version = result.Asked?.Text
            ?? result.To?.Text
            ?? (ReleaseVersion.Parse(result.From) is { Channel: ReleaseChannel.Stable } stable ? stable.Text : "VERSION");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"To pin {(version == "VERSION" ? "a version" : version)} in a container image or on a CI runner:");
        Theme.Line($"  [{Theme.Accent}]{Markup.Escape(Pinned(windows: false, version))}[/]");
        Theme.Line($"  [{Theme.Accent}]{Markup.Escape(Pinned(windows: true, version))}[/] [{Theme.Muted}](PowerShell)[/]");
        Theme.Line($"[{Theme.Muted}]More in[/] {InstallationDocs}");
    }

    private static int RenderResult(UpdateResult result, ReleaseChannel? chosen, bool check, bool pinned)
    {
        var exit = ExitCode(result);
        var track = ReleaseFeed.Name(result.Channel);
        var stillHere = $"protostar {result.From} is still installed.";
        switch (result.Outcome)
        {
            case UpdateOutcome.Updated:
                Theme.Line(result.To!.CompareTo(ReleaseVersion.Parse(result.From)) < 0
                    ? $"{Theme.Done}Installed [{Theme.Accent}]protostar[/] {result.To} in place of {result.From}, an older version [{Theme.Muted}]({Markup.Escape(result.Path!)})[/]"
                    : $"{Theme.Done}Updated [{Theme.Accent}]protostar[/] from {result.From} to {result.To} [{Theme.Muted}]({Markup.Escape(result.Path!)})[/]");
                ReleaseNotesPresenter.RenderUpdateNews(ReleaseVersion.Parse(result.From)!, result.News);
                return exit;
            case UpdateOutcome.AlreadyInstalled:
                AnsiConsole.MarkupLine($"{Theme.Done}protostar {result.From} is already installed. Nothing to do.");
                return exit;
            case UpdateOutcome.AlreadyNewest when check:
                AnsiConsole.MarkupLine(result.To!.Text == result.From
                    ? $"{Theme.Done}You have the latest ({result.From})."
                    : $"{Theme.Done}You have the latest ({result.From}). The newest {track} release is {result.To}.");
                return exit;
            case UpdateOutcome.AlreadyNewest:
                AnsiConsole.MarkupLine(result.To!.Text == result.From
                    ? $"{Theme.Done}Already the newest {track} version: {result.From}."
                    : $"{Theme.Done}Already newer than the newest {track} version: this is {result.From}, that is {result.To}.");
                return exit;
            case UpdateOutcome.Available:
                AnsiConsole.MarkupLine($"protostar {result.To} is available{(chosen is null ? "" : $" on {track}")} (you have {result.From}). To install it:");
                Theme.Line($"  [{Theme.Accent}]protostar update{(pinned ? $" --version {result.To}" : chosen is null ? "" : $" --channel {track}")}[/]");
                return exit;
            case UpdateOutcome.Stopped:
                AnsiConsole.MarkupLine($"{Theme.Warning}Stopped. {stillHere}");
                return exit;
            default:
                var symbol = result.Outcome == UpdateOutcome.Refused ? Theme.Warning : Theme.Failed;
                var what = !check ? "Not updated."
                    : result.Outcome == UpdateOutcome.Refused ? "Cannot check for a newer version here."
                    : "Could not check for a newer version.";
                AnsiConsole.MarkupLine($"{symbol}[{Theme.Fail}]{what}[/] {Markup.Escape(result.Problem!)} {(result.Outcome == UpdateOutcome.Failed && !check ? stillHere : "")}".TrimEnd());
                if (result.OfferInstaller)
                {
                    AnsiConsole.MarkupLine($"To install {(result.Asked is null ? "the newest release" : result.Asked.Text)} in your own folder instead:");
                    Theme.Line($"  [{Theme.Accent}]{Markup.Escape(Installer(result.Channel, OperatingSystem.IsWindows(), result.Asked))}[/]");
                }

                return exit;
        }
    }

    /// <summary>
    /// Asks before <c>update --version</c> installs <paramref name="found"/>'s version; returns the exit code to stop with, or
    /// <c>null</c> to go ahead.
    /// </summary>
    /// <remarks>Without a terminal nothing changes and the exit code is 1, as for a delete without <c>--yes</c>; a "no" is 0.</remarks>
    public static int? ConfirmPinned(UpdateResult found, bool inputRedirected)
    {
        var older = found.To!.CompareTo(ReleaseVersion.Parse(found.From)) < 0;
        if (inputRedirected)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not installed: confirmation is needed and there is no terminal to ask on.[/] Pass --yes to install {found.To} without asking.");
            return 1;
        }

        if (AnsiConsole.Confirm($"Install protostar {found.To} in place of {found.From}{(older ? ", an older version" : "")}?", defaultValue: false))
            return null;
        AnsiConsole.MarkupLine($"Not installed. protostar {found.From} is still installed.");
        return 0;
    }

    /// <summary>Writes the notice to standard error, so it never mixes with what the command printed.</summary>
    public static void RenderNotice(string newest, string current)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
        console.MarkupLine($"[{Theme.Muted}]protostar {newest} is available, this is {current}. Run[/] [{Theme.Accent}]protostar update[/]");
    }

    /// <summary>The install one-liner from the docs for a track, or for exactly <paramref name="version"/> when one was asked for.</summary>
    internal static string Installer(ReleaseChannel channel, bool windows, ReleaseVersion? version = null) => (windows, channel) switch
    {
        (_, _) when version is not null => Pinned(windows, version.Text),
        (true, ReleaseChannel.Edge) => $"& ([scriptblock]::Create((irm {Scripts}/install.ps1))) -Channel edge",
        (true, _) => $"irm {Scripts}/install.ps1 | iex",
        (_, ReleaseChannel.Edge) => $"curl -fsSL {Scripts}/install.sh | sh -s -- --channel edge",
        _ => $"curl -fsSL {Scripts}/install.sh | sh",
    };

    // The install one-liner for exactly <version>, which may be a placeholder.
    private static string Pinned(bool windows, string version) => windows
        ? $"& ([scriptblock]::Create((irm {Scripts}/install.ps1))) -Version {version}"
        : $"curl -fsSL {Scripts}/install.sh | sh -s -- --version {version}";

    // Applies each report as it is made, as SessionsPresenter does and for the same reason.
    private sealed class Reporter(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
