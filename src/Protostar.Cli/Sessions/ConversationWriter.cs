using System.Text;
using Spectre.Console;

namespace Protostar.Cli.Sessions;

/// <summary>A run of text in one style, a piece of a line <see cref="ConversationWriter"/> writes.</summary>
/// <param name="Style">A Spectre style such as <c>grey</c> or <c>bold blue</c>; <c>null</c> for the default.</param>
internal readonly record struct Span(string Text, string? Style = null);

/// <summary>Writes the lines of <c>sessions show</c>, styled and wrapped for a terminal or plain for a file or pipe.</summary>
/// <remarks>
/// <para>
/// A transcript is millions of lines, and sending each through Spectre's markup parser and renderer cost about 20
/// microseconds a line, most of a 100 MB session's time. This writes the same characters Spectre would: each style's
/// escape codes are asked of Spectre once, and a line that does not fit the terminal is word wrapped the way
/// <see cref="WholeWords"/> wraps it, never cutting a path. A line with any character outside <see cref="IsSimple"/> (wide or combining characters, tabs,
/// control characters), whose width this does not measure, is still handed to Spectre. Output is gathered and written
/// to the console in large pieces rather than one write per line.
/// </para>
/// <para>
/// When the output is not a terminal, lines are written plain: no escape codes and no wrapping. Spectre would have
/// wrapped them at an assumed 80 columns, which splits a line that grep or a script would want whole.
/// </para>
/// </remarks>
internal sealed class ConversationWriter
{
    // Gathered output is written once it passes this, and at every Flush.
    private const int FlushAt = 64 * 1024;

    private readonly IAnsiConsole _console;
    private readonly TextWriter _output;
    private readonly bool _plain;
    private readonly int _width;
    private readonly StringBuilder _buffer = new();
    private readonly Dictionary<string, (string Open, string Close)> _styles = new(StringComparer.Ordinal);
    private readonly List<Span> _line = [];

    /// <param name="console">The console whose capabilities and width styled lines follow.</param>
    /// <param name="output">Where the lines go: the writer behind <paramref name="console"/>.</param>
    /// <param name="plain">Write without escape codes or wrapping, for output that is not a terminal.</param>
    public ConversationWriter(IAnsiConsole console, TextWriter output, bool plain)
    {
        _console = console;
        _output = output;
        _plain = plain;
        _width = Math.Max(1, console.Profile.Width);
    }

    /// <summary>The writer for standard output, plain when it is redirected.</summary>
    public static ConversationWriter ForConsole() => new(AnsiConsole.Console, Console.Out, plain: Console.IsOutputRedirected);

    /// <summary>Writes one line made of <paramref name="spans"/>.</summary>
    public void Line(params ReadOnlySpan<Span> spans)
    {
        if (_plain)
        {
            foreach (var span in spans)
                _buffer.Append(span.Text);
            _buffer.Append(Environment.NewLine);
        }
        else if (AllSimple(spans))
        {
            Wrap(spans);
        }
        else
        {
            var markup = new StringBuilder();
            foreach (var span in spans)
                markup.Append(span.Style is null ? Markup.Escape(span.Text) : $"[{span.Style}]{Markup.Escape(span.Text)}[/]");
            _buffer.Append(_console.ToAnsi(new WholeWords(new Markup(markup.ToString())))).Append(Environment.NewLine);
        }

        if (_buffer.Length >= FlushAt)
            Flush();
    }

    /// <summary>Writes one line of <paramref name="body"/> after <paramref name="lead"/>, which starts each line it wraps onto too.</summary>
    /// <remarks>
    /// A tool's input, a result or an edit is indented under its call, and lines that wrapped to the first column made a diff
    /// or JSON block ragged (council wave 3). The lead (an indent, after the subagent bar when nested) is repeated, and
    /// the body wraps in what is left. Plain output is not wrapped, so it is the same as <see cref="Line"/> there.
    /// </remarks>
    public void Indented(ReadOnlySpan<Span> lead, ReadOnlySpan<Span> body)
    {
        var leadWidth = Length(lead);
        var room = _width - leadWidth;
        if (_plain || Length(lead) + Length(body) <= _width && AllSimple(body) || room < MinimumBody || !AllSimple(lead))
        {
            Line([.. lead, .. body]);
            return;
        }

        var leadLine = new List<Span>(lead.ToArray());
        if (AllSimple(body))
        {
            foreach (var line in Split(body, room))
            {
                Write(leadLine);
                Write(line);
                _buffer.Append(Environment.NewLine);
            }
        }
        else
        {
            // Characters this does not measure are laid out by Spectre, at the width the lead leaves.
            var markup = new StringBuilder();
            foreach (var span in body)
                markup.Append(span.Style is null ? Markup.Escape(span.Text) : $"[{span.Style}]{Markup.Escape(span.Text)}[/]");
            foreach (var line in Narrow(room).ToAnsi(new WholeWords(new Markup(markup.ToString()))).TrimEnd('\n', '\r').Split('\n'))
            {
                Write(leadLine);
                _buffer.Append(line.TrimEnd('\r')).Append(Environment.NewLine);
            }
        }

        if (_buffer.Length >= FlushAt)
            Flush();
    }

