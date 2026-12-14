using Protostar.Cli.Commands;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Tests for the refusals of <c>configs show</c>, <c>pull</c> and <c>delete</c>, which take exactly one of a configuration, <c>--machine</c> or <c>--id</c> (#299).</summary>
public sealed class ConfigTargetSettingsTests
{
    private const string SnapshotId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    [Theory]
    [InlineData("show")]
    [InlineData("pull")]
    [InlineData("delete")]
    public void Nothing_given_says_what_to_give_without_not_both(string verb)
    {
        ConfigTargetSettings settings = verb switch
        {
            "show" => new ConfigShowCommand.Settings(),
            "pull" => new ConfigPullCommand.Settings(),
            _ => new ConfigDeleteCommand.Settings(),
        };

        var result = settings.Validate();

        Assert.False(result.Successful);
        Assert.Equal(ConfigTargetSettings.NoneGiven, result.Message);
        Assert.DoesNotContain("not both", result.Message);
    }

    [Fact]
    public void Blank_values_count_as_nothing_given() =>
        Assert.Equal(ConfigTargetSettings.NoneGiven, new ConfigShowCommand.Settings { Name = " ", Machine = "" }.Validate().Message);

    [Theory]
    [InlineData("global", "laptop", null)]
    [InlineData("global", null, SnapshotId)]
    [InlineData(null, "laptop", SnapshotId)]
    [InlineData("global", "laptop", SnapshotId)]
    public void More_than_one_given_says_not_both(string? name, string? machine, string? id) =>
        Assert.Equal(ConfigTargetSettings.MoreThanOneGiven, new ConfigShowCommand.Settings { Name = name, Machine = machine, Id = id }.Validate().Message);

    [Theory]
    [InlineData("global", null, null)]
    [InlineData(null, "laptop", null)]
    [InlineData(null, null, SnapshotId)]
    public void Exactly_one_given_is_accepted(string? name, string? machine, string? id) =>
        Assert.True(new ConfigPullCommand.Settings { Name = name, Machine = machine, Id = id }.Validate().Successful);

    [Fact]
    public void A_short_id_is_still_refused() =>
        Assert.Contains("--id needs a snapshot's full id", new ConfigDeleteCommand.Settings { Id = "3f25" }.Validate().Message);
}
