using Spectre.Console;
using Spectre.Console.Rendering;

namespace Protostar.Cli;

/// <summary>Text that wraps at spaces like Spectre's, but never splits a word: one wider than the line runs past its edge, whole.</summary>
/// <remarks>
/// Spectre folds a word longer than the line into pieces, so at 80 columns a path came out as <c>acme-we</c> and <c>b/...</c>
/// on two lines (council wave 5), and could not be copied. A path, URL or id has no spaces, so keeping words whole keeps them
/// whole. <see cref="WholeWordsConsole"/> applies it to every line of text written, so no call site has to remember.
/// </remarks>
internal sealed class WholeWords : IRenderable
{
    private readonly IRenderable _text;

    public WholeWords(IRenderable text) => _text = text;

    /// <inheritdoc />
    public Measurement Measure(RenderOptions options, int maxWidth) => _text.Measure(options, maxWidth);

    /// <inheritdoc />
    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        // Laid out as one long line per line of the text, then wrapped here.
        var line = new List<Segment>();
        foreach (var segment in _text.Render(options, int.MaxValue / 2))
        {
            if (!segment.IsLineBreak)
            {
                line.Add(segment);
                continue;
            }

            foreach (var wrapped in Wrap(line, maxWidth))
                yield return wrapped;
            yield return Segment.LineBreak;
            line.Clear();
        }

        foreach (var wrapped in Wrap(line, maxWidth))
            yield return wrapped;
    }

    /// <summary>One line's segments wrapped at <paramref name="width"/>, with line breaks between the lines it makes.</summary>
    internal static List<Segment> Wrap(IReadOnlyList<Segment> line, int width)
    {
        var output = new List<Segment>();
        var used = 0;
        var wrapped = false;
        var words = false;
        foreach (var (parts, space, cells) in Tokens(line))
        {
            // Indentation alone never wraps away from the word after it: a long path keeps its indent and runs past the edge.
            if (words && used + cells > width)
            {
                // As Spectre does, white space that would start a wrapped line is dropped, so a line never ends on an empty one.
                wrapped = true;
                used = 0;
                words = false;
                if (space)
                    continue;
            }

            if (wrapped)
                output.Add(Segment.LineBreak);
            wrapped = false;
            words |= !space;
            output.AddRange(parts);
            used += cells;
        }

        return output;
    }

    // Runs of spaces and words, a word taking in every style it spans, so "path" and the "." after it in another style stay together.
    private static List<(List<Segment> Parts, bool Space, int Cells)> Tokens(IReadOnlyList<Segment> line)
    {
        var tokens = new List<(List<Segment> Parts, bool Space, int Cells)>();
        foreach (var segment in line)
        {
            if (segment.IsControlCode)
            {
                if (tokens.Count == 0)
                    tokens.Add(([], false, 0));
                tokens[^1].Parts.Add(segment);
                continue;
            }

            var text = segment.Text;
            var start = 0;
            while (start < text.Length)
            {
                var space = text[start] == ' ';
                var end = start;
                while (end < text.Length && (text[end] == ' ') == space)
                    end++;
                var piece = new Segment(text[start..end], segment.Style);
                if (tokens.Count > 0 && tokens[^1].Space == space)
                {
                    var last = tokens[^1];
                    last.Parts.Add(piece);
                    tokens[^1] = (last.Parts, space, last.Cells + piece.CellCount());
                }
                else
                {
                    tokens.Add(([piece], space, piece.CellCount()));
                }

                start = end;
            }
        }

        return tokens;
    }
}

/// <summary>A console that writes every line of text as <see cref="WholeWords"/>, and everything else as the console it wraps does.</summary>
/// <remarks>
/// Set as <see cref="AnsiConsole.Console"/> in <c>Program</c>, so <c>AnsiConsole.MarkupLine</c> and friends never split a path.
/// Tables, grids and live displays lay their cells out themselves and are passed through untouched.
/// </remarks>
internal sealed class WholeWordsConsole : IAnsiConsole
{
    private readonly IAnsiConsole _console;

    public WholeWordsConsole(IAnsiConsole console) => _console = console;

    /// <inheritdoc />
    public Profile Profile => _console.Profile;

    /// <inheritdoc />
    public IAnsiConsoleCursor Cursor => _console.Cursor;

    /// <inheritdoc />
    public IAnsiConsoleInput Input => _console.Input;

    /// <inheritdoc />
    public IExclusivityMode ExclusivityMode => _console.ExclusivityMode;

    /// <inheritdoc />
    public RenderPipeline Pipeline => _console.Pipeline;

    /// <inheritdoc />
    public void Clear(bool home) => _console.Clear(home);

    /// <inheritdoc />
    public void WriteAnsi(Action<AnsiWriter> action) => _console.WriteAnsi(action);

    /// <inheritdoc />
    public void Write(IRenderable renderable) =>
        _console.Write(renderable is Markup or Paragraph or Text ? new WholeWords(renderable) : renderable);
}