    /// <summary>Writes out what has been gathered.</summary>
    public void Flush()
    {
        if (_buffer.Length == 0)
            return;
        _output.Write(_buffer);
        _output.Flush();
        _buffer.Clear();
    }

    // Printable ASCII, and the box and arrow characters the conversation draws: each is one terminal cell.
    private static bool IsSimple(char c) => c is >= ' ' and <= '~' or '│' or '┌' or '└' or '▸' or '◂' or '·';

    private static bool AllSimple(ReadOnlySpan<Span> spans)
    {
        foreach (var span in spans)
        {
            foreach (var c in span.Text)
            {
                if (!IsSimple(c))
                    return false;
            }
        }

        return true;
    }

    // A line that fits is written as it is. One that does not is wrapped as Split lays it out. Ends with the line's newline.
    private void Wrap(ReadOnlySpan<Span> spans)
    {
        if (Length(spans) <= _width)
        {
            foreach (var span in spans)
                _line.Add(span);
            Write(_line);
            _line.Clear();
            _buffer.Append(Environment.NewLine);
            return;
        }

        // Spectre also loses the newline, or adds a blank line, after a line that ends in white space it dropped;
        // a wrapped line here ends in exactly one newline either way.
        foreach (var line in Split(spans, _width))
        {
            Write(line);
            _buffer.Append(Environment.NewLine);
        }
    }

    // The fewest columns a wrapped body keeps beside its lead; less than that and the lead is not repeated.
    private const int MinimumBody = 20;

    private IAnsiConsole? _narrow;

    // A console like this one, but narrower, for a body of characters this does not measure.
    private IAnsiConsole Narrow(int width)
    {
        _narrow ??= AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = _console.Profile.Capabilities.Ansi ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = (ColorSystemSupport)_console.Profile.Capabilities.ColorSystem,
            Out = new AnsiConsoleOutput(TextWriter.Null),
            Interactive = InteractionSupport.No,
        });
        _narrow.Profile.Capabilities.Unicode = _console.Profile.Capabilities.Unicode;
        _narrow.Profile.Width = width;
        return _narrow;
    }

    private static int Length(ReadOnlySpan<Span> spans)
    {
        var length = 0;
        foreach (var span in spans)
            length += span.Text.Length;
        return length;
    }

    // Lays out a line too wide for <paramref name="width"/> as WholeWords lays out a line of markup: the text is cut into
    // words and runs of white space, a word taking in every style it spans; a piece that does not fit ends the line, and
    // white space that would start a wrapped line is dropped. A word wider than the whole line is never cut, unlike
    // Spectre: it starts a line of its own, after the line's indentation if it has nothing else, and runs past the edge
    // (cli#348). Lines left empty are not returned.
    private static List<List<Span>> Split(ReadOnlySpan<Span> spans, int width)
    {
        var lines = new List<List<Span>> { new() };
        var used = 0;
        var words = false;
        foreach (var (parts, space, length) in Tokens(spans))
        {
            if (words && used + length > width)
            {
                lines.Add([]);
                used = 0;
                words = false;
                if (space)
                    continue;
            }

            words |= !space;
            lines[^1].AddRange(parts);
            used += length;
        }

        return [.. lines.Where(l => l.Count > 0)];
    }

    // Runs of spaces and words, each with its pieces in their styles and its length.
    private static List<(List<Span> Parts, bool Space, int Length)> Tokens(ReadOnlySpan<Span> spans)
    {
        var tokens = new List<(List<Span> Parts, bool Space, int Length)>();
        foreach (var span in spans)
        {
            var text = span.Text;
            var start = 0;
            while (start < text.Length)
            {
                var space = text[start] == ' ';
                var end = start;
                while (end < text.Length && (text[end] == ' ') == space)
                    end++;
                var piece = new Span(text[start..end], span.Style);
                if (tokens.Count > 0 && tokens[^1].Space == space)
                {
                    var last = tokens[^1];
                    last.Parts.Add(piece);
                    tokens[^1] = (last.Parts, space, last.Length + piece.Text.Length);
                }
                else
                {
                    tokens.Add(([piece], space, piece.Text.Length));
                }

                start = end;
            }
        }

        return tokens;
    }

    // Writes one line's pieces a style run at a time, as Spectre merges neighbouring segments of one style.
    private void Write(List<Span> line)
    {
        var i = 0;
        while (i < line.Count)
        {
            var style = line[i].Style;
            var j = i;
            var empty = true;
            while (j < line.Count && (line[j].Style == style || line[j].Text.Length == 0))
                empty &= line[j++].Text.Length == 0;
            if (!empty)
            {
                var (open, close) = Codes(style);
                _buffer.Append(open);
                for (var k = i; k < j; k++)
                    _buffer.Append(line[k].Text);
                _buffer.Append(close);
            }

            i = j;
        }
    }

    // The escape codes Spectre writes around text in this style on this console, asked of it once per style.
    private (string Open, string Close) Codes(string? style)
    {
        if (style is null)
            return ("", "");
        if (!_styles.TryGetValue(style, out var codes))
        {
            var sample = _console.ToAnsi(new Markup($"[{style}]x[/]"));
            var at = sample.IndexOf('x');
            codes = (sample[..at], sample[(at + 1)..]);
            _styles[style] = codes;
        }

        return codes;
    }
}
