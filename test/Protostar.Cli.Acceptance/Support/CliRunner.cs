using System.Text;
using CliWrap;
using CliWrap.Buffered;

namespace Protostar.Cli.Acceptance.Support;

/// <summary>
/// Locates the built protostar binary and runs it as a child process, the way a user would.
/// Output capture is buffered; stdout/stderr and the exit code are returned for assertions.
/// </summary>
public static partial class CliRunner
{
    private static readonly Lazy<string> LazyBinary = new(ResolveBinary);

    // Redirect protostar's config dir at a throwaway temp folder so acceptance runs never read or
    // write the real ~/.protostar (credentials, etc.).
    private static readonly Lazy<string> LazyConfigDir = new(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "protostar-accept-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    });

    /// <summary>The throwaway <c>PROTOSTAR_CONFIG_DIR</c> every run shares, where credentials are stored.</summary>
    public static string ConfigDir => LazyConfigDir.Value;

    /// <summary>What <c>PROTOSTAR_TOKEN</c> is for the scenario's runs; unset by default, whatever the developer's shell has.</summary>
    public static readonly AsyncLocal<string?> AccessToken = new();

    /// <summary>What <c>PROTOSTAR_CONFIG_DIR</c> is for the scenario's runs, instead of <see cref="ConfigDir"/>; <c>null</c> by default.</summary>
    public static readonly AsyncLocal<string?> ConfigDirOverride = new();

    /// <summary>The folder the scenario's runs start in; <c>null</c> for the test run's own.</summary>
    public static readonly AsyncLocal<string?> WorkingDirectory = new();

    /// <summary>Whether the scenario's runs have <c>NO_COLOR</c> set; unset by default, whatever the developer's shell has.</summary>
    public static readonly AsyncLocal<bool> NoColor = new();

    /// <summary>
    /// The variables that tell protostar never to ask (<c>CI</c>, <c>PROTOSTAR_NO_INPUT</c>) for the scenario's runs. Unset by default,
    /// whatever the runner has: CI services set <c>CI=true</c>, which would change what every scenario prints.
    /// </summary>
    public static readonly AsyncLocal<IReadOnlyDictionary<string, string>?> NoInput = new();

    private static readonly string[] NoInputVariables = ["CI", "PROTOSTAR_NO_INPUT"];

    // The variables Spectre.Console's profile enrichers read to decide that a CI service, with nobody to answer, runs the console.
    private static readonly string[] CiServiceVariables =
        ["GITHUB_ACTIONS", "TF_BUILD", "GITLAB_CI", "JENKINS_URL", "TRAVIS", "APPVEYOR", "BITBUCKET_COMMIT", "TEAMCITY_VERSION", "CONTINUOUS_INTEGRATION"];

    /// <summary>
    /// The telemetry variables for the scenario's runs (<c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, <c>TRACEPARENT</c> and the like). Unset by
    /// default, whatever the developer's shell has, so a run never sends telemetry to a collector the developer configured.
    /// </summary>
    public static readonly AsyncLocal<IReadOnlyDictionary<string, string>?> Telemetry = new();

    /// <summary>The scenario's telemetry variables, every one of them: a value, or <c>null</c> to remove what the test runner inherited.</summary>
    public static IReadOnlyDictionary<string, string?> TelemetryEnvironment() =>
        TelemetryVariables.ToDictionary(v => v, v => Telemetry.Value?.GetValueOrDefault(v));

    private static readonly string[] TelemetryVariables =
        ["OTEL_EXPORTER_OTLP_ENDPOINT", "OTEL_EXPORTER_OTLP_PROTOCOL", "OTEL_EXPORTER_OTLP_HEADERS", "OTEL_EXPORTER_OTLP_TIMEOUT", "OTEL_SDK_DISABLED", "TRACEPARENT", "TRACESTATE",
         "OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY"];

    /// <summary>Absolute path to the protostar binary under test.</summary>
    public static string BinaryPath => LazyBinary.Value;

    public static Task<BufferedCommandResult> RunAsync(IEnumerable<string> args) =>
        RunBinaryAsync(BinaryPath, args);

    /// <summary>Runs the binary with <paramref name="stdin"/> piped in and then closed.</summary>
    public static async Task<BufferedCommandResult> RunAsync(IEnumerable<string> args, string stdin) =>
        await InFolder(CliWrap.Cli.Wrap(BinaryPath))
            .WithArguments(args)
            .WithEnvironmentVariables(Isolated)
            .WithStandardInputPipe(PipeSource.FromString(stdin))
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync();

    /// <summary>
    /// Runs an arbitrary protostar binary (e.g. one a prior step installed into a sandbox) as a
    /// child process. Used to exercise self-uninstall, where the running binary must be the one
    /// being removed.
    /// </summary>
    public static async Task<BufferedCommandResult> RunBinaryAsync(string binaryPath, IEnumerable<string> args)
    {
        return await InFolder(CliWrap.Cli.Wrap(binaryPath))
            .WithArguments(args)
            .WithEnvironmentVariables(Isolated)
            // Non-zero exits are expected in some scenarios; assert on them rather than throwing.
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync();
    }

    /// <summary>
    /// Runs the binary with a standard input that is never written to and never closed, as a harness that holds the
    /// hook's stdin open would, and says how long it ran.
    /// </summary>
    /// <param name="killAfter">How long to wait before killing it, so a hang fails the scenario instead of the run.</param>
    public static async Task<(BufferedCommandResult Result, TimeSpan Elapsed)> RunWithOpenStdinAsync(IEnumerable<string> args, TimeSpan killAfter)
    {
        using var kill = new CancellationTokenSource(killAfter);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var result = await CliWrap.Cli.Wrap(BinaryPath)
            .WithArguments(args)
            .WithEnvironmentVariables(Isolated)
            // CliWrap stops feeding stdin once the process exits, which cancels this.
            .WithStandardInputPipe(PipeSource.Create(async (_, cancellationToken) => await Task.Delay(Timeout.Infinite, cancellationToken)))
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(kill.Token);
        return (result, started.Elapsed);
    }

    /// <summary>
    /// Runs the binary on a pseudo-terminal, as a container started with <c>docker -t</c> does, with <paramref name="typed"/> typed
    /// into it once a question is on the terminal and the terminal then held open, and says how long it ran. Linux only:
    /// <c>script</c> from util-linux makes the terminal.
    /// </summary>
    /// <param name="killAfter">How long to wait before killing it, so a run that waits for an answer fails the scenario instead of the run.</param>
    /// <param name="piped">Text piped into protostar's standard input, as <c>echo $TOKEN | protostar</c> does, so only its output is the terminal; <c>null</c> for none.</param>
    /// <remarks>
    /// What is typed waits for a question's answers (<c>[y/n]</c>, <c>[y/s/n]</c>) or a hidden prompt to be on the terminal, not for a time: typed
    /// earlier, the terminal echoes it before the question, and on a slow runner a fixed delay is too early (cli#346). A
    /// question that never comes leaves it untyped, and the scenario's assertions say so.
    /// </remarks>
    public static async Task<(BufferedCommandResult Result, TimeSpan Elapsed)> RunOnTerminalAsync(IEnumerable<string> args, string typed, TimeSpan killAfter, string? piped = null)
    {
        var line = string.Join(' ', args.Prepend(BinaryPath).Select(Quoted));
        if (piped is not null)
            line = $"printf '%s\\n' {Quoted(piped)} | {line}";
        using var kill = new CancellationTokenSource(killAfter);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var output = new StringBuilder();
        var error = new StringBuilder();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string Snapshot()
        {
            lock (output)
                return output.ToString();
        }

        var result = await InFolder(CliWrap.Cli.Wrap("script"))
            .WithArguments(["--quiet", "--return", "--command", line, "/dev/null"])
            // A person's terminal, not a CI service's: Spectre takes GITHUB_ACTIONS (and other services' variables) to mean nobody can answer.
            .WithEnvironmentVariables(env =>
            {
                Isolated(env);
                env.Set(CiServiceVariables.ToDictionary(v => v, string? (_) => null));
            })
            .WithStandardInputPipe(PipeSource.Create(async (stdin, cancellationToken) =>
            {
                if (typed.Length > 0)
                {
                    await asked.Task.WaitAsync(cancellationToken);
                    // A hidden prompt is drawn just before the read that turns the terminal's echo off, and text typed in between is
                    // echoed: a person reads the prompt before typing, so a moment's pause stands in for that.
                    if (HiddenPrompt().IsMatch(Snapshot()))
                        await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
                    await stdin.WriteAsync(Encoding.UTF8.GetBytes(typed), cancellationToken);
                    await stdin.FlushAsync(cancellationToken);
                }

                await Task.Delay(Timeout.Infinite, cancellationToken);
            }))
            // Read as it comes, not by lines: a question has no line end until it is answered.
            .WithStandardOutputPipe(PipeTarget.Create(async (stream, cancellationToken) =>
            {
                var decoder = Encoding.UTF8.GetDecoder();
                var bytes = new byte[4096];
                var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
                int read;
                while ((read = await stream.ReadAsync(bytes, cancellationToken)) > 0)
                {
                    var count = decoder.GetChars(bytes, 0, read, chars, 0);
                    lock (output)
                    {
                        output.Append(chars, 0, count);
                        if (Answers().IsMatch(output.ToString()))
                            asked.TrySetResult();
                    }
                }
            }))
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(error))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(kill.Token);
        string text;
        lock (output)
            text = output.ToString();
        return (new BufferedCommandResult(result.ExitCode, result.StartTime, result.ExitTime, text, error.ToString()), started.Elapsed);
    }

