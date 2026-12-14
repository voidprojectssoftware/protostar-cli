using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Protostar.Cli;

/// <summary>A progress column that says how long is left in words, such as "about 13 min left".</summary>
/// <remarks>
/// Spectre's <see cref="RemainingTimeColumn"/> prints a bare <c>00:13:23</c>, which people read as time spent (#246), and
/// <c>--:--:--</c> before it has a rate. This one says what the time is, and prints nothing until there is a rate.
/// <para>
/// The rate is the average since the first bytes moved, not Spectre's, which samples only the last few seconds: a backup
/// moves in bursts, one transcript at a time, and Spectre's estimate swung between "about 1 min" and "less than a minute"
/// a dozen times in a two-minute run. The words are rounded coarsely too, so seconds never change from frame to frame.
/// </para>
/// Every progress bar that shows time left uses it.
/// </remarks>
internal sealed class TimeLeftColumn : ProgressColumn
{
    // Longer than any phrase Words returns, so the bar beside it keeps its width as the words change.
    private const int Width = 23;

    // How long the average runs before it is shown: the first second or two of a transfer says little about the rest.
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);

    // Per task: when the column first saw bytes moved, and how many there were then.
    private readonly Dictionary<int, (long At, double Done)> _started = [];

    protected override bool NoWrap => true;

    public override int? GetColumnWidth(RenderOptions options) => Width;

    public override IRenderable Render(RenderOptions options, ProgressTask task, TimeSpan deltaTime)
    {
        if (task.IsFinished || task.IsIndeterminate || task.Value <= 0)
            return Text.Empty;
        if (!_started.TryGetValue(task.Id, out var start))
        {
            _started[task.Id] = (Stopwatch.GetTimestamp(), task.Value);
            return Text.Empty;
        }
        var left = Estimate(task.Value - start.Done, Stopwatch.GetElapsedTime(start.At), task.MaxValue - task.Value);
        return new Text(Words(left), Style.Parse(Theme.Muted));
    }

    /// <summary>How long the rest takes at the average rate so far; <c>null</c> while there is too little to go on.</summary>
    /// <param name="moved">How much has moved since the clock started, in the task's units.</param>
    /// <param name="since">How long ago the clock started.</param>
    /// <param name="remaining">How much is still to move, in the same units.</param>
    internal static TimeSpan? Estimate(double moved, TimeSpan since, double remaining) =>
        moved <= 0 || since < Settle ? null : TimeSpan.FromSeconds(Math.Max(0, remaining) * since.TotalSeconds / moved);

    /// <summary>How long is left, in words: "less than a minute left", "about 13 min left", "about 1 h 20 min left"; empty when not known.</summary>
    /// <remarks>Whole minutes under an hour, tens of minutes above it, and "more than a day left" past a day.</remarks>
    internal static string Words(TimeSpan? left)
    {
        if (left is not { } time || time < TimeSpan.Zero)
            return "";
        if (time < TimeSpan.FromMinutes(1))
            return "less than a minute left";
        var minutes = (int)Math.Round(time.TotalMinutes, MidpointRounding.AwayFromZero);
        if (minutes < 60)
            return $"about {minutes} min left";
        if (time >= TimeSpan.FromDays(1))
            return "more than a day left";
        var rounded = (int)Math.Round(time.TotalMinutes / 10, MidpointRounding.AwayFromZero) * 10;
        var (hours, rest) = (rounded / 60, rounded % 60);
        return rest == 0 ? $"about {hours} h left" : $"about {hours} h {rest} min left";
    }
}
