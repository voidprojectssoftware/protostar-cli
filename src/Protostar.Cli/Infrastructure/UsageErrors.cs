using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Rendering;

namespace Protostar.Cli.Infrastructure;

/// <summary>Prints a refused command line, or an exception no command handled, on standard error, and picks the exit code.</summary>
/// <remarks>
/// <para>
/// Every way a command line is refused ends here: Spectre's own parse and validation errors (an unknown command, a missing
/// argument, <c>--channel other</c>), <see cref="OptionGuard"/>'s refusals, and the checks <c>Program.cs</c> makes before
/// Spectre parses. They go to standard error, never standard output, so <c>| jq</c> sees nothing rather than text; with
/// <c>--json</c> anywhere on the line the message is the error object every <c>--json</c> command writes, with the code
/// <see cref="Code"/>. The exit code is <see cref="ExitCode"/>, the usual one for a usage error.
/// </para>
/// <para>
/// The one exception is <c>capture</c>, which only the harness's hooks run. Claude Code reads a hook's exit code 2 as
/// "block": a Stop hook that exited 2 would keep the session from ending. A capture command line can only be refused
/// when the hook in settings.json and the binary disagree (a downgrade, say), and that must never stop the harness, so
/// it exits 1, which Claude Code shows and moves past.
/// </para>
/// </remarks>
internal static class UsageErrors
{
    /// <summary>The exit code of a refused command line.</summary>
    public const int ExitCode = 2;

    /// <summary>The <c>--json</c> error code of a refused command line.</summary>
    public const string Code = "invalid_usage";

    /// <summary>The exit code and <c>--json</c> error code of an exception no command handled.</summary>
    private const int FailedExitCode = 1;
    private const string FailedCode = "failed";

    /// <summary>Prints the refusal <paramref name="message"/> for <paramref name="args"/> and returns the exit code.</summary>
    /// <param name="pretty">Spectre's rendering of the refusal, which points at the word refused; <c>null</c> prints <paramref name="message"/>.</param>
    public static int Refuse(IReadOnlyList<string> args, string message, IRenderable? pretty = null)
    {
        if (WantsJson(args))
            return SessionsJson.Error(Code, message, ExitCodeFor(args));

        var console = StandardError();
        if (pretty is not null)
            console.Write(pretty);
        else
            console.MarkupLine($"[{Theme.Fail}]Error:[/] {Markup.Escape(message)}");
        return ExitCodeFor(args);
    }

    /// <summary>The handler for <c>SetExceptionHandler</c>: a refused command line, or an exception a command let escape.</summary>
    public static int Handle(Exception exception, IReadOnlyList<string> args)
    {
        switch (exception)
        {
            case CommandAppException app:
                return Refuse(args, app.Message, app.Pretty);
            case RefusedOptionException refused:
                return Refuse(args, refused.Message);
            case OperationCanceledException:
                return 130;
        }

        // A bug, or something no command expected. Exit 1 like any other failure, and say what it was on standard error.
        if (WantsJson(args))
            return SessionsJson.Error(FailedCode, exception.Message, FailedExitCode);
        StandardError().MarkupLine($"[{Theme.Fail}]Error:[/] {Markup.Escape(exception.Message)}");
        return FailedExitCode;
    }

    /// <summary>Whether the command line asks for JSON: <c>--json</c> anywhere, wherever it was meant to go.</summary>
    internal static bool WantsJson(IReadOnlyList<string> args) =>
        args.Any(a => a == "--json" || a.StartsWith("--json=", StringComparison.Ordinal));

    private static int ExitCodeFor(IReadOnlyList<string> args) =>
        args.Count > 0 && string.Equals(args[0], "capture", StringComparison.OrdinalIgnoreCase) ? 1 : ExitCode;

    private static IAnsiConsole StandardError() => AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
}
