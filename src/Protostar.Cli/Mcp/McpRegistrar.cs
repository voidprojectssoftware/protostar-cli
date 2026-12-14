using System.Diagnostics;
using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Mcp;

/// <summary>How registering the MCP server with Claude Code ended.</summary>
internal enum McpRegistrationOutcome
{
    /// <summary><c>claude mcp add</c> registered it.</summary>
    Registered,

    /// <summary>A server named <c>protostar</c> was already registered; it was left exactly as it was.</summary>
    AlreadyRegistered,

    /// <summary>No <c>claude</c> command was found; <see cref="McpRegistrationResult.Command"/> is for the user to run.</summary>
    NoClaudeCommand,

    /// <summary><c>claude</c> ran and failed; <see cref="McpRegistrationResult.Detail"/> says what it printed.</summary>
    Failed,
}

/// <summary>The result of registering the MCP server.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Command">The command that registers it, as run or as the user should run it.</param>
/// <param name="Detail">What <c>claude</c> printed when it failed; <c>null</c> otherwise.</param>
internal sealed record McpRegistrationResult(McpRegistrationOutcome Outcome, string Command, string? Detail = null);

/// <summary>Registers <c>protostar mcp</c> with Claude Code at user scope, once.</summary>
/// <remarks>
/// <para>
/// Registration goes through Claude Code's own <c>claude mcp add</c>, never by editing <c>~/.claude.json</c>: that file is
/// large and a running Claude Code writes it too, so a second writer risks losing either side's change. Without a
/// <c>claude</c> command the registration command is handed back for the user to run.
/// </para>
/// <para>
/// A server already named <c>protostar</c> (found by <c>claude mcp get</c>, in any scope) is never changed, so a
/// registration someone customised stays theirs.
/// </para>
/// </remarks>
internal interface IMcpRegistrar
{
    /// <summary>Registers the server unless one named <c>protostar</c> already is.</summary>
    /// <param name="harnessHome">The <c>--harness-home</c> option: when set, <c>claude</c> runs with it as <c>CLAUDE_CONFIG_DIR</c>, so the registration lands with that harness root.</param>
    McpRegistrationResult Register(string? harnessHome);
}

/// <summary>Finds and runs the <c>claude</c> command.</summary>
/// <remarks>An interface so <see cref="McpRegistrar"/> is tested without starting a real Claude Code.</remarks>
internal interface IClaudeCommand
{
    /// <summary>The <c>claude</c> executable: <c>$PROTOSTAR_CLAUDE</c> when set, else the first on PATH; <c>null</c> when there is none.</summary>
    /// <remarks>Only looks, never runs it: <c>ClaudeCodeHarness</c> takes a command found here as a sign that Claude Code is installed.</remarks>
    string? Find();

    /// <summary>Runs it with <paramref name="arguments"/> and returns its exit code and combined output.</summary>
    /// <param name="configDir">Set as <c>CLAUDE_CONFIG_DIR</c> for the child when not <c>null</c>.</param>
    /// <param name="workingDirectory">The folder it runs in, which a local-scope <c>claude mcp</c> command acts on; <c>null</c> for this process's.</param>
    /// <param name="input">Written to its standard input, then closed; <c>null</c> for none. How a secret reaches it without appearing in the process list.</param>
    /// <remarks>
    /// It runs without the variables that mark a Claude Code session, as when the person runs it in their own terminal. Claude
    /// Code refuses <c>claude mcp add-json NAME -</c> (JSON on standard input) inside a session, and protostar may well be run by
    /// an agent in one.
    /// </remarks>
    (int ExitCode, string Output) Run(string executable, IReadOnlyList<string> arguments, string? configDir, string? workingDirectory = null, string? input = null);
}

/// <summary>Production <see cref="IMcpRegistrar"/>.</summary>
internal sealed class McpRegistrar : IMcpRegistrar
{
    /// <summary>The name the server is registered under.</summary>
    public const string ServerName = "protostar";

