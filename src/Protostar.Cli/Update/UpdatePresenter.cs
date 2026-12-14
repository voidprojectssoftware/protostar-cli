using Spectre.Console;

namespace Protostar.Cli.Update;

/// <summary>Prints what <c>protostar update</c> did, and the notice that a newer version exists.</summary>
internal static class UpdatePresenter
{
    private const string Scripts = "https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts";

    /// <summary>Runs <paramref name="update"/> under a download bar on a terminal. Redirected output gets only the result.</summary>
    public static async Task<UpdateResult> WithProgressAsync(Func<IProgress<DownloadProgress>?, Task<UpdateResult>> update)
    {
        if (!AnsiConsole.Profile.Capabilities.Interactive || Console.IsOutputRedirected)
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

    /// <param name="chosen">The track given with <c>--channel</c>, which the printed command has to repeat.</param>
    public static int Render(UpdateResult result, ReleaseChannel? chosen)
    {
        var track = ReleaseFeed.Name(result.Channel);
        var stillHere = $"protostar {result.From} is still installed.";
        switch (result.Outcome)
        {
            case UpdateOutcome.Updated:
                Theme.Line($"{Theme.Done}Updated [{Theme.Accent}]protostar[/] from {result.From} to {result.To} [{Theme.Muted}]({Markup.Escape(result.Path!)})[/]");
                ReleaseNotesPresenter.RenderUpdateNews(ReleaseVersion.Parse(result.From)!, result.News);
                return 0;
            case UpdateOutcome.AlreadyNewest:
                AnsiConsole.MarkupLine(result.To!.Text == result.From
                    ? $"{Theme.Done}Already the newest {track} version: {result.From}."
                    : $"{Theme.Done}Already newer than the newest {track} version: this is {result.From}, that is {result.To}.");
                return 0;
            case UpdateOutcome.Available:
                AnsiConsole.MarkupLine($"The newest {track} version is {result.To}. This is {result.From}. To install it:");
                Theme.Line($"  [{Theme.Accent}]protostar update{(chosen is null ? "" : $" --channel {track}")}[/]");
                return 0;
            case UpdateOutcome.Stopped:
                AnsiConsole.MarkupLine($"{Theme.Warning}Stopped. {stillHere}");
                return 1;
            default:
                var symbol = result.Outcome == UpdateOutcome.Refused ? Theme.Warning : Theme.Failed;
                AnsiConsole.MarkupLine($"{symbol}[{Theme.Fail}]Not updated.[/] {Markup.Escape(result.Problem!)} {(result.Outcome == UpdateOutcome.Failed ? stillHere : "")}".TrimEnd());
                if (result.OfferInstaller)
                {
                    AnsiConsole.MarkupLine("To install the newest release in your own folder instead:");
                    Theme.Line($"  [{Theme.Accent}]{Markup.Escape(Installer(result.Channel, OperatingSystem.IsWindows()))}[/]");
                }

                return 1;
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
