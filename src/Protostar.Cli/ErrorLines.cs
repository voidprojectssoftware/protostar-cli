using Spectre.Console;
using Spectre.Console.Rendering;

namespace Protostar.Cli;

/// <summary>A console that writes error and warning lines to standard error, and everything else to standard output.</summary>
/// <remarks>
/// <para>
/// So standard output carries only what a command was asked for, as a script expects (council wave 6: a token error came
/// out with the table it was piped into, while a refused command line went to standard error). It is the one place the
/// stream is chosen: set as <see cref="AnsiConsole.Console"/> in <c>Program</c>, so presenters keep writing lines as they
/// always have.
/// </para>
/// <para>
/// An error or warning line is one whose first visible text is in <see cref="Theme.Fail"/> or <see cref="Theme.Warn"/>, as
/// docs/process/cli-style.md has them start: <c>✗ Not sent: ...</c>, <c>! Skipped ...</c>, or with no symbol, as on a
/// pipe, the failure's own words in red. Its colour is read from the line's segments, which keep their style whatever
/// the terminal shows. A question (<see cref="Theme.Decision"/>'s <c>?</c>, in amber too) is not a warning and stays.
/// The lines right after an error that carry it on (<see cref="Line.Continuation"/>) go with it.
/// Tables, grids and other layouts are data, even when a cell is red, and stay. <c>--json</c> output never comes here:
/// it is written to standard output directly, errors included.
/// </para>
/// </remarks>
internal sealed class ErrorLines : IAnsiConsole
{
    private static readonly Color FailColour = Style.Parse(Theme.Fail).Foreground;
    private static readonly Color WarnColour = Style.Parse(Theme.Warn).Foreground;
    private static readonly Color MutedColour = Style.Parse(Theme.Muted).Foreground;
    private static readonly Color AccentColour = Style.Parse(Theme.Accent).Foreground;

    private readonly IAnsiConsole _output;
    private readonly IAnsiConsole _errors;

    // Whether the last line went to standard error, so a line that carries it on goes there too.
    private bool _inError;

    public ErrorLines(IAnsiConsole output, IAnsiConsole errors)
    {
        _output = output;
        _errors = errors;
    }

    /// <summary>A console on standard error that draws as <paramref name="output"/> does: the same colours, symbols and width.</summary>
    /// <remarks>Standard error sent to a file gets no escape codes, even when standard output is a terminal.</remarks>
    public static IAnsiConsole StandardError(IAnsiConsole output)
    {
        var capabilities = output.Profile.Capabilities;
        var plain = Console.IsErrorRedirected || !capabilities.Ansi;
        var errors = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(Console.Error),
            Ansi = plain ? AnsiSupport.No : AnsiSupport.Yes,
            ColorSystem = plain ? ColorSystemSupport.NoColors : (ColorSystemSupport)capabilities.ColorSystem,
            Interactive = InteractionSupport.No,
        });
        errors.Profile.Capabilities.Unicode = capabilities.Unicode;
        errors.Profile.Capabilities.Links = capabilities.Links;
        return errors;
    }

    /// <inheritdoc />
    public Profile Profile => _output.Profile;

    /// <inheritdoc />
    public IAnsiConsoleCursor Cursor => _output.Cursor;

    /// <inheritdoc />
    public IAnsiConsoleInput Input => _output.Input;

    /// <inheritdoc />
    public IExclusivityMode ExclusivityMode => _output.ExclusivityMode;

    /// <inheritdoc />
    public RenderPipeline Pipeline => _output.Pipeline;

    /// <inheritdoc />
    public void Clear(bool home) => _output.Clear(home);

    /// <inheritdoc />
    public void WriteAnsi(Action<AnsiWriter> action) => _output.WriteAnsi(action);

    /// <inheritdoc />
    public void Write(IRenderable renderable)
    {
        var line = Classify(renderable, RenderOptions.Create(_output, _output.Profile.Capabilities));
        _inError = line == Line.Error || (_inError && line is Line.Continuation or Line.Blank);
        if (!_inError)
        {
            _output.Write(renderable);
            return;
        }

        // Theme.Line widens the profile for one line, so the error console follows the width of the moment.
        _errors.Profile.Width = _output.Profile.Width;
        _errors.Write(renderable);
    }

    /// <summary>What a write is, for choosing its stream.</summary>
    internal enum Line
    {
        /// <summary>A table, a grid or other layout: data, whatever colour its cells are.</summary>
        Layout,

        /// <summary>A line of text that opens in the failure or warning colour, other than a question.</summary>
        Error,

        /// <summary>A line that carries on the one before: indented, or opening with a muted note or a command to type.</summary>
        Continuation,

        /// <summary>A line with nothing visible on it.</summary>
        Blank,

        /// <summary>Any other line of text.</summary>
        Text,
    }

    /// <summary>What <paramref name="renderable"/> is: an error line goes to standard error, with the lines that carry it on.</summary>
    /// <remarks>
    /// An error is often followed by what to do about it: the candidates to name one by, indented, or the place a file was
    /// kept, muted. Those go with it, so the error and its advice are read together on one stream.
    /// </remarks>
    internal static Line Classify(IRenderable renderable, RenderOptions options)
    {
        if (renderable is not (Markup or Paragraph or Text))
            return Line.Layout;

        var segments = renderable.Render(options, int.MaxValue / 2).Where(s => !s.IsLineBreak).ToList();
        var at = segments.FindIndex(s => s.Text.Trim().Length > 0);
        if (at < 0)
            return Line.Blank;

        var first = segments[at];
        var colour = first.Style.Foreground;
        if (first.Text.Trim() == "?")
            return Line.Text;
        if (colour == FailColour || colour == WarnColour)
            return Line.Error;
        var indented = at > 0 || first.Text.StartsWith(' ');
        return indented || colour == MutedColour || colour == AccentColour ? Line.Continuation : Line.Text;
    }
}
