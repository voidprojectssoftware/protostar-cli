using System.Runtime.InteropServices;
using Protostar.Cli.Auth;
using Spectre.Console;

namespace Protostar.Cli;

/// <summary>One line on a terminal that says what a command is waiting for. The rules for it are in docs/process/cli-style.md.</summary>
/// <remarks>
/// <para>
/// Wrap the work that talks to the registry in <see cref="ForAsync{T}"/>. The line goes to standard error, appears only
/// when the work takes longer than <see cref="Delay"/>, and is gone before the result is printed. Where
/// <see cref="Shown"/> is false nothing is ever written.
/// </para>
/// <para>
/// A terminal has one such line, so the state is static. A wait started inside another takes the line until it ends, and
/// whatever prints or asks in the middle of one does so under <see cref="Pause"/>. The line never hides the cursor, so there
/// is no way of ending the process, <c>kill -9</c> included, that leaves a terminal without one.
/// </para>
/// </remarks>
internal sealed class Waiting : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(200);

    /// <summary>How long a wait may take before it says so.</summary>
    internal static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

    private const string ClearLine = "\r\x1b[K";
    private const string ShowCursor = "\x1b[?25h";

    private static readonly Lock Gate = new();
    private static Waiting? _current;
    private static int _pauses;
    private static bool _drawn;
    private static bool _stopped;
    private static PosixSignalRegistration[]? _signals;

    private readonly Waiting? _outer;
    private readonly Timer? _timer;
    private string _text;
    private long _startedAt = Environment.TickCount64;
    private long _visibleFrom = Environment.TickCount64 + (long)Delay.TotalMilliseconds;
    private int _frame;

    private Waiting(string text)
    {
        _text = text;
        if (!Shown)
            return;
        lock (Gate)
        {
            WatchSignals();
            Clear();
            _outer = _current;
            _current = this;
        }
        _timer = new Timer(_ => Draw(), null, Delay, Frame);
    }

    /// <summary>The star the line twinkles with, also the last column of the session backup's progress bar.</summary>
    public static Spinner Star { get; } = new Twinkle();

    /// <summary>Whether a person is watching: output and errors both on a terminal with colour on, and no <c>--json</c>.</summary>
    public static bool Shown { get; } = Theme.Decorated && !Console.IsErrorRedirected && Environment.GetEnvironmentVariable("TERM") != "dumb" &&
        AnsiConsole.Profile.Capabilities.Interactive && !Environment.GetCommandLineArgs().Contains("--json");

    /// <summary>Runs <paramref name="work"/> with <paramref name="text"/> on the line, such as "Looking for skills on https://example.com".</summary>
    public static async Task<T> ForAsync<T>(string text, Func<Task<T>> work)
    {
        using (Start(text))
            return await work();
    }

    /// <summary>Starts a wait that lasts until it is disposed, for work with several steps to <see cref="Say"/>.</summary>
    public static Waiting Start(string text) => new(text);

    /// <summary>Says what the next step is. A line already visible changes at once.</summary>
    public void Say(string text)
    {
        lock (Gate)
        {
            _text = text;
            _startedAt = Environment.TickCount64;
            if (_drawn)
                Draw();
        }
    }

    /// <summary>Clears the line and keeps it away until disposed, for printing, asking or a progress bar in the middle of a wait.</summary>
    public static IDisposable Pause()
    {
        lock (Gate)
        {
            WatchSignals();
            _pauses++;
            Clear();
        }
        return new Paused();
    }

    /// <summary>The registry <paramref name="option"/> resolves to, for a wait's text.</summary>
    public static string Registry(string? option)
    {
        try
        {
            return RegistryEndpoint.CredentialKey(RegistryEndpoint.Resolve(option));
        }
        catch (FormatException)
        {
            // The command refuses the URL itself, before it waits for anything.
            return "the registry";
        }
    }

    /// <summary>After a command that gave up on a registry that did not answer, says what to try next.</summary>
    public static void PrintNextStep()
    {
        if (Shown && RegistryEndpoint.TimedOut is { } registry)
            Console.Error.WriteLine($"Gave up waiting for {RegistryEndpoint.CredentialKey(registry)}. Check that it is up and that the URL is right, then run the command again.");
        else if (Shown && RegistryEndpoint.Untrusted is { } untrusted)
            Console.Error.WriteLine($"This machine does not trust the certificate of {TrustedKeys.Origin(untrusted)}. Run `protostar setup --registry {TrustedKeys.Origin(untrusted)}` to see why.");
    }

    public void Dispose()
    {
        if (_timer is null)
            return;
        _timer.Dispose();
        lock (Gate)
        {
            Clear();
            _current = _outer;
            _outer?.Restart();
        }
    }

    /// <summary>The line's text, at most <paramref name="width"/> characters: what is waited for and, once that takes long, for how long.</summary>
    internal static (string Text, string Elapsed) Line(string text, TimeSpan waited, int width, bool glyphs)
    {
        var elapsed = waited < Long ? "" : $". Still waiting, {(int)waited.TotalSeconds} s";
        var room = Math.Max(0, width - elapsed.Length);
        if (text.Length <= room)
            return (text, elapsed);
        var cut = glyphs ? "…" : "...";
        return (text[..Math.Max(0, room - cut.Length)] + cut, elapsed);
    }

    private void Draw()
    {
        lock (Gate)
        {
            var now = Environment.TickCount64;
            if (_stopped || _pauses > 0 || _current != this || now < _visibleFrom)
                return;
            // Two columns for the star, and the last one stays empty: some terminals wrap as soon as it is written.
            var (text, elapsed) = Line(_text, TimeSpan.FromMilliseconds(now - _startedAt), AnsiConsole.Profile.Width - 3, Theme.Glyphs);
            var star = Star.Frames[_frame++ % Star.Frames.Count];
            var line = AnsiConsole.Console.ToAnsi(new Markup($"[{Theme.Accent}]{star}[/] {Markup.Escape(text)}[{Theme.Muted}]{elapsed}[/]"));
            // One write, over the old line, so the line never flickers.
            Console.Error.Write($"\r{line}\x1b[K");
            _drawn = true;
        }
    }

    // Back from a pause or an inner wait: what happens next is a new wait, so a fast one shows nothing.
    private void Restart()
    {
        _startedAt = Environment.TickCount64;
        _visibleFrom = _startedAt + (long)Delay.TotalMilliseconds;
    }

    private static void Clear()
    {
        if (!_drawn)
            return;
        Console.Error.Write(ClearLine);
        _drawn = false;
    }

    private static void WatchSignals()
    {
        if (Shown)
            _signals ??= [.. new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP }.Select(s => PosixSignalRegistration.Create(s, _ => Stop()))];
    }

    // On Ctrl+C or a kill, whether the process ends now or the command finishes what it is doing first. Only the session
    // backup's progress bar hides the cursor, and a second Ctrl+C ends the process before Spectre shows it again.
    private static void Stop()
    {
        lock (Gate)
        {
            _stopped = true;
            Clear();
            Console.Error.Write(ShowCursor);
        }
    }

    private sealed class Paused : IDisposable
    {
        public void Dispose()
        {
            lock (Gate)
            {
                if (--_pauses == 0)
                    _current?.Restart();
            }
        }
    }

    // The mark's own stars, brightening and fading.
    private sealed class Twinkle : Spinner
    {
        public override TimeSpan Interval => Frame;
        public override bool IsUnicode => Theme.Glyphs;
        public override IReadOnlyList<string> Frames { get; } = Theme.Glyphs ? ["·", "•", "✦", "•"] : [".", "o", "*", "o"];
    }
}
