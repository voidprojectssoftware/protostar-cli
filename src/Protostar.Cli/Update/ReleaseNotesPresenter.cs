using System.Text.Json;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Update;

/// <summary>Prints release notes: <c>protostar changelog</c>, what is new after <c>protostar update</c>, and the first-run notice.</summary>
internal static class ReleaseNotesPresenter
{
    /// <summary>How many changes the notice and <c>protostar update</c> print before they cut the list short.</summary>
    internal const int Cap = 12;

    /// <summary>Prints <c>protostar changelog</c>: this build's release, or with <paramref name="since"/> every release after it.</summary>
    /// <param name="running">The running version; <c>null</c> when it is not one a release could have.</param>
    public static int Render(ReleaseNotes notes, ReleaseVersion? running, ReleaseVersion? since, bool json)
    {
        IReadOnlyList<ReleaseSection> releases = since is null
            ? notes.For(running) is { } own ? [own] : []
            : notes.Between(since, running);

        var unreleased = Unreleased(notes, running, since);

        if (json)
        {
            SessionsJson.WriteObject(JsonSerializer.SerializeToNode(
                new ReleaseNotesJson(running?.Text, since?.Text, releases, ReleaseNotes.ChangelogUrl, unreleased), ReleaseNotes.JsonOptions)!);
            return 0;
        }

        var console = AnsiConsole.Console;
        if (unreleased is not null)
        {
            Write(console, $"This is {running}, an edge build. What it has that no release has yet{(releases.Count > 0 ? $", then {releases[0].Version}'s notes" : "")}:");
            WriteRelease(console, new ReleaseSection(running!.Text, null, unreleased), int.MaxValue);
        }
        else if (releases.Count == 0)
            Write(console, since is null
                ? "This build has no release notes."
                : $"Nothing new since {since}{(running is null ? "" : $": this is {running}")}.");
        else if (since is null && running is not null)
            WriteOwnOrNewestIn(console, running, releases[0]);

        foreach (var release in releases)
            WriteRelease(console, release, int.MaxValue);
        Write(console, $"[{Theme.Muted}]The full changelog: {ReleaseNotes.ChangelogUrl}[/]");
        return 0;
    }

    /// <summary>Writes the first-run notice to standard error: what is new in <paramref name="news"/>, cut at <see cref="Cap"/>.</summary>
    /// <param name="from">The version last seen; <c>null</c> after an upgrade from a version that kept no record, when
    /// <paramref name="news"/> is the one release <paramref name="to"/> is or contains.</param>
    public static void RenderNotice(ReleaseVersion? from, ReleaseVersion to, IReadOnlyList<ReleaseSection> news)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
        Write(console, $"[{Theme.Accent}]protostar[/] {to}: what's new{(from is null ? "" : $" since {from}")}");
        if (from is null)
            WriteNewestIn(console, to, news[0]);
        WriteNews(console, from, news);
        console.WriteLine();
    }

    /// <summary>Says which release a build's notes are, when it is not the build's own: an edge build's, the newest it contains.</summary>
    private static void WriteNewestIn(IAnsiConsole console, ReleaseVersion running, ReleaseSection release)
    {
        if (release.Parsed.CompareTo(running) != 0)
            Write(console, $"This is {running}{(running.Channel == ReleaseChannel.Edge ? ", an edge build" : "")}. The newest release in it is {release.Version}:");
    }

    /// <summary>An edge build's own changes, newer than any release it contains, when it was built with them and no <c>--since</c> was given; otherwise <c>null</c>.</summary>
    internal static IReadOnlyList<ReleaseChange>? Unreleased(ReleaseNotes notes, ReleaseVersion? running, ReleaseVersion? since) =>
        since is null && running?.Channel == ReleaseChannel.Edge && notes.Unreleased.Count > 0 ? notes.Unreleased : null;

    /// <summary>For <c>protostar changelog</c>: says when the notes are not the build's own, and for an edge build that its newer changes are not in them.</summary>
    private static void WriteOwnOrNewestIn(IAnsiConsole console, ReleaseVersion running, ReleaseSection release)
    {
        if (release.Parsed.CompareTo(running) == 0)
            return;
        if (running.Channel == ReleaseChannel.Edge)
            Write(console, $"This is {running}, an edge build after {release.Version}. These are {release.Version}'s notes; what changed since is not in them:");
        else
            WriteNewestIn(console, running, release);
    }

    /// <summary>Writes what is new after an update: the releases in <paramref name="news"/> cut at <see cref="Cap"/>, or the changelog's address when there are none.</summary>
    /// <param name="news"><c>null</c> when the new version could not be asked.</param>
    public static void RenderUpdateNews(ReleaseVersion from, IReadOnlyList<ReleaseSection>? news)
    {
        var console = AnsiConsole.Console;
        if (news is not { Count: > 0 })
        {
            Write(console, $"[{Theme.Muted}]Release notes: {ReleaseNotes.ChangelogUrl}[/]");
            return;
        }

        Write(console, "What's new:");
        if (!WriteNews(console, from, news))
            Write(console, $"[{Theme.Muted}]The full changelog: {ReleaseNotes.ChangelogUrl}[/]");
    }

    /// <summary>Writes the releases, at most <see cref="Cap"/> changes, then the command for the rest. Returns whether it cut them short.</summary>
    /// <param name="from"><c>null</c> when <paramref name="news"/> is the running build's own release, which <c>protostar changelog</c> prints whole.</param>
    internal static bool WriteNews(IAnsiConsole console, ReleaseVersion? from, IReadOnlyList<ReleaseSection> news)
    {
        var left = Cap;
        foreach (var release in news)
            left = WriteRelease(console, release, left);
        if (left >= 0)
            return false;

        Write(console, $"  {-left} more. To see them all: [{Theme.Accent}]protostar changelog{(from is null ? "" : $" --since {from}")}[/]");
        return true;
    }

    /// <summary>Writes a release's heading and up to <paramref name="room"/> of its changes, grouped as the file groups them.</summary>
    /// <returns>The room left; below zero by the number of changes left out.</returns>
    private static int WriteRelease(IAnsiConsole console, ReleaseSection release, int room)
    {
        if (room <= 0)
            return room - release.Changes.Count;

        Write(console, $"[bold]{Markup.Escape(release.Version)}[/]{(release.Date is null ? "" : $" [{Theme.Muted}]({Markup.Escape(release.Date)})[/]")}");
        foreach (var group in release.Changes.GroupBy(c => c.Group))
        {
            if (room <= 0)
            {
                room -= group.Count();
                continue;
            }

            Write(console, $"  {Markup.Escape(group.Key)}");
            foreach (var change in group)
            {
                if (room-- > 0)
                    Write(console, $"    {(change.Scope is null ? "" : $"[{Theme.Muted}]{Markup.Escape(change.Scope)}:[/] ")}{Markup.Escape(change.Text)}");
            }
        }

        return room;
    }

    // A change, a command or an address is never wrapped, as Theme.Line does it for standard output.
    private static void Write(IAnsiConsole console, string markup)
    {
        var width = console.Profile.Width;
        console.Profile.Width = int.MaxValue / 2;
        try
        {
            console.MarkupLine(markup);
        }
        finally
        {
            console.Profile.Width = width;
        }
    }
}
