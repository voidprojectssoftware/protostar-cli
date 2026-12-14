using System.Text.Json;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Update;

/// <summary>Prints what <c>protostar update</c> did, and the notice that a newer version exists.</summary>
internal static class UpdatePresenter
{
    private const string Scripts = "https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts";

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
        UpdateOutcome.Updated or UpdateOutcome.AlreadyNewest => 0,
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
            installer = result.OfferInstaller ? Installer(result.Channel, OperatingSystem.IsWindows()) : null,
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
    public static int Render(UpdateResult result, ReleaseChannel? chosen)
    {
        var exit = ExitCode(result);
        var track = ReleaseFeed.Name(result.Channel);
        var stillHere = $"protostar {result.From} is still installed.";
        switch (result.Outcome)
        {
            case UpdateOutcome.Updated:
                Theme.Line($"{Theme.Done}Updated [{Theme.Accent}]protostar[/] from {result.From} to {result.To} [{Theme.Muted}]({Markup.Escape(result.Path!)})[/]");
                ReleaseNotesPresenter.RenderUpdateNews(ReleaseVersion.Parse(result.From)!, result.News);
                return exit;
            case UpdateOutcome.AlreadyNewest:
                AnsiConsole.MarkupLine(result.To!.Text == result.From
                    ? $"{Theme.Done}Already the newest {track} version: {result.From}."
                    : $"{Theme.Done}Already newer than the newest {track} version: this is {result.From}, that is {result.To}.");
                return exit;
            case UpdateOutcome.Available:
                AnsiConsole.MarkupLine($"The newest {track} version is {result.To}. This is {result.From}. To install it:");
                Theme.Line($"  [{Theme.Accent}]protostar update{(chosen is null ? "" : $" --channel {track}")}[/]");
                return exit;
            case UpdateOutcome.Stopped:
                AnsiConsole.MarkupLine($"{Theme.Warning}Stopped. {stillHere}");
                return exit;
            default:
                var symbol = result.Outcome == UpdateOutcome.Refused ? Theme.Warning : Theme.Failed;
                AnsiConsole.MarkupLine($"{symbol}[{Theme.Fail}]Not updated.[/] {Markup.Escape(result.Problem!)} {(result.Outcome == UpdateOutcome.Failed ? stillHere : "")}".TrimEnd());
                if (result.OfferInstaller)
                {
                    AnsiConsole.MarkupLine("To install the newest release in your own folder instead:");
                    Theme.Line($"  [{Theme.Accent}]{Markup.Escape(Installer(result.Channel, OperatingSystem.IsWindows()))}[/]");
                }

                return exit;
        }
    }

    /// <summary>Writes the notice to standard error, so it never mixes with what the command printed.</summary>
    public static void RenderNotice(string newest, string current)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
        console.MarkupLine($"[{Theme.Muted}]protostar {newest} is available, this is {current}. Run[/] [{Theme.Accent}]protostar update[/]");
    }

    /// <summary>The install one-liner from the docs for a track.</summary>
    internal static string Installer(ReleaseChannel channel, bool windows) => (windows, channel) switch
    {
        (true, ReleaseChannel.Edge) => $"& ([scriptblock]::Create((irm {Scripts}/install.ps1))) -Channel edge",
        (true, _) => $"irm {Scripts}/install.ps1 | iex",
        (_, ReleaseChannel.Edge) => $"curl -fsSL {Scripts}/install.sh | sh -s -- --channel edge",
        _ => $"curl -fsSL {Scripts}/install.sh | sh",
    };

    // Applies each report as it is made, as SessionsPresenter does and for the same reason.
    private sealed class Reporter(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
