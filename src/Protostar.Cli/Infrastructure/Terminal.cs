using Spectre.Console;

namespace Protostar.Cli.Infrastructure;

/// <summary>Whether there is a person at a terminal to ask a question, and the one place a question is asked.</summary>
/// <remarks>
/// <para>
/// Every prompt goes through here (cli#321, cli#337): <see cref="Confirm(string, bool)"/> for a yes or no, <see cref="Prompt{T}"/> for
/// anything else, and <see cref="CanAsk"/> before showing what a question is about. <c>TerminalArchitectureTests</c> fails
/// on a call to <c>AnsiConsole.Confirm</c> or <c>AnsiConsole.Prompt</c>, or a read of <c>Console.IsInputRedirected</c>,
/// anywhere else.
/// </para>
/// <para>
/// A run is told never to ask by <c>--no-input</c> anywhere on the command line, <c>CI=true</c> or
/// <c>PROTOSTAR_NO_INPUT=1</c> (<see cref="NoInput"/>). A container that allocates a terminal (<c>docker -t</c>) looks
/// like a person to every other check, and waited at a question until it was killed (council wave 4).
/// </para>
/// </remarks>
internal static partial class Terminal
{
    /// <summary>The option that tells any command never to ask. <c>Program</c> takes it off the command line before Spectre parses it.</summary>
    public const string NoInputOption = "--no-input";

    /// <summary>The variable that tells any command never to ask when set to <c>1</c> or <c>true</c>.</summary>
    public const string NoInputVariable = "PROTOSTAR_NO_INPUT";

    /// <summary>What told this run never to ask, or <c>null</c> when nothing did. Set once, by <see cref="Configure"/>.</summary>
    public static NoInputSource? NoInput { get; private set; }

    /// <summary>True when the run may ask: nothing said not to, and standard input and standard output are both a terminal that Spectre can prompt on.</summary>
    /// <remarks>
    /// Both ends, because a question on a piped standard output is read by a script, and one with a piped standard input is
    /// answered by it. A command never asks without this, nor with <c>--yes</c> or <c>--json</c> (cli#307).
    /// </remarks>
    public static bool CanAsk => NoInput is null && (Assumed.Value || (!Console.IsInputRedirected && !Console.IsOutputRedirected && AnsiConsole.Profile.Capabilities.Interactive));

    // Set by a unit test that answers on a fake console: the test host's own standard input is never a terminal.
    private static readonly AsyncLocal<bool> Assumed = new();

    /// <summary>Until disposed, treats the console as a terminal a person answers, so a test can answer on a fake console; <see cref="NoInput"/> still wins.</summary>
    internal static IDisposable AssumeTerminal()
    {
        Assumed.Value = true;
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose() => Assumed.Value = false;
    }

    /// <summary>Whether standard input is a pipe or a file: for reading it as data, such as <c>--token-stdin</c>, never to decide whether to ask.</summary>
    public static bool InputRedirected => Console.IsInputRedirected;

    /// <summary>Why the run does not ask, as a clause that ends a sentence: "Not deleted: confirmation is needed and {this}."</summary>
    /// <remarks>Meaningful only when <see cref="CanAsk"/> is false.</remarks>
    public static string WhyNotAsked => Why(NoInput);

    /// <summary>Asks <paramref name="question"/>, or without a person to ask, takes <paramref name="safeDefault"/> and says so on one line.</summary>
    /// <param name="question">The question, as Spectre markup.</param>
    /// <param name="safeDefault">The answer that changes nothing, or least: what a run that cannot ask gets.</param>
    /// <remarks>
    /// A command that has more to say when it cannot ask (what to pass instead, an exit code of 1) checks <see cref="CanAsk"/>
    /// first and says it. One that has not still never waits: the line names the answer taken and why, such as
    /// "Back up now? No: the default, as --no-input was given."
    /// </remarks>
    public static bool Confirm(string question, bool safeDefault)
    {
        if (CanAsk)
            return AnsiConsole.Confirm(question, safeDefault);
        AnsiConsole.MarkupLine(TookDefault(question, safeDefault, NoInput));
        return safeDefault;
    }

    /// <summary>Shows <paramref name="prompt"/> and returns the answer. Only after <see cref="CanAsk"/>: a typed value has no default to take.</summary>
    public static T Prompt<T>(IPrompt<T> prompt) => AnsiConsole.Prompt(prompt);

    /// <summary>Asks a styled yes or no, or without a person to ask, takes its default and says so on one line, as <see cref="Confirm(string, bool)"/> does.</summary>
    /// <param name="prompt">The question as Spectre draws it; its <see cref="ConfirmationPrompt.DefaultValue"/> is the safe default.</param>
    /// <param name="question">The words of the question, as Spectre markup, for the line printed instead.</param>
    public static bool Confirm(ConfirmationPrompt prompt, string question)
    {
        if (CanAsk)
            return AnsiConsole.Prompt(prompt);
        AnsiConsole.MarkupLine(TookDefault(question, prompt.DefaultValue, NoInput));
        return prompt.DefaultValue;
    }

    /// <summary>Reads what says never to ask, from <paramref name="args"/> and the environment, and returns <paramref name="args"/> without <see cref="NoInputOption"/>.</summary>
    /// <remarks>
    /// <c>Program</c> calls it first, once. The option is global, valid before or after any command, so it is taken off
    /// here rather than declared on every command's settings, where Spectre and <c>OptionGuard</c> would refuse it.
    /// </remarks>
    public static string[] Configure(string[] args)
    {
        NoInput = From(args.Contains(NoInputOption), Environment.GetEnvironmentVariable("CI"), Environment.GetEnvironmentVariable(NoInputVariable));
        return WithoutNoInputOption(args);
    }

    /// <summary><paramref name="args"/> without <see cref="NoInputOption"/>, wherever it was.</summary>
    internal static string[] WithoutNoInputOption(string[] args) => [.. args.Where(a => a != NoInputOption)];

    /// <summary>What says never to ask: the option first, then <c>CI</c>, then <see cref="NoInputVariable"/>; <c>null</c> for none.</summary>
    /// <remarks><c>CI</c> is <c>true</c> on GitHub Actions, GitLab, CircleCI and most others; <c>1</c> is taken too, as some set it.</remarks>
    internal static NoInputSource? From(bool option, string? ci, string? variable) =>
        option ? NoInputSource.Option
        : IsOn(ci) ? NoInputSource.Ci
        : IsOn(variable) ? NoInputSource.Variable
        : null;

    /// <summary>The line <see cref="Confirm(string, bool)"/> prints when it cannot ask.</summary>
    internal static string TookDefault(string question, bool answer, NoInputSource? source) =>
        $"{question} {(answer ? "Yes" : "No")}: the default, as {Markup.Escape(Why(source))}.";

    internal static string Why(NoInputSource? source) => source switch
    {
        NoInputSource.Option => $"{NoInputOption} was given",
        NoInputSource.Ci => "CI is set",
        NoInputSource.Variable => $"{NoInputVariable} is set",
        _ => "there is no terminal to ask on",
    };

    private static bool IsOn(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";
}

/// <summary>What told a run never to ask.</summary>
internal enum NoInputSource
{
    /// <summary><c>--no-input</c> on the command line.</summary>
    Option,

    /// <summary><c>CI=true</c>, as CI services set.</summary>
    Ci,

    /// <summary><c>PROTOSTAR_NO_INPUT=1</c>.</summary>
    Variable,
}
