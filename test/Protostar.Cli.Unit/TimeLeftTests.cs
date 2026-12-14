using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Tests for <see cref="TimeLeftColumn.Words"/>, the time left on a progress line in words (#246).</summary>
public sealed class TimeLeftTests
{
    [Fact]
    public void Says_nothing_before_there_is_a_rate()
    {
        Assert.Equal("", TimeLeftColumn.Words(null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(59)]
    public void Under_a_minute_says_less_than_a_minute(int seconds)
    {
        Assert.Equal("less than a minute left", TimeLeftColumn.Words(TimeSpan.FromSeconds(seconds)));
    }

    [Theory]
    [InlineData(60, "about 1 min left")]
    [InlineData(150, "about 3 min left")]
    [InlineData(13 * 60 + 23, "about 13 min left")]
    [InlineData(13 * 60 + 31, "about 14 min left")]
    [InlineData(59 * 60 + 29, "about 59 min left")]
    public void Under_an_hour_says_whole_minutes_and_never_seconds(int seconds, string expected)
    {
        Assert.Equal(expected, TimeLeftColumn.Words(TimeSpan.FromSeconds(seconds)));
    }

    [Theory]
    [InlineData(59 * 60 + 31, "about 1 h left")]
    [InlineData(83 * 60, "about 1 h 20 min left")]
    [InlineData(126 * 60, "about 2 h 10 min left")]
    [InlineData(10 * 60 * 60 + 2 * 60, "about 10 h left")]
    public void Over_an_hour_says_hours_and_tens_of_minutes(int seconds, string expected)
    {
        Assert.Equal(expected, TimeLeftColumn.Words(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Past_a_day_says_more_than_a_day()
    {
        Assert.Equal("more than a day left", TimeLeftColumn.Words(TimeSpan.FromHours(30)));
    }

    [Fact]
    public void Estimates_from_the_average_rate_since_the_clock_started()
    {
        // 21 MiB/s for a minute, 17.6 GiB to go: the backup from registry#154, about 14 minutes.
        const double MiB = 1024 * 1024;
        var left = TimeLeftColumn.Estimate(21 * MiB * 60, TimeSpan.FromMinutes(1), 17.6 * 1024 * MiB);

        Assert.Equal("about 14 min left", TimeLeftColumn.Words(left));
    }

    [Fact]
    public void Has_no_estimate_until_bytes_have_moved_for_a_few_seconds()
    {
        Assert.Null(TimeLeftColumn.Estimate(0, TimeSpan.FromMinutes(1), 100));
        Assert.Null(TimeLeftColumn.Estimate(100, TimeSpan.FromSeconds(1), 100));
        Assert.Equal(TimeSpan.FromSeconds(10), TimeLeftColumn.Estimate(100, TimeSpan.FromSeconds(10), 100));
    }

    [Fact]
    public void No_phrase_is_wider_than_the_column()
    {
        var phrases = new[] { 0, 1, 59, 100, 3599, 3600, 83 * 60, 23 * 3600 + 59 * 60, 30 * 3600 }
            .Select(s => TimeLeftColumn.Words(TimeSpan.FromSeconds(s)));

        Assert.All(phrases, p => Assert.InRange(p.Length, 1, 23));
    }

    [Fact]
    public void The_estimate_wobbling_by_seconds_does_not_change_the_words()
    {
        // Spectre's estimate moves by seconds from frame to frame; the line should not.
        var words = new[] { 760, 775, 790, 805 }.Select(s => TimeLeftColumn.Words(TimeSpan.FromSeconds(s))).Distinct();

        Assert.Equal(["about 13 min left"], words);
    }
}
