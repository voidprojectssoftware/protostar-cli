using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Exporter;
using Protostar.Cli.Capture;
using Protostar.Cli.Infrastructure;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>When telemetry is on, where it goes, how long it may hold a process, and what a span is called (ADR 0006).</summary>
/// <remarks>
/// In HookTelemetryTests' collection: a session started here sets the global <see cref="CliActivity.Root"/>, and run beside
/// those tests it replaced the root they were asserting on (#282).
/// </remarks>
[Collection(nameof(HookTelemetryTests))]
public sealed class CliTelemetryTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] set) =>
        name => set.FirstOrDefault(v => v.Name == name).Value;

    private static Func<ConfiguredTelemetry> Saved(string endpoint) => () => new ConfiguredTelemetry(endpoint, new Dictionary<string, string>());

    [Fact]
    public void No_endpoint_anywhere_is_off()
    {
        Assert.Null(CliTelemetry.Choose(Env(), () => ConfiguredTelemetry.None));
    }

    [Fact]
    public void The_variable_turns_it_on()
    {
        var chosen = CliTelemetry.Choose(Env(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4318")), () => ConfiguredTelemetry.None);

        Assert.Equal(new TelemetryEndpoint(new Uri("http://collector:4318"), FromEnvironment: true), chosen);
    }

    [Fact]
    public void The_saved_endpoint_turns_it_on_when_the_variable_is_not_set()
    {
        var chosen = CliTelemetry.Choose(Env(), Saved("https://collector.example/otlp"));

        Assert.Equal(new TelemetryEndpoint(new Uri("https://collector.example/otlp"), FromEnvironment: false), chosen);
    }

    [Fact]
    public void The_variable_wins_over_the_saved_endpoint()
    {
        var chosen = CliTelemetry.Choose(Env(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://a:4318")), Saved("http://b:4318"));

        Assert.Equal(new Uri("http://a:4318"), chosen?.Endpoint);
    }

    [Fact]
    public void The_saved_endpoint_is_not_used_when_the_variable_is_set_but_telemetry_off_is()
    {
        // The file is read whatever the variable says, since `protostar telemetry off` wins over it (cli#267).
        var saved = new ConfiguredTelemetry("http://b:4318", new Dictionary<string, string>());
        Assert.Equal(new Uri("http://a:4318"), CliTelemetry.Choose(Env(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://a:4318")), () => saved)?.Endpoint);
        Assert.Null(CliTelemetry.Choose(Env(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://a:4318")), () => saved with { Off = true }));
    }

    [Fact]
    public void Nothing_is_read_when_the_sdk_is_disabled()
    {
        var read = false;
        CliTelemetry.Choose(Env(("OTEL_SDK_DISABLED", "true")), () =>
        {
            read = true;
            return ConfiguredTelemetry.None;
        });

        Assert.False(read);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("TRUE")]
    [InlineData(" true ")]
    public void Sdk_disabled_turns_it_off_whatever_is_configured(string disabled)
    {
        Assert.Null(CliTelemetry.Choose(Env(("OTEL_SDK_DISABLED", disabled), ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://a:4318")), Saved("http://b:4318")));
    }

    [Fact]
    public void Sdk_disabled_false_leaves_it_on()
    {
        Assert.NotNull(CliTelemetry.Choose(Env(("OTEL_SDK_DISABLED", "false"), ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://a:4318")), () => ConfiguredTelemetry.None));
    }

    [Theory]
    [InlineData("collector:4318")]
    [InlineData("localhost")]
    [InlineData("ftp://collector")]
    [InlineData("file:///tmp/x")]
    [InlineData("/v1/traces")]
    [InlineData("not a url")]
    public void An_invalid_endpoint_turns_nothing_on(string endpoint)
    {
        Assert.Null(CliTelemetry.Choose(Env(("OTEL_EXPORTER_OTLP_ENDPOINT", endpoint)), () => ConfiguredTelemetry.None));
        Assert.Null(CliTelemetry.Choose(Env(), Saved(endpoint)));
    }

    [Fact]
    public void An_invalid_variable_does_not_fall_back_to_the_saved_endpoint()
    {
        Assert.Null(CliTelemetry.Choose(Env(("OTEL_EXPORTER_OTLP_ENDPOINT", "nonsense")), Saved("http://b:4318")));
    }

    [Fact]
    public void The_saved_endpoint_is_telemetry_endpoint_in_config_json()
    {
        var path = Path.Combine(Path.GetTempPath(), "protostar-telemetry-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """{ "registry": "https://r.example", "telemetry": { "endpoint": "http://collector:4318" } }""");
            Assert.Equal("http://collector:4318", CliTelemetry.ConfiguredEndpoint(path));

            File.WriteAllText(path, """{ "registry": "https://r.example" }""");
            Assert.Null(CliTelemetry.ConfiguredEndpoint(path));

            File.WriteAllText(path, """{ "telemetry": "http://collector:4318" """);
            Assert.Null(CliTelemetry.ConfiguredEndpoint(path));

            File.WriteAllText(path, """{ "telemetry": { "endpoint": 4318 } }""");
            Assert.Null(CliTelemetry.ConfiguredEndpoint(path));
        }
        finally
        {
            File.Delete(path);
        }

        Assert.Null(CliTelemetry.ConfiguredEndpoint(path));
    }

    [Theory]
    [InlineData("capture --hook Stop", 300)]
    [InlineData("mcp", 5000)]
    [InlineData("sessions push --session /t.jsonl --throttle 30", 5000)]
    [InlineData("agents push --from-hook --personal-only", 5000)]
    [InlineData("sessions push", 2000)]
    [InlineData("skills push", 2000)]
    [InlineData("", 2000)]
    public void One_deadline_per_process_from_its_command(string commandLine, int milliseconds)
    {
        var args = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), CliTelemetry.Deadline(args, _ => null));
    }

    // cli#282: the standard variable sets the exit deadline of every process but a hook, whose 300 ms is a promise.
    [Theory]
    [InlineData("sessions push", "15000", 15000)]
    [InlineData("mcp", "750", 750)]
    [InlineData("sessions push --session /t.jsonl --throttle 30", " 8000 ", 8000)]
    [InlineData("agents push --from-hook --personal-only", "12000", 12000)]
    [InlineData("capture --hook Stop", "15000", 300)]
    [InlineData("sessions push", "0", 2000)]
    [InlineData("sessions push", "-5", 2000)]
    [InlineData("sessions push", "1.5", 2000)]
    [InlineData("sessions push", "10s", 2000)]
    [InlineData("mcp", "", 5000)]
    [InlineData("mcp", "99999999999", 5000)]
    public void The_otlp_timeout_variable_sets_the_deadline_of_every_process_but_a_hook(string commandLine, string value, int milliseconds)
    {
        var args = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var deadline = CliTelemetry.Deadline(args, name => name == "OTEL_EXPORTER_OTLP_TIMEOUT" ? value : null);

        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), deadline);
    }

    [Fact]
    public void Mcp_has_no_root_span()
    {
        Assert.False(CliTelemetry.HasRoot(["mcp"]));
        Assert.True(CliTelemetry.HasRoot(["skills", "push"]));
        Assert.True(CliTelemetry.HasRoot([]));
    }

    [Theory]
    [InlineData("skills push code-review --registry http://r", "push", "skills push")]
    [InlineData("skill push code-review", "push", "skills push")]
    [InlineData("auth token create --name ci", "create", "auth token create")]
    [InlineData("auth login --token secret-value", "login", "auth login")]
    [InlineData("capture --hook Stop", "capture", "capture")]
    [InlineData("search push", "search", "search")]
    [InlineData("skills", "__default_command", "skills")]
    [InlineData("", "__default_command", "")]
    public void The_command_path_is_the_command_words_only(string commandLine, string name, string expected)
    {
        var args = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var aliases = new Dictionary<string, string> { ["skill"] = "skills" };

        Assert.Equal(expected, TelemetryInterceptor.CommandPath(args, name, aliases));
    }

    [Fact]
    public void A_failure_of_ours_records_its_message()
    {
        using var activity = new Activity("test").Start();

        CliActivity.RecordFailure(activity, Thrown(new Protostar.Cli.Auth.NoConfigDirException("Set HOME.")));

        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal("Set HOME.", activity.StatusDescription);
        Assert.Equal("Protostar.Cli.Auth.NoConfigDirException", activity.GetTagItem(CliAttributes.ErrorType));
        var recorded = Assert.Single(activity.Events);
        Assert.Equal("exception", recorded.Name);
        var tags = recorded.Tags.ToDictionary(t => t.Key, t => t.Value);
        Assert.Equal("Protostar.Cli.Auth.NoConfigDirException", tags[CliAttributes.ExceptionType]);
        Assert.Equal("Set HOME.", tags[CliAttributes.ExceptionMessage]);
        Assert.Contains(nameof(Thrown), (string?)tags[CliAttributes.ExceptionStacktrace]);
    }

    [Fact]
    public void A_failure_from_code_we_do_not_own_keeps_its_message_home()
    {
        using var activity = new Activity("test").Start();

        CliActivity.RecordFailure(activity, Thrown(new InvalidOperationException("canary-0b6f in the input")));

        Assert.Null(activity.StatusDescription);
        var tags = Assert.Single(activity.Events).Tags.ToDictionary(t => t.Key, t => t.Value);
        Assert.False(tags.ContainsKey(CliAttributes.ExceptionMessage));
        Assert.DoesNotContain("canary-0b6f", (string?)tags[CliAttributes.ExceptionStacktrace]);
        Assert.Equal("System.InvalidOperationException", tags[CliAttributes.ExceptionType]);
    }

    [Fact]
    public void A_capture_log_line_leaves_the_home_folder_out()
    {
        Assert.Equal(
            "skill at ~/.claude/skills/x not backed up",
            CaptureLog.WithoutHome("skill at /home/alice/.claude/skills/x not backed up", "/home/alice"));
        Assert.Equal("as is", CaptureLog.WithoutHome("as is", null));
        Assert.Equal("/etc/x", CaptureLog.WithoutHome("/etc/x", "/"));
    }

    [Theory]
    [InlineData(null, OtlpExportProtocol.HttpProtobuf)]
    [InlineData("http/protobuf", OtlpExportProtocol.HttpProtobuf)]
    [InlineData("grpc", OtlpExportProtocol.Grpc)]
    [InlineData("GRPC", OtlpExportProtocol.Grpc)]
    public void The_protocol_is_http_protobuf_unless_the_variable_says_grpc(string? value, OtlpExportProtocol expected)
    {
        Assert.Equal(expected, TelemetryPipeline.Protocol(value));
    }

    [Theory]
    [InlineData("http://c:4318", "http://c:4318/v1/traces")]
    [InlineData("http://c:4318/", "http://c:4318/v1/traces")]
    [InlineData("https://c.example/otlp", "https://c.example/otlp/v1/traces")]
    [InlineData("https://c.example/otlp/", "https://c.example/otlp/v1/traces")]
    public void Http_protobuf_sends_each_signal_to_its_path_under_the_endpoint(string endpoint, string expected)
    {
        Assert.Equal(new Uri(expected), TelemetryPipeline.SignalEndpoint(new Uri(endpoint), OtlpExportProtocol.HttpProtobuf, "v1/traces"));
        Assert.Equal(new Uri(endpoint), TelemetryPipeline.SignalEndpoint(new Uri(endpoint), OtlpExportProtocol.Grpc, "v1/traces"));
    }

    [Fact]
    public void A_collector_that_never_answers_holds_the_process_for_one_deadline_not_two()
    {
        // 10.255.255.1 is not routed: the connection neither succeeds nor is refused, as with a black-holed collector.
        var deadline = TimeSpan.FromMilliseconds(300);
        var session = TelemetryPipeline.Start(new TelemetryEndpoint(new Uri("http://10.255.255.1:4318"), false), deadline, hasRoot: true, isHook: true);
        session.Begin();
        CliLog.CommandExited(session.Loggers.CreateLogger(CliLog.Category), "test", 1);
        session.Ended(1);

        var started = Stopwatch.StartNew();
        session.Dispose();

        Assert.InRange(started.Elapsed, TimeSpan.Zero, deadline + TimeSpan.FromMilliseconds(150));
    }

    [Fact]
    public void A_collector_that_accepts_and_never_answers_gets_half_a_deadline_at_exit_once_the_deadline_from_start_up_has_passed()
    {
        // cli#268: the process used to wait the whole deadline at exit on top of everything before it.
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        var port = ((System.Net.IPEndPoint)silent.LocalEndpoint).Port;
        var deadline = TimeSpan.FromSeconds(2);
        var session = TelemetryPipeline.Start(new TelemetryEndpoint(new Uri($"http://127.0.0.1:{port}"), false), deadline, hasRoot: true, isHook: true);
        session.Begin();
        session.Ended(0);
        Thread.Sleep(deadline + TimeSpan.FromMilliseconds(200));

        var started = Stopwatch.StartNew();
        session.Dispose();

        // Half the deadline from exit, since the deadline from start-up has passed; never the whole deadline.
        Assert.InRange(started.Elapsed, TimeSpan.Zero, TimeSpan.FromMilliseconds(1500));
    }

    [Theory]
    [InlineData("capture --hook Stop", true)]
    [InlineData("capture", true)]
    [InlineData("sessions push --session x", false)]
    [InlineData("skills push capture", false)]
    [InlineData("", false)]
    public void Only_capture_is_a_hook(string commandLine, bool expected)
    {
        Assert.Equal(expected, CliTelemetry.IsHook(commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("a=1", "a:1")]
    [InlineData(" a = 1 , b=two%20words ", "a:1|b:two words")]
    [InlineData("novalue,=nokey,c=", "c:")]
    public void A_header_list_is_read_as_the_exporter_reads_it(string? list, string expected)
    {
        Assert.Equal(expected, string.Join('|', TelemetryPipeline.HeaderPairs(list).Select(h => $"{h.Name}:{h.Value}")));
    }

    private static Exception Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }
}

