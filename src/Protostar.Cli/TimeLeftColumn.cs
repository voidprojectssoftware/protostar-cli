using Spectre.Console;
using Spectre.Console.Rendering;

namespace Protostar.Cli;

/// <summary>A progress column that says how long is left in words, such as "about 13 min left".</summary>
/// <remarks>
/// Spectre's <see cref="RemainingTimeColumn"/> prints a bare <c>00:13:23</c>, which people read as time spent (#246), and
/// <c>--:--:--</c> before it has a rate. This one says what the time is, prints nothing until there is a rate to estimate
/// from, and rounds coarsely, because the estimate jumps early in a long transfer and seconds would change every frame.
/// Every progress bar that shows time left uses it.
/// </remarks>
internal sealed class TimeLeftColumn : ProgressColumn
{
    protected override bool NoWrap => true;

    public override IRenderable Render(RenderOptions options, ProgressTask task, TimeSpan deltaTime) =>
        task.IsFinished || task.IsIndeterminate ? Text.Empty : new Text(Words(task.RemainingTime), Style.Parse(Theme.Muted));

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
