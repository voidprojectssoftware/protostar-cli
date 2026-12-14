using Protostar.Cli.Configurations;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The command a partly applied <c>configs pull</c> says to run again (cli#256).</summary>
public sealed class PullSourceTests
{
    [Theory]
    [InlineData("protostar configs pull global --force", "protostar configs pull global")]
    [InlineData("protostar configs pull --machine vm-dev-01 --force", "protostar configs pull --machine vm-dev-01")]
    [InlineData("protostar configs pull global", "protostar configs pull global")]
    public void Running_again_drops_force(string command, string again) =>
        Assert.Equal(again, new PullSource("x", "configuration", "configuration:1", command).Again);
}
