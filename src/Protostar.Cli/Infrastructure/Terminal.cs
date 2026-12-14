using Spectre.Console;

namespace Protostar.Cli.Infrastructure;

/// <summary>Whether there is a person at a terminal to ask a question.</summary>
internal static class Terminal
{
    /// <summary>True when standard input and standard output are both a terminal that Spectre can prompt on.</summary>
    /// <remarks>
    /// Both, because a question on a piped standard output is read by a script, and one with a piped standard input is
    /// answered by it. A command never asks without this, nor with <c>--yes</c> or <c>--json</c> (cli#307).
    /// </remarks>
    public static bool CanAsk => !Console.IsInputRedirected && !Console.IsOutputRedirected && AnsiConsole.Profile.Capabilities.Interactive;
}