    // A prompt for a value typed without echo, such as --token-stdin's on a terminal.
    [System.Text.RegularExpressions.GeneratedRegex(@"\(hidden\):")]
    private static partial System.Text.RegularExpressions.Regex HiddenPrompt();

    // The answers a question shows, escape codes and all in between: "[y/n]", "[y/s/n]"; or a prompt for a hidden value.
    [System.Text.RegularExpressions.GeneratedRegex(@"\[y/(?:\x1B\[[0-9;]*m)?[a-z/]*n\]|\(hidden\):")]
    private static partial System.Text.RegularExpressions.Regex Answers();

    private static string Quoted(string word) => "'" + word.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static CliWrap.Command InFolder(CliWrap.Command command) =>
        WorkingDirectory.Value is { } folder ? command.WithWorkingDirectory(folder) : command;

    /// <summary>
    /// Runs a whole command line through the platform shell, the way a harness runs an installed hook: the line is
    /// handed over exactly as written, quoting included, with <paramref name="stdin"/> piped in.
    /// </summary>
    public static async Task<BufferedCommandResult> RunShellAsync(string commandLine, string stdin, string harnessRoot)
    {
        var shell = OperatingSystem.IsWindows()
            ? CliWrap.Cli.Wrap("cmd.exe").WithArguments($"/d /s /c \"{commandLine}\"")
            : CliWrap.Cli.Wrap("/bin/sh").WithArguments(["-c", commandLine]);

        return await shell
            .WithEnvironmentVariables(env => env
                .Set("PROTOSTAR_CONFIG_DIR", LazyConfigDir.Value)
                .Set("PROTOSTAR_TOKEN", AccessToken.Value)
                .Set("PROTOSTAR_HARNESS_ROOT", harnessRoot)
                .Set(TelemetryVariables.ToDictionary(v => v, v => Telemetry.Value?.GetValueOrDefault(v)))
                .Build())
            .WithStandardInputPipe(PipeSource.FromString(stdin))
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync();
    }

