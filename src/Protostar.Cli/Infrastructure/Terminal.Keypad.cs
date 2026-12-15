using System.Reflection;

namespace Protostar.Cli.Infrastructure;

internal static partial class Terminal
{
    /// <summary>Stops .NET writing the terminal's "keypad transmit" codes (<c>ESC[?1h ESC=</c>) to a terminal that is never asked anything.</summary>
    /// <returns>Whether the codes were found and cleared; <c>false</c> on Windows, off a terminal, or on a runtime laid out otherwise.</returns>
    /// <remarks>
    /// <para>
    /// On Linux and macOS, .NET prepares the terminal the first time anything writes to the console or reads its width, and
    /// part of that is terminfo's <c>keypad_xmit</c>, which it writes again after every child process exits (each <c>git</c>
    /// call). Captured output began with them, a dozen times over (council wave 5). Their only use is for reading keys, and
    /// .NET reads arrows and the keypad in either mode, so a prompt works the same without them (checked with Spectre's
    /// selection prompt).
    /// </para>
    /// <para>
    /// The runtime has no setting for it, so this clears the string in its terminfo strings before the console is first used:
    /// call it first thing in <c>Program</c>. It reads private runtime fields; if a runtime moves them, nothing is cleared and
    /// the codes come back, which <c>TerminalKeypadTests</c> notices. Off a terminal, the terminfo database is not even read.
    /// </para>
    /// </remarks>
    public static bool QuietKeypad()
    {
        if (OperatingSystem.IsWindows() || (Console.IsInputRedirected && Console.IsOutputRedirected))
            return false;
        return ClearKeypadTransmit();
    }

    /// <summary>Clears the runtime's <c>keypad_xmit</c> string; whether it was found. <see cref="QuietKeypad"/> without the checks, for a test.</summary>
    internal static bool ClearKeypadTransmit()
    {
        try
        {
            var lazy = typeof(Console).Assembly.GetType("System.ConsolePal")
                ?.GetField("s_terminalFormatStringsInstance", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
            var strings = lazy?.GetType().GetProperty("Value")?.GetValue(lazy);
            if (strings?.GetType().GetField("KeypadXmit", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is not { } keypad)
                return false;
            keypad.SetValue(strings, null);
            return true;
        }
        catch (Exception ex) when (ex is TargetInvocationException or FieldAccessException or ArgumentException or InvalidOperationException)
        {
            // A runtime that keeps them elsewhere, or a terminfo database that cannot be read: the codes are written, as before.
            return false;
        }
    }
}