    private readonly IClaudeCommand _claude;
    private readonly Func<string?> _selfPath;

    public McpRegistrar(IClaudeCommand claude)
        : this(claude, () => Environment.ProcessPath)
    {
    }

    internal McpRegistrar(IClaudeCommand claude, Func<string?> selfPath)
    {
        _claude = claude;
        _selfPath = selfPath;
    }

    /// <inheritdoc />
    public McpRegistrationResult Register(string? harnessHome)
    {
        // The full path, not `protostar`: Claude Code starts the server without the user's shell, so PATH may not name it.
        var self = _selfPath() ?? ServerName;
        var add = new[] { "mcp", "add", "--scope", "user", ServerName, "--", self, "mcp" };
        var configDir = string.IsNullOrWhiteSpace(harnessHome) ? null : harnessHome;
        var line = configDir is null ? (FormattableString)$"claude {add}" : $"CLAUDE_CONFIG_DIR={configDir} claude {add}";
        var command = ShellWord.Line(line) ?? ShellWord.Words(line);

        if (_claude.Find() is not { } claude)
            return new McpRegistrationResult(McpRegistrationOutcome.NoClaudeCommand, command);

        if (_claude.Run(claude, ["mcp", "get", ServerName], configDir).ExitCode == 0)
            return new McpRegistrationResult(McpRegistrationOutcome.AlreadyRegistered, command);

        var (exit, output) = _claude.Run(claude, add, configDir);
        return exit == 0
            ? new McpRegistrationResult(McpRegistrationOutcome.Registered, command)
            : new McpRegistrationResult(McpRegistrationOutcome.Failed, command, output.Trim() is { Length: > 0 } said ? said : $"claude exited with {exit}.");
    }
}

/// <summary>Production <see cref="IClaudeCommand"/>.</summary>
internal sealed class ClaudeCommand : IClaudeCommand
{
    // The variables a Claude Code session sets for the processes it starts. CLAUDE_CODE_CHILD_SESSION is the one 2.1.346
    // checks before refusing JSON on standard input; the others say the same thing and are removed so a later version that
    // checks one of them refuses nothing either.
    private static readonly string[] SessionVariables =
        ["CLAUDECODE", "CLAUDE_CODE_CHILD_SESSION", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_SESSION_ID", "CLAUDE_CODE_SESSION_ATTENDED", "CLAUDE_PID"];

    // `claude mcp get` checks the server it finds, which can take a while; a hung claude must not hang setup.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    public string? Find()
    {
        // An explicit path wins, even a missing one: that is how a test (or a user) says "do not run the claude on PATH".
        if (Environment.GetEnvironmentVariable("PROTOSTAR_CLAUDE") is { Length: > 0 } configured)
            return File.Exists(configured) ? configured : null;

        var names = OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : ["claude"];
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(dir.Trim('"'), name);
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }

    /// <inheritdoc />
    public (int ExitCode, string Output) Run(string executable, IReadOnlyList<string> arguments, string? configDir, string? workingDirectory = null, string? input = null)
    {
        // A .cmd shim (npm's install on Windows) is not an executable; cmd.exe runs it.
        var viaCmd = executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        var start = new ProcessStartInfo(viaCmd ? "cmd.exe" : executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory ?? "",
        };
        if (viaCmd)
        {
            start.ArgumentList.Add("/d");
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add(executable);
        }
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        if (configDir is not null)
            start.Environment["CLAUDE_CONFIG_DIR"] = configDir;
        foreach (var variable in SessionVariables)
            start.Environment.Remove(variable);

        try
        {
            using var process = Process.Start(start)!;
            if (input is not null)
                process.StandardInput.Write(input);
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(Timeout))
            {
                process.Kill(entireProcessTree: true);
                return (-1, $"claude did not finish within {Timeout.TotalSeconds:0} seconds.");
            }
            return (process.ExitCode, stdout.Result + stderr.Result);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
