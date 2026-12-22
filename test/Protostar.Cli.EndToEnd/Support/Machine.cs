using System.Collections;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CliWrap;
using CliWrap.Buffered;

namespace Protostar.Cli.EndToEnd.Support;

/// <summary>One scenario's machine: a temp home, config folder and harness, and the built CLI run in them.</summary>
/// <remarks>
/// Every run gets a temp <c>HOME</c>, <c>PROTOSTAR_CONFIG_DIR</c> and <c>PROTOSTAR_HARNESS_ROOT</c> (also passed as
/// <c>--harness-home</c> where a command takes it), the stack's registry, and the collector only when the scenario
/// says telemetry is on. Every <c>OTEL_*</c>, <c>PROTOSTAR_*</c> and trace variable the test runner inherited is removed,
/// so a run never sends telemetry to a collector the developer configured or uses their sign-in. One instance per
/// scenario (Reqnroll resolves and disposes it).
/// </remarks>
public sealed class Machine : IDisposable
{
    private static readonly Lazy<string> LazyBinary = new(ResolveBinary);

    private static readonly TimeSpan RunLimit = TimeSpan.FromMinutes(2);

    /// <summary>How long sign-in may take before the scenario fails: the CLI waits on a loopback callback that a broken sign-in never sends.</summary>
    private static readonly TimeSpan SignInLimit = TimeSpan.FromSeconds(60);

    public Machine()
    {
        Root = Path.Combine(Path.GetTempPath(), "protostar-e2e", Guid.NewGuid().ToString("n"));
        Home = Path.Combine(Root, "home");
        ConfigDir = Path.Combine(Root, "config");
        Harness = Path.Combine(Home, ".claude");
        Directory.CreateDirectory(Harness);
        Directory.CreateDirectory(ConfigDir);
    }

    /// <summary>The folder that holds everything this machine has; its path must never reach a CLI attribute.</summary>
    public string Root { get; }

    public string Home { get; }

    public string ConfigDir { get; }

    /// <summary>The harness config folder (a <c>.claude</c>), for <c>--harness-home</c> and <c>PROTOSTAR_HARNESS_ROOT</c>.</summary>
    public string Harness { get; }

    /// <summary>Whether runs export telemetry to the stack's collector; off by default.</summary>
    public bool TelemetryOn { get; set; }

    /// <summary>Every access and refresh token value the sign-in stored.</summary>
    public IReadOnlyList<string> Tokens { get; private set; } = [];

    /// <summary>Runs the CLI with <paramref name="args"/>, and <paramref name="stdin"/> piped in when given.</summary>
    public async Task<CliRun> RunAsync(IEnumerable<string> args, string? stdin = null)
    {
        using var limit = new CancellationTokenSource(RunLimit);
        var command = Command(args);
        if (stdin is not null)
            command = command.WithStandardInputPipe(PipeSource.FromString(stdin));
        var task = command.ExecuteBufferedAsync(limit.Token);
        var pid = task.ProcessId;
        var result = await task;
        return new CliRun(pid, result.ExitCode, result.StandardOutput, result.StandardError);
    }

    /// <summary>Signs in with <c>auth login --provider dev --no-browser</c>, following the printed URL as a browser would.</summary>
    /// <remarks>
    /// As <c>docs/process/working-an-issue.md</c> does with <c>curl -L</c>: the dev provider signs the session in with a
    /// cookie and redirects back to the authorize endpoint, which redirects to the CLI's loopback callback. The whole
    /// sign-in is bounded, so one that never calls back fails the scenario instead of hanging the run.
    /// </remarks>
    public async Task SignInAsync()
    {
        var run = await SignInAsync(user: null, administrator: false);
        if (run.ExitCode != 0)
            throw new InvalidOperationException($"Sign-in failed: {run}");
    }

