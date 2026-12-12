using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="Mark"/>: seeded, always the same size, and plain ASCII where the terminal has no glyphs.</summary>
public sealed class MarkTests
{
    [Fact]
    public void The_same_seed_draws_the_same_mark_and_other_seeds_draw_others()
    {
        Assert.Equal(Draw(155, glyphs: true), Draw(155, glyphs: true));
        Assert.True(Enumerable.Range(0, 50).Select(seed => string.Join('\n', Draw(seed, glyphs: true))).Distinct().Count() > 45);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Every_seed_fits_the_same_eight_rows_of_sixteen_cells(bool glyphs)
    {
        for (var seed = 0; seed < 2000; seed++)
        {
            var rows = Draw(seed, glyphs);

            Assert.Equal(8, rows.Length);
            Assert.All(rows, row => Assert.Equal(16, row.Length));
            Assert.Single(string.Concat(rows), glyphs ? '✦' : '*');
        }
    }

    [Fact]
    public void Every_seed_reads_as_a_constellation_that_fills_the_space()
    {
        for (var seed = 0; seed < 2000; seed++)
        {
            var stars = Draw(seed, glyphs: true)
                .SelectMany((line, row) => line.Select((c, column) => (c, row, column)))
                .Where(x => x.c is '✦' or '•')
                .ToList();

            Assert.InRange(stars.Count, 7, 9);
            Assert.True(stars.Max(s => s.column) - stars.Min(s => s.column) >= 12, $"seed {seed} is narrow");
            Assert.True(stars.Max(s => s.row) - stars.Min(s => s.row) == 7, $"seed {seed} is flat");
            Assert.Equal(4, stars.Select(s => (s.row < 4, s.column < 8)).Distinct().Count());
            Assert.All(stars, a => Assert.DoesNotContain(stars, b =>
                a != b && Math.Abs(a.row - b.row) <= 1 && Math.Abs(a.column - b.column) <= 1));
        }
    }

    [Fact]
    public void Every_seed_joins_all_its_stars_with_lines_that_branch()
    {
        for (var seed = 0; seed < 2000; seed++)
        {
            var (stars, lines) = Mark.Constellation(new Random(seed));

            Assert.Equal(stars.Count - 1, lines.Count);
            Assert.All(stars, s => Assert.Contains(lines, l => l.A == s || l.B == s));
            Assert.Contains(stars, s => lines.Count(l => l.A == s || l.B == s) > 2);
        }
    }

    [Fact]
    public void Without_glyphs_the_mark_is_ascii()
    {
        for (var seed = 0; seed < 200; seed++)
            Assert.All(string.Concat(Draw(seed, glyphs: false)), c => Assert.InRange(c, ' ', '~'));
    }

    private static string[] Draw(int seed, bool glyphs) => Mark.Draw(seed, glyphs).Select(Markup.Remove).ToArray();
}
