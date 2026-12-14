using CliWrap;
using CliWrap.Buffered;

namespace Protostar.Cli.Acceptance.Support;

/// <summary>
/// Locates the built protostar binary and runs it as a child process, the way a user would.
/// Output capture is buffered; stdout/stderr and the exit code are returned for assertions.
/// </summary>
public static class CliRunner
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

    /// <summary>Whether the scenario's runs have <c>NO_COLOR</c> set; unset by default, whatever the developer's shell has.</summary>
    public static readonly AsyncLocal<bool> NoColor = new();

    /// <summary>
    /// The telemetry variables for the scenario's runs (<c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, <c>TRACEPARENT</c> and the like). Unset by
    /// default, whatever the developer's shell has, so a run never sends telemetry to a collector the developer configured.
    /// </summary>
    public static readonly AsyncLocal<IReadOnlyDictionary<string, string>?> Telemetry = new();

    /// <summary>The scenario's telemetry variables, every one of them: a value, or <c>null</c> to remove what the test runner inherited.</summary>
    public static IReadOnlyDictionary<string, string?> TelemetryEnvironment() =>
        TelemetryVariables.ToDictionary(v => v, v => Telemetry.Value?.GetValueOrDefault(v));

    private static readonly string[] TelemetryVariables =
        ["OTEL_EXPORTER_OTLP_ENDPOINT", "OTEL_EXPORTER_OTLP_PROTOCOL", "OTEL_EXPORTER_OTLP_HEADERS", "OTEL_EXPORTER_OTLP_TIMEOUT", "OTEL_SDK_DISABLED", "TRACEPARENT", "TRACESTATE"];

    /// <summary>Absolute path to the protostar binary under test.</summary>
    public static string BinaryPath => LazyBinary.Value;

    public static Task<BufferedCommandResult> RunAsync(IEnumerable<string> args) =>
        RunBinaryAsync(BinaryPath, args);

    /// <summary>Runs the binary with <paramref name="stdin"/> piped in and then closed.</summary>
    public static async Task<BufferedCommandResult> RunAsync(IEnumerable<string> args, string stdin) =>
        await CliWrap.Cli.Wrap(BinaryPath)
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
        return await CliWrap.Cli.Wrap(binaryPath)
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
        .Set(TelemetryVariables.ToDictionary(v => v, v => Telemetry.Value?.GetValueOrDefault(v)));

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
