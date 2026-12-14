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
    public void The_estimate_wobbling_by_seconds_does_not_change_the_words()
    {
        // Spectre's estimate moves by seconds from frame to frame; the line should not.
        var words = new[] { 760, 775, 790, 805 }.Select(s => TimeLeftColumn.Words(TimeSpan.FromSeconds(s))).Distinct();

        Assert.Equal(["about 13 min left"], words);
    }
}
