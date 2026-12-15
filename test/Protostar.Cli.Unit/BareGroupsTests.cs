using Protostar.Cli.Infrastructure;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>A bare group runs its list, or shows its help, instead of failing (cli#348).</summary>
public sealed class BareGroupsTests
{
    [Theory]
    [InlineData("agents", "agents list")]
    [InlineData("agent --json", "agent list --json")]
    [InlineData("memories --registry https://r", "memories list --registry https://r")]
    [InlineData("configs", "configs list")]
    [InlineData("sessions", "sessions list")]
    [InlineData("auth token", "auth token list")]
    [InlineData("auth", "auth --help")]
    public void A_bare_group_runs_its_list_or_its_help(string typed, string run) =>
        Assert.Equal(run.Split(' '), BareGroups.Expand(typed.Split(' ')));

    [Theory]
    [InlineData("agents push")]
    [InlineData("agents --help")]
    [InlineData("agents pussh")]
    [InlineData("skills")]
    [InlineData("auth login")]
    [InlineData("auth --registry https://r")]
    [InlineData("auth token --help")]
    [InlineData("sessions --harness-home /h status")]
    public void Anything_else_is_left_as_it_is(string typed) =>
        Assert.Equal(typed.Split(' '), BareGroups.Expand(typed.Split(' ')));
}
