using System.Reflection;
using Protostar.Cli.Infrastructure;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Every question goes through <see cref="Terminal"/>, read from the CLI's IL (cli#321, cli#337).</summary>
/// <remarks>
/// A prompt asked anywhere else skips <see cref="Terminal.CanAsk"/>: it asked a script on a piped standard output (cli#321),
/// and waited forever in a container that allocates a terminal, whatever <c>--no-input</c> or <c>CI</c> said (council wave 4).
/// </remarks>
public sealed class TerminalArchitectureTests
{
    private static readonly Assembly Cli = typeof(Terminal).Assembly;

    [Fact]
    public void Only_Terminal_asks_a_question_or_reads_whether_input_is_a_terminal()
    {
        var asking = Il.Methods(Cli).Where(m => Il.Calls(m).Any(Asks)).ToList();
        Assert.Contains(asking, m => Il.IsInside(m.DeclaringType, typeof(Terminal)));

        var offenders = asking
            .Where(m => !Il.IsInside(m.DeclaringType, typeof(Terminal)))
            .Select(m => $"{Il.Name(m)} calls {string.Join(", ", Il.Calls(m).Where(Asks).Select(Il.Name).Distinct())}")
            .ToList();
        Assert.True(offenders.Count == 0,
            "Ask through Terminal.Confirm or Terminal.Prompt, after Terminal.CanAsk, and read Terminal.InputRedirected for standard input as data:\n" +
            string.Join("\n", offenders));
    }

    // A prompt shown on the global console or any other, a key or line read from the console, and the redirect check
    // whose meaning Terminal.CanAsk owns.
    private static bool Asks(MethodBase call) => call.DeclaringType switch
    {
        { } type when type == typeof(AnsiConsole) => call.Name is "Confirm" or "Prompt" or "Ask" or "AskAsync" or "PromptAsync",
        { } type when type == typeof(AnsiConsoleExtensions) => call.Name.StartsWith("Confirm", StringComparison.Ordinal)
            || call.Name.StartsWith("Prompt", StringComparison.Ordinal) || call.Name.StartsWith("Ask", StringComparison.Ordinal),
        { } type when call.Name is "Show" or "ShowAsync" => type.GetInterfaces().Append(type).Any(IsPrompt),
        { } type when type == typeof(Console) => call.Name is "get_IsInputRedirected" or "ReadKey" or "ReadLine",
        _ => false,
    };

    private static bool IsPrompt(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IPrompt<>);
}
