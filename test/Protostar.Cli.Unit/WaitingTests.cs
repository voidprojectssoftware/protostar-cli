using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="Waiting"/>: what its line says, and that it is silent where nobody watches, as in a test run.</summary>
public sealed class WaitingTests
{
    private const string Text = "Looking for skills on https://registry.example";

    [Fact]
    public void A_short_wait_says_only_what_it_waits_for()
        => Assert.Equal((Text, ""), Waiting.Line(Text, TimeSpan.FromSeconds(9.9), 97, glyphs: true));

    [Fact]
    public void A_long_wait_says_so_and_for_how_long()
        => Assert.Equal((Text, ". Still waiting, 14 s"), Waiting.Line(Text, TimeSpan.FromSeconds(14.6), 97, glyphs: true));

    [Theory]
    [InlineData(true, "…")]
    [InlineData(false, "...")]
    public void A_narrow_terminal_cuts_the_text_and_keeps_the_time(bool glyphs, string cut)
    {
        var (text, elapsed) = Waiting.Line(Text, TimeSpan.FromSeconds(12), 40, glyphs);

        Assert.Equal(40, text.Length + elapsed.Length);
        Assert.EndsWith(cut, text);
        Assert.Equal(". Still waiting, 12 s", elapsed);
    }

    [Fact]
    public void A_terminal_with_no_room_does_not_throw() => Waiting.Line(Text, TimeSpan.FromSeconds(12), -2, glyphs: true);

    [Fact]
    public async Task It_passes_the_result_and_the_exception_through()
    {
        Assert.Equal(7, await Waiting.ForAsync(Text, () => Task.FromResult(7)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Waiting.ForAsync<int>(Text, () => throw new InvalidOperationException()));
    }

    [Fact]
    public void An_invalid_registry_is_left_for_the_command_to_refuse() => Assert.Equal("the registry", Waiting.Registry("not a url"));
}
