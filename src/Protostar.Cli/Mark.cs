using System.Text;
using Spectre.Console;

namespace Protostar.Cli;

/// <summary>The Void Projects mark, drawn small for a terminal: a constellation, different for every seed.</summary>
/// <remarks>
/// A port of the parts of the website's generator that survive at this size: stars placed on the golden angle, and the
/// brightest few joined by their minimum spanning tree.
/// </remarks>
internal static class Mark
{
    private const int Columns = 16;
    private const int Rows = 8;

    // The mark with the longest line printed beside it. A narrower terminal would wrap that line through the mark.
    private const int MinWidth = 72;

    /// <summary>The longest line of text that fits beside the mark: <see cref="MinWidth"/> less the mark and its margins.</summary>
    internal const int TextWidth = MinWidth - Columns - 5;

    // A character cell is 2 by 4 dots, as in a braille character, which makes the dots square.
    private const double Centre = Columns - 0.5;
    private static readonly double GoldenAngle = Math.PI * (3 - Math.Sqrt(5));

    /// <summary>Prints a new mark with <paramref name="beside"/>, lines of markup, to its right; only the text where the mark is not allowed.</summary>
    public static void Print(params string[] beside)
    {
        var mark = Theme.Decorated && AnsiConsole.Profile.Width >= Needs(beside) ? Draw(Random.Shared.Next(), Theme.Glyphs) : [];
        var top = Math.Max(0, (mark.Length - beside.Length) / 2);
        for (var i = 0; i < Math.Max(mark.Length, beside.Length); i++)
        {
            var text = i - top >= 0 && i - top < beside.Length ? beside[i - top] : "";
            Theme.Line(mark.Length == 0 ? text : $"  {mark[i]}   {text}");
        }
    }

    /// <summary>The terminal width the mark needs beside <paramref name="lines"/>: at least <see cref="MinWidth"/>, more for a longer line, which would otherwise wrap through the mark.</summary>
    internal static int Needs(IEnumerable<string> lines) =>
        Math.Max(MinWidth, Columns + 5 + lines.Select(l => Markup.Remove(l).Length).DefaultIfEmpty(0).Max());

    /// <summary>Plain <paramref name="text"/> in lines that fit beside the mark, broken between words.</summary>
    internal static IEnumerable<string> Fit(string text)
    {
        var line = "";
        foreach (var word in text.Split(' '))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > TextWidth)
            {
                yield return line;
                line = "";
            }
            line = line.Length == 0 ? word : $"{line} {word}";
        }
        yield return line;
    }

    /// <summary>The mark for <paramref name="seed"/> as rows of markup, each the same width; plain ASCII without <paramref name="glyphs"/>.</summary>
    internal static string[] Draw(int seed, bool glyphs)
    {
        var random = new Random(seed);
        var (stars, lines) = Constellation(random);
        var dots = new int[Rows, Columns];
        void Dot(double x, double y)
        {
            var (px, py) = ((int)x, (int)y);
            // Braille numbers its dots down the left column, then the right, with the fourth row added last.
            dots[py / 4, px / 2] |= (py % 4, px % 2) switch { (3, 0) => 0x40, (3, _) => 0x80, (var row, 0) => 1 << row, var (row, _) => 8 << row };
        }
        foreach (var (a, b) in lines)
        {
            var steps = Math.Ceiling(Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)));
            for (var i = 0; i <= steps; i++)
                Dot(a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps);
        }

        // A few faint stars, only where nothing is near: beside a line they would look like a fault in it. ASCII has no
        // character small enough for them.
        var faint = new HashSet<(int Row, int Column)>();
        for (var tries = glyphs ? 12 : 0; tries > 0 && faint.Count < 4; tries--)
        {
            var (row, column) = (random.Next(Rows), random.Next(Columns));
            var near = from r in Enumerable.Range(row - 1, 3) from c in Enumerable.Range(column - 1, 3) select (r, c);
            if (near.All(n => n.r is < 0 or >= Rows || n.c is < 0 or >= Columns || (dots[n.r, n.c] == 0 && !faint.Contains(n))))
                faint.Add((row, column));
        }

        var cells = stars.Select(s => ((int)s.Y / 4, (int)s.X / 2)).ToList();
        return Enumerable.Range(0, Rows).Select(row =>
        {
            var line = new StringBuilder();
            for (var column = 0; column < Columns; column++)
            {
                line.Append(cells.IndexOf((row, column)) switch
                {
                    0 => $"[bold]{(glyphs ? '✦' : '*')}[/]",
                    > 0 => $"[bold]{(glyphs ? '•' : 'o')}[/]",
                    _ when faint.Contains((row, column)) => $"[{Theme.Muted}]·[/]",
                    _ when dots[row, column] == 0 => " ",
                    _ => $"[{Theme.Accent}]{(glyphs ? (char)(0x2800 + dots[row, column]) : '.')}[/]",
                });
            }
            return line.ToString();
        }).ToArray();
    }

    // Stars, the first of them the brightest, and the lines that join them. Drawn again until the stars reach from top to
    // bottom, nearly from side to side and into every quarter, and the lines branch, so no seed is a huddle or a single line.
    internal static (List<(double X, double Y)> Stars, List<((double X, double Y) A, (double X, double Y) B)> Lines) Constellation(Random random)
    {
        static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2);
        while (true)
        {
            // Each star in the middle of its cell, where its character is drawn.
            var turn = random.NextDouble() * Math.Tau;
            var field = Enumerable.Range(0, 24).Select(i =>
            {
                var (radius, angle) = (Centre * Math.Sqrt((i + 0.5) / 24), turn + i * GoldenAngle);
                return (X: Math.Floor((Centre + radius * Math.Cos(angle)) / 2) * 2 + 0.5, Y: Math.Floor((Centre + radius * Math.Sin(angle)) / 4) * 4 + 1.5);
            }).ToList();

            // Each the farthest from those already picked, so they spread over the field.
            var stars = new List<(double X, double Y)> { field[random.Next(field.Count)] };
            for (var picks = random.Next(6, 9); picks > 0; picks--)
                stars.Add(field.MaxBy(s => stars.Min(b => Distance(s, b))));

            // Prim's minimum spanning tree.
            var lines = new List<((double X, double Y) A, (double X, double Y) B)>();
            var (joined, rest) = (stars.Take(1).ToList(), stars.Skip(1).ToList());
            while (rest.Count > 0)
            {
                var line = joined.SelectMany(a => rest.Select(b => (a, b))).MinBy(l => Distance(l.a, l.b));
                lines.Add(line);
                joined.Add(line.b);
                rest.Remove(line.b);
            }

            if (stars.Max(s => s.Y) - stars.Min(s => s.Y) == 4 * (Rows - 1) && stars.Max(s => s.X) - stars.Min(s => s.X) >= 24 &&
                stars.Select(s => (s.X < Centre, s.Y < Centre)).Distinct().Count() == 4 &&
                stars.Any(s => lines.Count(l => l.A == s || l.B == s) > 2))
                return (stars, lines);
        }
    }
}
