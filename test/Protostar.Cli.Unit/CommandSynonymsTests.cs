using Protostar.Cli.Infrastructure;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Tests for <see cref="CommandSynonyms"/>: a word that means a command, such as <c>backup</c>, gets the command it means.</summary>
public sealed class CommandSynonymsTests
{
    private static readonly string[] Commands = ["setup", "sync", "auth", "search", "update", "skills", "skill"];

    [Theory]
    [InlineData("backup", "protostar sync")]
    [InlineData("Backup", "protostar sync")]
    [InlineData("restore", "protostar setup")]
    [InlineData("login", "protostar auth login")]
    [InlineData("logout", "protostar auth logout")]
    [InlineData("whoami", "protostar auth status")]
    [InlineData("upgrade", "protostar update")]
    public void A_word_that_means_a_command_gets_that_command(string typed, string meant)
    {
        var error = CommandSynonyms.Check([typed, "--yes"], Commands);

        Assert.NotNull(error);
        Assert.StartsWith($"Unknown command '{typed}'. Did you mean `{meant}`?", error);
        Assert.EndsWith($"{meant} --help", error);
    }

    [Theory]
    [InlineData("sync")]
    [InlineData("skills")]
    [InlineData("frobnicate")]
    [InlineData("--help")]
    public void A_real_command_or_an_unrelated_word_is_left_to_the_parser(string typed) =>
        Assert.Null(CommandSynonyms.Check([typed], Commands));

    [Fact]
    public void Only_the_first_word_counts() =>
        Assert.Null(CommandSynonyms.Check(["skills", "backup"], Commands));

    [Fact]
    public void An_empty_command_line_is_the_default_command() =>
        Assert.Null(CommandSynonyms.Check([], Commands));
}