    // The config dir as above, and a `claude` that does not exist, so `setup` never runs the developer's real Claude Code
    // (which would register the MCP server in their own ~/.claude.json) and prints the command instead.
    private static void Isolated(CliWrap.Builders.EnvironmentVariablesBuilder env) => env
        .Set("PROTOSTAR_CONFIG_DIR", ConfigDirOverride.Value ?? LazyConfigDir.Value)
        .Set("PROTOSTAR_TOKEN", AccessToken.Value)
        .Set("NO_COLOR", NoColor.Value ? "1" : null)
        .Set("PROTOSTAR_CLAUDE", Path.Combine(LazyConfigDir.Value, "no-claude-here"))
        .Set(TelemetryVariables.ToDictionary(v => v, v => Telemetry.Value?.GetValueOrDefault(v)))
        .Set(NoInputVariables.ToDictionary(v => v, v => NoInput.Value?.GetValueOrDefault(v)));

    private static string ResolveBinary()
    {
        // CI publishes a self-contained binary and points us at it.
        var fromEnv = Environment.GetEnvironmentVariable("PROTOSTAR_BIN");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv))
            return fromEnv;

        // Local/dev: the ProjectReference builds the CLI; find its apphost under src/Protostar.Cli/bin.
        var repoRoot = FindRepoRoot();
        var exeName = OperatingSystem.IsWindows() ? "protostar.exe" : "protostar";
        var binDir = Path.Combine(repoRoot, "src", "Protostar.Cli", "bin");
        if (!Directory.Exists(binDir))
            throw new FileNotFoundException(
                $"protostar build output not found under '{binDir}'. Build the solution first, or set PROTOSTAR_BIN.");

        var match = Directory.EnumerateFiles(binDir, exeName, SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        return match ?? throw new FileNotFoundException(
            $"Could not find '{exeName}' under '{binDir}'. Build the solution first, or set PROTOSTAR_BIN.");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "protostar.sln")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new DirectoryNotFoundException(
            "Could not locate the repo root (protostar.sln) from the test output directory.");
    }
}
