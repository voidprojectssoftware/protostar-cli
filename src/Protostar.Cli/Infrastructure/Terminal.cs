using Protostar.Cli.Auth;
using Spectre.Console;

namespace Protostar.Cli.Infrastructure;

/// <summary>Whether there is a person at a terminal to ask a question, and the one place a question is asked.</summary>
/// <remarks>
/// <para>
/// Every prompt goes through here (cli#321, cli#337): <see cref="Confirm(string, bool)"/> for a yes or no, <see cref="Choose"/>
/// for one of a few letters, <see cref="Prompt{T}"/> for anything else, and <see cref="CanAsk"/> before showing what a question
/// is about. <c>TerminalArchitectureTests</c> fails on a call to <c>AnsiConsole.Confirm</c> or <c>AnsiConsole.Prompt</c>, or a
/// read of <c>Console.IsInputRedirected</c>, anywhere else.
/// </para>
/// <para>
/// A run is told never to ask by <c>--no-input</c> anywhere on the command line, <c>CI=true</c>, <c>PROTOSTAR_NO_INPUT=1</c>,
/// or an access token in <c>PROTOSTAR_TOKEN</c> (<see cref="NoInput"/>). A container that allocates a terminal
/// (<c>docker -t</c>) looks like a person to every other check, and waited at a question until it was killed (council waves
/// 4 and 5). The token is how the docs tell a container to sign in, so it says the same as <c>CI</c> (cli#346).
/// </para>
/// <para>
/// With standard input a pipe, such as <c>--token-stdin</c>, and standard output a terminal, a question is read from the
/// terminal itself (<c>/dev/tty</c>, <c>CONIN$</c> on Windows), as ssh and sudo do (cli#346). Only a yes or no and
/// <see cref="Choose"/> are asked there: a typed value or an editor needs standard input itself (<see cref="CanType"/>).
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

    /// <summary>True when the run may ask a question: nothing said not to, standard output is a terminal, and a person answers on standard input or on the terminal itself.</summary>
    /// <remarks>
    /// Standard output, because a question on a piped standard output is read by a script. Standard input, or failing that the
    /// terminal opened directly, because a question answered from a piped standard input is answered by the pipe. A command
    /// never asks without this, nor with <c>--yes</c> or <c>--json</c> (cli#307). Spectre counts a console with a piped standard
    /// input as one nobody answers, so with a pipe whether the terminal opens is what decides; where there is none, such as on
    /// a CI runner, it does not.
    /// </remarks>
    public static bool CanAsk => NoInput is null && (Assumed.Value ||
        (!Console.IsOutputRedirected && (Console.IsInputRedirected ? Tty.Value is not null : AnsiConsole.Profile.Capabilities.Interactive)));

    /// <summary>True when the run may ask for a typed value or open an editor: <see cref="CanAsk"/>, with standard input the terminal itself.</summary>
    public static bool CanType => CanAsk && (Assumed.Value || !Console.IsInputRedirected);

    // Set by a unit test that answers on a fake console: the test host's own standard input is never a terminal.
    private static readonly AsyncLocal<bool> Assumed = new();

    // The terminal, opened for reading when standard input is not it; null when there is none, as on a CI runner or under
    // cron, where opening it fails. Opened at most once, and only when a question could be asked there.
    private static readonly Lazy<TextReader?> Tty = new(OpenTty);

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
    public static bool Confirm(string question, bool safeDefault) =>
        Ask(new ConfirmationPrompt(question) { DefaultValue = safeDefault }, question, question);

    /// <summary>Shows <paramref name="prompt"/> and returns the answer. Only after <see cref="CanType"/>: a typed value has no default to take.</summary>
    public static T Prompt<T>(IPrompt<T> prompt) => AnsiConsole.Prompt(prompt);

    /// <summary>Shows <paramref name="prompt"/> and reads a secret typed after it, showing nothing of it, as a password prompt does. Only after <see cref="CanType"/>.</summary>
    /// <param name="prompt">The prompt, as Spectre markup.</param>
    /// <remarks>
    /// For <c>--token-stdin</c> when standard input is the terminal itself: what was typed or pasted used to be echoed, then
    /// refused, so an access token showed on screen (council wave 6). Read through Spectre on standard input, never on the
    /// terminal opened behind a pipe (<see cref="CanType"/>). Empty input asks again.
    /// </remarks>
    public static string Secret(string prompt) => AnsiConsole.Prompt(new TextPrompt<string>(prompt).Secret(null));

    /// <summary>Asks a plan's styled yes or no, or without a person to ask, takes its default and says so on one line, as <see cref="Confirm(string, bool)"/> does.</summary>
    /// <param name="prompt">The question as Spectre draws it (<c>PlanView.Question</c>); its <see cref="ConfirmationPrompt.DefaultValue"/> is the safe default.</param>
    /// <param name="question">The words of the question, as Spectre markup, for the line printed instead.</param>
    /// <remarks>Spectre keeps a prompt's text to itself, so on the terminal opened directly the question is shown after the decision mark, as a plan asks it.</remarks>
    public static bool Confirm(ConfirmationPrompt prompt, string question) => Ask(prompt, $"{Theme.Decision}{question}", question);

    // The yes or no of both Confirm overloads; shown is the question as the terminal opened directly shows it.
    private static bool Ask(ConfirmationPrompt prompt, string shown, string question)
    {
        if (!CanAsk)
        {
            AnsiConsole.MarkupLine(TookDefault(question, prompt.DefaultValue, NoInput));
            return prompt.DefaultValue;
        }

        if (OnStandardInput)
            return AnsiConsole.Prompt(prompt);
        var yes = prompt.Yes.ToString();
        var answer = AskOnTty(shown, [yes, prompt.No.ToString()], prompt.DefaultValue ? yes : prompt.No.ToString(), prompt.ChoicesStyle, prompt.DefaultValueStyle);
        return answer == yes;
    }

    /// <summary>Asks <paramref name="question"/> with one of <paramref name="answers"/>, each a short word or letter, and returns the one given, or <paramref name="defaultAnswer"/> on Enter.</summary>
    /// <param name="question">The question, as Spectre markup.</param>
    /// <param name="answers">What may be typed, in the order shown, compared ignoring case.</param>
    /// <param name="defaultAnswer">What Enter gives; one of <paramref name="answers"/>.</param>
    /// <param name="choicesStyle">The style of the answers shown.</param>
    /// <param name="defaultStyle">The style of the default shown.</param>
    /// <remarks>Only after <see cref="CanAsk"/>: a caller that cannot ask takes its own default and says so, as <see cref="Confirm(ConfirmationPrompt, string)"/> does.</remarks>
    public static string Choose(string question, IReadOnlyList<string> answers, string defaultAnswer, Style? choicesStyle = null, Style? defaultStyle = null)
    {
        if (!OnStandardInput)
            return AskOnTty(question, answers, defaultAnswer, choicesStyle, defaultStyle);
        var prompt = new TextPrompt<string>(question, StringComparer.OrdinalIgnoreCase)
        {
            ChoicesStyle = choicesStyle,
            DefaultValueStyle = defaultStyle,
        };
        prompt.AddChoices(answers);
        prompt.DefaultValue(defaultAnswer);
        var typed = AnsiConsole.Prompt(prompt);
        return answers.First(a => string.Equals(a, typed, StringComparison.OrdinalIgnoreCase));
    }

    // Whether the person answers on standard input, where Spectre reads, rather than on the terminal opened for it.
    private static bool OnStandardInput => Assumed.Value || !Console.IsInputRedirected;

    // Asks on the terminal opened directly, in Spectre's words and layout, reading a whole line: the terminal echoes what is
    // typed and lets it be corrected, as it does for ssh's and sudo's questions. A terminal that closes takes the default.
    private static string AskOnTty(string question, IReadOnlyList<string> answers, string defaultAnswer, Style? choicesStyle, Style? defaultStyle)
    {
        var line = $"{question} {Styled(choicesStyle ?? new Style(Color.Blue), $"[{string.Join('/', answers)}]")} {Styled(defaultStyle ?? new Style(Color.Green), $"({defaultAnswer})")}: ";
        while (true)
        {
            AnsiConsole.Markup(line);
            var typed = Tty.Value!.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(typed))
            {
                if (typed is null)
                    AnsiConsole.WriteLine();
                return defaultAnswer;
            }

            if (answers.FirstOrDefault(a => string.Equals(a, typed, StringComparison.OrdinalIgnoreCase)) is { } answer)
                return answer;
            AnsiConsole.MarkupLine("[red]Please select one of the available options[/]");
        }
    }

    private static string Styled(Style style, string text) => $"[{style.ToMarkup()}]{Markup.Escape(text)}[/]";

    private static TextReader? OpenTty()
    {
        try
        {
            return new StreamReader(new FileStream(OperatingSystem.IsWindows() ? "CONIN$" : "/dev/tty", FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1));
        }
        // No controlling terminal (a CI runner, cron, a service), or a system that does not open its console this way.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Reads what says never to ask, from <paramref name="args"/> and the environment, and returns <paramref name="args"/> without <see cref="NoInputOption"/>.</summary>
    /// <remarks>
    /// <c>Program</c> calls it first, once. The option is global, valid before or after any command, so it is taken off
    /// here rather than declared on every command's settings, where Spectre and <c>OptionGuard</c> would refuse it.
    /// </remarks>
    public static string[] Configure(string[] args)
    {
        NoInput = From(args.Contains(NoInputOption), Environment.GetEnvironmentVariable("CI"), Environment.GetEnvironmentVariable(NoInputVariable),
            Environment.GetEnvironmentVariable(AuthConstants.TokenEnvVar));
        return WithoutNoInputOption(args);
    }

    /// <summary><paramref name="args"/> without <see cref="NoInputOption"/>, wherever it was.</summary>
    internal static string[] WithoutNoInputOption(string[] args) => [.. args.Where(a => a != NoInputOption)];

    /// <summary>What says never to ask: the option first, then <c>CI</c>, then <see cref="NoInputVariable"/>, then an access token in <c>PROTOSTAR_TOKEN</c>; <c>null</c> for none.</summary>
    /// <remarks>
    /// <c>CI</c> is <c>true</c> on GitHub Actions, GitLab, CircleCI and most others; <c>1</c> is taken too, as some set it. A blank
    /// token is not set, as <see cref="EnvironmentToken"/> has it.
    /// </remarks>
    internal static NoInputSource? From(bool option, string? ci, string? variable, string? token = null) =>
        option ? NoInputSource.Option
        : IsOn(ci) ? NoInputSource.Ci
        : IsOn(variable) ? NoInputSource.Variable
        : !string.IsNullOrWhiteSpace(token) ? NoInputSource.Token
        : null;

    /// <summary>The line <see cref="Confirm(string, bool)"/> prints when it cannot ask.</summary>
    internal static string TookDefault(string question, bool answer, NoInputSource? source) =>
        $"{question} {(answer ? "Yes" : "No")}: the default, as {Markup.Escape(Why(source))}.";

    internal static string Why(NoInputSource? source) => source switch
    {
        NoInputSource.Option => $"{NoInputOption} was given",
        NoInputSource.Ci => "CI is set",
        NoInputSource.Variable => $"{NoInputVariable} is set",
        NoInputSource.Token => $"{AuthConstants.TokenEnvVar} is set",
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

    /// <summary>An access token in <c>PROTOSTAR_TOKEN</c>, as a container or a CI job is signed in (cli#346).</summary>
    Token,
}
