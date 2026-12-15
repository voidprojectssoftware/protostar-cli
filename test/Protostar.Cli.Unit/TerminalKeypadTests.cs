using Protostar.Cli.Infrastructure;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The runtime field <see cref="Terminal.QuietKeypad"/> clears is still where it looks (cli#348).</summary>
public sealed class TerminalKeypadTests
{
    [Fact]
    public void The_runtime_still_keeps_keypad_transmit_where_it_is_cleared()
    {
        if (OperatingSystem.IsWindows())
            return;
        Assert.True(Terminal.ClearKeypadTransmit(), "System.Console no longer keeps keypad_xmit in ConsolePal's terminfo strings; `ESC[?1h ESC=` is back in terminal output.");
    }
}