    /// <summary>
    /// Runs a browser sign-in as the dev user <paramref name="user"/> (<c>null</c> for <c>dev</c>), or with <paramref name="administrator"/>
    /// the administrator's (<c>auth login --admin</c>), and returns the run, whether or not it signed in.
    /// </summary>
    /// <remarks>
    /// A named dev user is signed in through <c>/login/challenge?provider=dev&amp;user=NAME</c>, which comes back to the CLI's authorize
    /// request (registry#215). Each sign-in is a new browser, with no cookie from the last.
    /// </remarks>
    public async Task<CliRun> SignInAsync(string? user, bool administrator)
    {
        using var limit = new CancellationTokenSource(SignInLimit);
        var output = new StringBuilder();
        var authorize = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string[] args = ["auth", "login", "--provider", "dev", "--no-browser", .. administrator ? new[] { "--admin" } : []];
        var signIn = Command(args)
            .WithStandardOutputPipe(PipeTarget.ToDelegate(line =>
            {
                lock (output)
                    output.AppendLine(line);
                if (line.StartsWith("http", StringComparison.Ordinal) && line.Contains("/connect/authorize", StringComparison.Ordinal))
                    authorize.TrySetResult(line.Trim());
            }))
            .WithStandardErrorPipe(PipeTarget.ToDelegate(line =>
            {
                lock (output)
                    output.AppendLine(line);
            }))
            .ExecuteAsync(limit.Token);

        try
        {
            var url = new Uri(await authorize.Task.WaitAsync(limit.Token));
            if (user is not null)
                url = new Uri(url, $"/login/challenge?provider=dev&user={Uri.EscapeDataString(user)}&returnUrl={Uri.EscapeDataString(url.PathAndQuery)}");
            using var browser = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = true });
            using var page = await browser.GetAsync(url, limit.Token);
            var exit = await signIn;
            if (exit.ExitCode == 0)
                Tokens = StoredTokens();
            lock (output)
                return new CliRun(signIn.ProcessId, exit.ExitCode, output.ToString(), "");
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"Sign-in did not finish within {SignInLimit.TotalSeconds} s.\n{output}");
        }
    }

    /// <summary>Writes a personal skill named <paramref name="name"/> whose body is <paramref name="body"/>.</summary>
    public void WriteSkill(string name, string body)
    {
        var folder = Path.Combine(Harness, "skills", name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SKILL.md"), $"---\nname: {name}\ndescription: A skill the end-to-end test pushes.\n---\n\n{body}\n");
    }

    /// <summary>Writes a Claude Code session transcript of one prompt and one reply, both saying <paramref name="text"/>; returns its path.</summary>
    public string WriteTranscript(Guid sessionId, string text)
    {
        var folder = Path.Combine(Harness, "projects", "-e2e-project");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{sessionId}.jsonl");
        var prompt = new
        {
            type = "user", sessionId, uuid = Guid.NewGuid(), parentUuid = (Guid?)null, timestamp = "2026-12-14T10:00:00.000Z",
            cwd = "/e2e/project", message = new { role = "user", content = $"Tell me about {text}" },
        };
        var reply = new
        {
            type = "assistant", sessionId, uuid = Guid.NewGuid(), parentUuid = prompt.uuid, timestamp = "2026-12-14T10:00:01.000Z",
            cwd = "/e2e/project", message = new { role = "assistant", content = new[] { new { type = "text", text = $"{text} is the answer." } } },
        };
        File.WriteAllText(path, JsonSerializer.Serialize(prompt) + "\n" + JsonSerializer.Serialize(reply) + "\n");
        return path;
    }

    /// <summary>Writes a memory file holding <paramref name="text"/> in the transcript's project.</summary>
    public void WriteMemory(string fileName, string text)
    {
        var folder = Path.Combine(Harness, "projects", "-e2e-project", "memory");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, fileName), $"# Notes\n\n{text}\n");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup; a leaked temp dir must never fail a test.
        }
    }

    private Command Command(IEnumerable<string> args) =>
        CliWrap.Cli.Wrap(LazyBinary.Value)
            .WithArguments(args)
            .WithWorkingDirectory(Home)
            .WithEnvironmentVariables(Environment)
            .WithValidation(CommandResultValidation.None);

    private IReadOnlyDictionary<string, string?> Environment
    {
        get
        {
            var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (DictionaryEntry inherited in System.Environment.GetEnvironmentVariables())
            {
                var name = (string)inherited.Key;
                if (name.StartsWith("OTEL_", StringComparison.Ordinal) || name.StartsWith("PROTOSTAR_", StringComparison.Ordinal)
                    || name is "TRACEPARENT" or "TRACESTATE" or "CLAUDE_CONFIG_DIR")
                    environment[name] = null;
            }

            environment["HOME"] = Home;
            environment["PROTOSTAR_CONFIG_DIR"] = ConfigDir;
            environment["PROTOSTAR_HARNESS_ROOT"] = Harness;
            environment["PROTOSTAR_REGISTRY_URL"] = EndToEndStack.RegistryUrl;
            environment["PROTOSTAR_NO_UPDATE_CHECK"] = "1";
            // A claude that does not exist, so nothing ever runs the developer's real Claude Code.
            environment["PROTOSTAR_CLAUDE"] = Path.Combine(Root, "no-claude-here");
            environment["NO_COLOR"] = "1";
            if (TelemetryOn)
                environment["OTEL_EXPORTER_OTLP_ENDPOINT"] = EndToEndStack.CollectorUrl;
            return environment;
        }
    }

    private IReadOnlyList<string> StoredTokens()
    {
        using var credentials = JsonDocument.Parse(File.ReadAllText(Path.Combine(ConfigDir, "credentials.json")));
        var tokens = new List<string>();
        foreach (var registry in credentials.RootElement.GetProperty("Registries").EnumerateObject())
        {
            foreach (var name in new[] { "AccessToken", "RefreshToken" })
            {
                if (registry.Value.TryGetProperty(name, out var token) && token.GetString() is { Length: > 0 } value)
                    tokens.Add(value);
                // The administrator's sign-in (cli#402), kept beside the everyday one.
                if (registry.Value.TryGetProperty("Administrator", out var admin) && admin.ValueKind == JsonValueKind.Object
                    && admin.TryGetProperty(name, out var adminToken) && adminToken.GetString() is { Length: > 0 } adminValue)
                    tokens.Add(adminValue);
            }
        }

        return tokens.Count > 0 ? tokens : throw new InvalidOperationException("Sign-in stored no token.");
    }

    /// <summary>The CLI under test: <c>PROTOSTAR_BIN</c>, else the apphost this test project's build made, of its own configuration.</summary>
    private static string ResolveBinary()
    {
        var fromEnvironment = System.Environment.GetEnvironmentVariable("PROTOSTAR_BIN");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && File.Exists(fromEnvironment))
            return fromEnvironment;

        var configuration = typeof(Machine).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "protostar.sln")))
            dir = dir.Parent;
        if (dir is null)
            throw new DirectoryNotFoundException("Could not locate the repo root (protostar.sln) from the test output directory.");

        var binary = Path.Combine(dir.FullName, "src", "Protostar.Cli", "bin", configuration, "net10.0", "protostar");
        return File.Exists(binary)
            ? binary
            : throw new FileNotFoundException($"The CLI was not built at '{binary}'. Build this project, or set PROTOSTAR_BIN.");
    }
}

/// <summary>One finished run of the CLI: its process id, exit code and output.</summary>
public sealed record CliRun(int Pid, int ExitCode, string Output, string Error)
{
    public override string ToString() => $"pid {Pid}, exit {ExitCode}\n{Output}\n{Error}";
}
