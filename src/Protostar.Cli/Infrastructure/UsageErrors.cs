using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Rendering;

namespace Protostar.Cli.Infrastructure;

/// <summary>Prints a refused command line, a registry too old to use, or an exception no command handled, on standard error, and picks the exit code.</summary>
/// <remarks>
/// <para>
/// Every way a command line is refused ends here: Spectre's own parse and validation errors (an unknown command, a missing
/// argument, <c>--channel other</c>), <see cref="OptionGuard"/>'s refusals, and the checks <c>Program.cs</c> makes before
/// Spectre parses. The text for people goes to standard error, never standard output, so <c>| jq</c> never reads prose.
/// With <c>--json</c> anywhere on the line the message is the error object every <c>--json</c> command writes, with the
/// code <see cref="Code"/>, on standard output once the run ends (<see cref="EndJsonOutput"/>), and standard error is empty. The exit code is <see cref="ExitCode"/>, the usual one for a usage error.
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
                // Spectre's rendering quotes the command line, which would repeat a header value or token typed on it.
                return HoldsSecret(args) ? Refuse(args, Redact(app.Message, args)) : Refuse(args, app.Message, app.Pretty);
            case RefusedOptionException refused:
                return Refuse(args, HoldsSecret(args) ? Redact(refused.Message, args) : refused.Message);
            case OperationCanceledException:
                return 130;
            case RegistryRefusedException refusedRegistry:
                // Not a usage error and not a bug: the registry is older than this protostar uses (cli#372), or on another API
                // major (cli#394). Exit 1, as any failure.
                if (WantsJson(args))
                    return SessionsJson.Error(refusedRegistry.Code, refusedRegistry.Message, FailedExitCode);
                // It ends with a command or an address to copy, so it is one line for the terminal to wrap.
                var console = StandardError();
                console.Profile.Width = Math.Max(console.Profile.Width, refusedRegistry.Message.Length + 20);
                console.MarkupLine($"[{Theme.Fail}]Error:[/] {Markup.Escape(refusedRegistry.Message)}");
                return FailedExitCode;
        }

        // A bug, or something no command expected. Exit 1 like any other failure, and say what it was on standard error.
        if (WantsJson(args))
            return SessionsJson.Error(FailedCode, exception.Message, FailedExitCode);
        StandardError().MarkupLine($"[{Theme.Fail}]Error:[/] {Markup.Escape(exception.Message)}");
        return FailedExitCode;
    }

    /// <summary>With <c>--json</c> on the command line, puts the run's error object on standard output when nothing else went there.</summary>
    /// <remarks>Called once, after the command or the refusal, so a refused command line is one JSON value on standard output too. See <see cref="SessionsJson.EndOutput"/>.</remarks>
    public static void EndJsonOutput(IReadOnlyList<string> args)
    {
        if (WantsJson(args))
            SessionsJson.EndOutput();
    }

    /// <summary>Whether the command line asks for JSON: <c>--json</c> anywhere, wherever it was meant to go.</summary>
    internal static bool WantsJson(IReadOnlyList<string> args) =>
        args.Any(a => a == "--json" || a.StartsWith("--json=", StringComparison.Ordinal));

    /// <summary>Whether the command line holds an option whose value is a secret: <c>--header</c> (a collector's key) or <c>--token</c>.</summary>
    internal static bool HoldsSecret(IReadOnlyList<string> args) =>
        args.Any(a => a is "--header" or "--token" || a.StartsWith("--header=", StringComparison.Ordinal) || a.StartsWith("--token=", StringComparison.Ordinal));

    /// <summary><paramref name="message"/> with every secret value from <paramref name="args"/> written <c>…</c>.</summary>
    /// <remarks>The words after <c>--header</c> or <c>--token</c>, and after <c>=</c> in <c>--header=</c>; Spectre's message can quote the word it refused.</remarks>
    internal static string Redact(string message, IReadOnlyList<string> args)
    {
        var secrets = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            // Every word up to the next option: `--header NAME VALUE` puts the value in a word of its own.
            if (args[i] is "--header" or "--token")
                for (var j = i + 1; j < args.Count && !args[j].StartsWith("--", StringComparison.Ordinal); j++)
                    secrets.Add(args[j]);
            else if (args[i].StartsWith("--header=", StringComparison.Ordinal) || args[i].StartsWith("--token=", StringComparison.Ordinal))
                secrets.Add(args[i][(args[i].IndexOf('=', StringComparison.Ordinal) + 1)..]);
        }

        // A header is NAME=VALUE: its value alone is the secret, and may also appear on its own.
        foreach (var secret in secrets.ToList())
            if (secret.IndexOf('=', StringComparison.Ordinal) is var equals and > 0)
                secrets.Add(secret[(equals + 1)..]);

        foreach (var secret in secrets.Where(s => s.Length > 0).OrderByDescending(s => s.Length))
            message = message.Replace(secret, "…", StringComparison.Ordinal);
        return message;
    }

    private static int ExitCodeFor(IReadOnlyList<string> args) =>
        args.Count > 0 && string.Equals(args[0], "capture", StringComparison.OrdinalIgnoreCase) ? 1 : ExitCode;

    private static IAnsiConsole StandardError() => AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });
}
