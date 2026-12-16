using System.Diagnostics;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Protostar.Cli.Infrastructure;

/// <summary>Builds the OpenTelemetry providers when telemetry is on. The only place the CLI names an OpenTelemetry type.</summary>
/// <remarks>
/// ADR 0006, "Exporting and the deadline": batch processors and the OTLP exporter for traces and logs, the resource
/// <c>service.name=protostar</c> and <c>service.version</c> and nothing that names the person (no host name, user or
/// command line). The exporter's timeout is the process's whole deadline, set in code, so the SDK's own
/// reading of <c>OTEL_EXPORTER_OTLP_TIMEOUT</c> (10 s by default) never applies: <see cref="CliTelemetry.Deadline"/> reads that
/// variable itself, for processes other than hooks. Exporter failures are reported only on the SDK's own
/// <c>EventSource</c>, never on the console. Reached only through <see cref="CliTelemetry"/>'s on path.
/// </remarks>
internal static class TelemetryPipeline
{
    /// <summary>The service name every span and record carries.</summary>
    public const string ServiceName = "protostar";

    /// <summary>The MCP SDK's source, whose server span (<c>tools/call search</c>) is each request's root in <c>mcp</c>.</summary>
    public const string McpSourceName = "Experimental.ModelContextProtocol";

    /// <summary>Starts building both providers on the thread pool, and asks the collector whether it is there, and returns at once.</summary>
    /// <remarks>
    /// <para>
    /// Building them costs a short process most of what telemetry costs (about 150 ms on the dev VM, ADR 0006's probe),
    /// so they are built while <c>Program</c> sets up the command, each on its own thread, and
    /// <see cref="ITelemetrySession.Begin"/> waits for them before the root span starts.
    /// </para>
    /// <para>
    /// The question (<see cref="Probe"/>) is what lets a hook leave quickly when the collector is not answering: without it
    /// a hook always waited out its whole deadline at exit, on top of building the providers, which a black-holed
    /// collector made 430 to 480 ms at the median and up to 1050 ms against ADR 0006's 450 ms (cli#263, cli#268).
    /// </para>
    /// </remarks>
    /// <param name="isHook">Whether this is a hook, the only kind of process that asks (<see cref="Probe"/>): a hook runs on every tool use, and a command or a background push can afford its whole deadline.</param>
    public static ITelemetrySession Start(TelemetryEndpoint endpoint, TimeSpan deadline, bool hasRoot, bool isHook)
    {
        var protocol = ProtocolFor(endpoint);
        // One pool of connections for the probe and both exporters (cli#302), so the probe warms what the flush uses.
        return Start(endpoint, deadline, hasRoot, isHook, protocol, protocol == OtlpExportProtocol.HttpProtobuf ? new OtlpConnections(deadline, finalAnswers: endpoint.Relay) : null);
    }

    /// <summary>As <see cref="Start(TelemetryEndpoint, TimeSpan, bool, bool)"/>, with the protocol and the shared connections given (a test's stand-in).</summary>
    internal static ITelemetrySession Start(TelemetryEndpoint endpoint, TimeSpan deadline, bool hasRoot, bool isHook, OtlpExportProtocol protocol, OtlpConnections? connections)
    {
        // Before the probe and the exporters send anything: their requests and every other UntracedHttp request then
        // make no span and carry no traceparent (cli#320).
        UntracedHttp.LeaveOutOfTracesWith(static () => SuppressInstrumentationScope.Begin());
        var asked = Stopwatch.GetTimestamp();
        var probe = isHook && connections is not null ? Ask(connections, endpoint) : null;

        // mcp has no root: the MCP SDK's server span for each request is the root of its own trace (ADR 0006).
        string[] sources = hasRoot ? [CliActivity.SourceName] : [CliActivity.SourceName, McpSourceName];
        var tracer = Task.Run(() => Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(Resource())
            .AddSource(sources)
            .AddHttpClientInstrumentation(options => options.FilterHttpRequestMessage = UntracedHttp.IsTraced)
            .AddOtlpExporter(options => Configure(options, endpoint, protocol, "v1/traces", deadline, connections))
            .Build());

        var loggers = Task.Run(() => LoggerFactory.Create(logging => logging.AddOpenTelemetry(options =>
        {
            options.SetResourceBuilder(Resource());
            options.IncludeFormattedMessage = true;
            options.AddOtlpExporter(exporter => Configure(exporter, endpoint, protocol, "v1/logs", deadline, connections));
        })).Prepared());

        return new Session(tracer, loggers, deadline, hasRoot, probe, asked, connections);
    }

    /// <summary>Whether the collector answers at all: sends it an empty trace export and says whether any HTTP answer came back.</summary>
    /// <remarks>
    /// <para>
    /// An empty <c>ExportTraceServiceRequest</c> is a valid OTLP request with nothing in it (zero bytes of protobuf), so a
    /// collector answers it 200 and records nothing. Any status counts as an answer: a 401 from a collector that wants a
    /// key it was not given is still a collector that is there. It is sent as the exporter would send it (the signal's
    /// URL and the configured headers), over <see cref="UntracedHttp"/>, so it makes no span and carries no trace context.
    /// </para>
    /// <para>
    /// It goes over the connections the exporters use (<see cref="OtlpConnections"/>, cli#302), and reads the whole
    /// answer, so once it is answered its connection is back in the pool, open, for the flush at exit.
    /// </para>
    /// <para>
    /// False when the connection is refused, unreachable or reset; it waits as long as the process lives for an answer.
    /// Only for a hook, and only with <c>http/protobuf</c>; otherwise there is no question, and the process waits its whole
    /// deadline at exit.
    /// </para>
    /// </remarks>
    internal static bool Probe(OtlpConnections connections, TelemetryEndpoint endpoint)
    {
        try
        {
            // No timeout of its own: an answer that comes late still says the collector is there, and the thread ends
            // with the process. Only a refused, unreachable or reset connection is a no.
            using var http = connections.Client();
            http.Timeout = Timeout.InfiniteTimeSpan;
            using var request = new HttpRequestMessage(HttpMethod.Post, SignalEndpoint(endpoint.Endpoint, OtlpExportProtocol.HttpProtobuf, "v1/traces"))
            {
                Content = new ByteArrayContent([]),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            foreach (var (name, value) in HeaderPairs(ProbeHeaders(endpoint)))
                request.Headers.TryAddWithoutValidation(name, value);

            using var response = http.Send(request);
            return true;
        }
        catch (Exception)
        {
            // Not there, or not answering: the process will not wait for it at exit.
            return false;
        }
    }

    /// <summary>Runs <see cref="Probe"/> on a thread of its own and returns at once with what it will say.</summary>
    /// <remarks>
    /// Not on the thread pool, and not asynchronous: at start-up the pool's few threads are building the providers, and at
    /// exit they are blocked shutting them down, so a pool-bound probe on a busy machine with two cores did not even
    /// connect before the hook gave up on it, and the hook's real span was dropped with it (0 of 60 hooks delivered,
    /// against 60 of 60 before the probe; cli#268's follow-up). A thread of its own needs nothing from the pool.
    /// </remarks>
    private static Task<bool> Ask(OtlpConnections connections, TelemetryEndpoint endpoint)
    {
        var answer = new TaskCompletionSource<bool>();
        new Thread(() => answer.SetResult(Probe(connections, endpoint))) { IsBackground = true, Name = "protostar-telemetry-probe" }.Start();
        return answer.Task;
    }

    // The headers the trace exporter sends: from the variables with the variable's endpoint, from config.json with the setting's.
    private static string? ProbeHeaders(TelemetryEndpoint endpoint) => endpoint.FromEnvironment
        ? Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_TRACES_HEADERS") ?? Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_HEADERS")
        : endpoint.Headers;

    /// <summary>The name and value pairs of an OTLP header list (<c>key1=value1,key2=value2</c>, values percent-encoded), skipping malformed entries.</summary>
    internal static IEnumerable<(string Name, string Value)> HeaderPairs(string? list)
    {
        foreach (var entry in (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = entry.IndexOf('=');
            if (equals <= 0)
                continue;
            var name = entry[..equals].Trim();
            var value = Uri.UnescapeDataString(entry[(equals + 1)..].Trim());
            if (name.Length > 0)
                yield return (name, value);
        }
    }

    // The CLI's logger is made with the factory, on the thread pool, so its first use on the command's thread is not
    // where the logging provider's code is compiled (about 25 ms on the dev VM). LoggerFactory keeps it by category.
    private static ILoggerFactory Prepared(this ILoggerFactory loggers)
    {
        loggers.CreateLogger(CliLog.Category);
        return loggers;
    }

    /// <summary>The protocol from <c>OTEL_EXPORTER_OTLP_PROTOCOL</c>: <c>grpc</c> when it says so, otherwise <c>http/protobuf</c>.</summary>
    /// <remarks>
    /// The specification's default is <c>http/protobuf</c> (port 4318), and it is what most collectors and guides assume;
    /// .NET's exporter alone defaults to gRPC, so protostar sets the default itself.
    /// </remarks>
    internal static OtlpExportProtocol Protocol(string? value) =>
        string.Equals(value?.Trim(), "grpc", StringComparison.OrdinalIgnoreCase) ? OtlpExportProtocol.Grpc : OtlpExportProtocol.HttpProtobuf;

    /// <summary>The protocol for <paramref name="endpoint"/>: always <c>http/protobuf</c> for the registry's relay, which takes no gRPC; otherwise <see cref="Protocol"/> of the variable.</summary>
    internal static OtlpExportProtocol ProtocolFor(TelemetryEndpoint endpoint) =>
        endpoint.Relay ? OtlpExportProtocol.HttpProtobuf : Protocol(Environment.GetEnvironmentVariable(CliTelemetry.ProtocolVariable));

    /// <summary>The URL one signal is sent to: the base with the signal's path for <c>http/protobuf</c>, as the specification asks of <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>.</summary>
    internal static Uri SignalEndpoint(Uri endpoint, OtlpExportProtocol protocol, string signalPath)
    {
        if (protocol == OtlpExportProtocol.Grpc)
            return endpoint;

        var baseUrl = endpoint.AbsoluteUri.EndsWith('/') ? endpoint.AbsoluteUri : endpoint.AbsoluteUri + "/";
        return new Uri(new Uri(baseUrl), signalPath);
    }

    /// <summary>Sends one span, <c>protostar telemetry test</c>, to <paramref name="endpoint"/> and says whether the collector accepted it.</summary>
    /// <remarks>
    /// <para>
    /// The span goes the way every span of the CLI goes (the same protocol, signal path, headers and resource), through an
    /// exporter of its own whose result is kept: the batch processor that commands use drops a failed export silently, so
    /// it could not say. The export runs synchronously as the span ends, and the whole of it is bounded by
    /// <paramref name="deadline"/>, whatever the exporter does.
    /// </para>
    /// <para>
    /// When telemetry is on for this process, the span is a child of its root, so the test is in the command's own trace.
    /// </para>
    /// </remarks>
    public static TelemetryTestResult SendTest(TelemetryEndpoint endpoint, TimeSpan deadline)
    {
        var started = Stopwatch.StartNew();
        var parent = Activity.Current;
        var sending = Task.Run(() =>
        {
            var options = new OtlpExporterOptions();
            // The relay's refusals are final here too (OtlpConnections), whatever retry the environment asks of the exporter.
            using var connections = endpoint.Relay ? new OtlpConnections(deadline, finalAnswers: true) : null;
            Configure(options, endpoint, ProtocolFor(endpoint), "v1/traces", deadline, connections);
            using var exporter = new KeptResultExporter(options);
            using var source = new ActivitySource(TestSourceName, CliInfo.Version);
            using var provider = Sdk.CreateTracerProviderBuilder()
                .SetResourceBuilder(Resource())
                .AddSource(TestSourceName)
                .AddProcessor(new SimpleActivityExportProcessor(exporter))
                .Build();

            var span = source.StartActivity(TestSpanName, ActivityKind.Internal, parent?.Context ?? default);
            span?.Stop();
            return exporter.Result == ExportResult.Success;
        });

        bool accepted;
        try
        {
            accepted = sending.Wait(deadline + TimeSpan.FromMilliseconds(250)) && sending.Result;
        }
        catch (AggregateException)
        {
            accepted = false;
        }

        return new TelemetryTestResult(accepted, started.Elapsed);
    }

    /// <summary>The test span's name.</summary>
    public const string TestSpanName = "Telemetry.Test";

    // Its own source, so the command's provider, if any, does not send the test span a second time.
    private const string TestSourceName = "Protostar.Cli.TelemetryTest";

    // Not CreateDefault: its detectors read OTEL_SERVICE_NAME and OTEL_RESOURCE_ATTRIBUTES, which another tool's settings in
    // the same shell would put on protostar's spans.
    private static ResourceBuilder Resource() => ResourceBuilder.CreateEmpty()
        .AddService(ServiceName, serviceVersion: CliInfo.Version, autoGenerateServiceInstanceId: false)
        .AddTelemetrySdk();

    private static void Configure(OtlpExporterOptions options, TelemetryEndpoint endpoint, OtlpExportProtocol protocol, string signalPath, TimeSpan deadline, OtlpConnections? connections = null)
    {
        options.Protocol = protocol;
        options.Endpoint = SignalEndpoint(endpoint.Endpoint, protocol, signalPath);
        options.TimeoutMilliseconds = (int)deadline.TotalMilliseconds;

        // A client of its own over the shared connections, whose timeout is the deadline (the exporter reads its
        // timeout from the client it is given). Never one client for both exporters: OtlpConnections says why.
        if (connections is not null)
            options.HttpClientFactory = connections.Client;

        // Headers go with the endpoint they were configured with. From the variable, the exporter has already read
        // OTEL_EXPORTER_OTLP_HEADERS. From config.json, telemetry.headers replace them, or none: a key meant for the
        // variable's collector is never sent to the setting's.
        if (!endpoint.FromEnvironment)
            options.Headers = endpoint.Headers ?? string.Empty;
    }

    /// <summary>The OTLP trace exporter, keeping the result of its last export.</summary>
    private sealed class KeptResultExporter(OtlpExporterOptions options) : OtlpTraceExporter(options)
    {
        public ExportResult Result { get; private set; } = ExportResult.Failure;

        public override ExportResult Export(in Batch<Activity> batch)
        {
            Result = base.Export(batch);
            return Result;
        }
    }

    private static Activity? StartRoot()
    {
        // ADR 0006: a valid TRACEPARENT at start-up is the root's parent (the environment carrier specification); an
        // invalid one is ignored and the root starts a trace of its own.
        var parent = ActivityContext.TryParse(
            Environment.GetEnvironmentVariable("TRACEPARENT"),
            Environment.GetEnvironmentVariable("TRACESTATE"),
            isRemote: true,
            out var context) ? context : default;

        var root = CliActivity.Source.StartActivity(ServiceName, ActivityKind.Internal, parent);
        root?.SetTag(CliAttributes.ProcessExecutableName, ServiceName);
        root?.SetTag(CliAttributes.ProcessPid, Environment.ProcessId);
        CliActivity.Root = root;
        return root;
    }

    /// <summary>The providers and root span of one process.</summary>
    /// <remarks>
    /// The providers are being built when it is made. A provider that fails to build leaves the command without that
    /// signal, never failing it: the session then does nothing.
    /// </remarks>
    private sealed class Session : ITelemetrySession
    {
        private readonly Task<TracerProvider> _tracer;
        private readonly Task<ILoggerFactory> _loggers;
        private readonly TimeSpan _deadline;
        private readonly bool _hasRoot;
        private readonly Task<bool>? _probe;
        private readonly long _asked;
        private readonly OtlpConnections? _connections;
        private Activity? _root;
        private ILogger? _log;
        private string _command = "";
        private bool _threw;

        /// <param name="probe">Whether the collector answered <see cref="Probe"/>, or <c>null</c> when it was not asked.</param>
        /// <param name="asked">When it was asked, as a <see cref="Stopwatch"/> timestamp.</param>
        /// <param name="connections">The connections the probe and the exporters share, disposed here once both providers are done, or <c>null</c> with <c>grpc</c>.</param>
        public Session(Task<TracerProvider> tracer, Task<ILoggerFactory> loggers, TimeSpan deadline, bool hasRoot, Task<bool>? probe, long asked, OtlpConnections? connections)
        {
            _connections = connections;
            _tracer = tracer;
            _loggers = loggers;
            _deadline = deadline;
            _hasRoot = hasRoot;
            _probe = probe;
            _asked = asked;
        }

        public ILoggerFactory Loggers => Built(_loggers) ?? NullLoggerFactory.Instance;

        private ILogger Log => _log ??= Loggers.CreateLogger(CliLog.Category);

        public void Begin()
        {
            // Until the tracer is built nothing listens, so a root started earlier would be null.
            if (_hasRoot && _root is null && Built(_tracer) is not null)
                _root = StartRoot();
        }

        public void CommandIs(string commandPath)
        {
            _command = commandPath;
            if (_root is null)
                return;
            _root.DisplayName = commandPath.Length == 0 ? ServiceName : $"{ServiceName} {commandPath}";
            _root.SetTag(CliAttributes.Command, commandPath);
        }

        public void Failed(Exception exception)
        {
            _threw = true;
            CliActivity.RecordFailure(_root, exception);
            CliLog.CommandThrew(Log, _command, exception.GetType().FullName ?? exception.GetType().Name, CliActivity.IsOurs(exception) ? exception : null);
        }

        public void Ended(int exitCode)
        {
            if (exitCode != 0 && !_threw)
                CliLog.CommandExited(Log, _command, exitCode);

            if (_root is null)
                return;
            _root.SetTag(CliAttributes.ProcessExitCode, exitCode);
            // A command that said what it did (a push its throttle skipped) keeps that outcome when it exits 0.
            if (exitCode != 0 || _root.GetTagItem(CliAttributes.Outcome) is null)
                _root.SetTag(CliAttributes.Outcome, exitCode == 0 ? "ok" : "failed");
            if (exitCode != 0)
            {
                // An exception already named its type; otherwise the CLI conventions ask for the exit code.
                if (!_threw)
                    _root.SetTag(CliAttributes.ErrorType, exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _root.SetStatus(ActivityStatusCode.Error);
            }

            _root.Stop();
        }

        /// <summary>Sends what is left within the one deadline, then lets the process go, sent or not.</summary>
        /// <remarks>
        /// Both providers shut down at once, each given the whole deadline, and the process waits for both no longer
        /// than that: two shutdowns one after the other each waited out its own timeout against a black-holed
        /// collector (798 ms in ADR 0006's probe). A collector that has not answered <see cref="Probe"/> is waited for
        /// only until the deadline counted from start-up or half the deadline from exit, whichever is later, and one
        /// that could not be reached not at all, so a dead collector costs a hook far less than a whole deadline. The batch threads are background threads,
        /// so what has not been sent by then is dropped when the process exits: no retry, no queue on disk.
        /// </remarks>
        public void Dispose()
        {
            _root?.Stop();

            var started = Stopwatch.StartNew();
            var milliseconds = (int)_deadline.TotalMilliseconds;
            var traces = _tracer.ContinueWith(built =>
            {
                built.Result.Shutdown(milliseconds);
                built.Result.Dispose();
            }, TaskScheduler.Default);
            var logs = _loggers.ContinueWith(built => built.Result.Dispose(), TaskScheduler.Default);
            var sent = Task.WhenAll(traces, logs);
            try
            {
                // A collector that refused or reset the probe is not waited for. One that has not answered it yet is
                // waited for until the deadline counted from when it was asked, at start-up, or half the deadline from
                // here if that is later (a cold first request on a slow machine can take most of the deadline by
                // itself). Waiting the whole deadline from here as well is what cost a hook its build time plus 300 ms
                // against a dead collector (cli#268). Once it answers, the flush gets the rest of the deadline.
                //
                // Unless this process itself ran slowly (more than twice the deadline since start-up): then the machine
                // is busy, the probe's silence says nothing about the collector, and the flush gets the whole deadline
                // from here, as it would with no probe. Giving up early there dropped every hook's span on a busy
                // runner (cli#268's follow-up: 0 of 24 hooks delivered on two cores with eight at once, 24 of 24 before).
                var ranSlowly = Stopwatch.GetElapsedTime(_asked) > _deadline * 2;
                if (_probe is not null && (_probe.IsCompleted || !ranSlowly) && !Answered(_probe))
                {
                    var fromStartUp = _deadline - Stopwatch.GetElapsedTime(_asked);
                    var halfFromHere = (_deadline / 2) - started.Elapsed;
                    var unanswered = Least(fromStartUp > halfFromHere ? fromStartUp : halfFromHere, _deadline - started.Elapsed);
                    Task.WaitAny([sent, _probe], unanswered);
                    if (!Answered(_probe))
                        return;
                }

                sent.Wait(Least(_deadline - started.Elapsed, _deadline));
            }
            catch (AggregateException)
            {
                // A provider that failed to build or to shut down has nothing more to send.
            }
            finally
            {
                // The shared connections close once both providers are done with them. An export still running at the
                // deadline keeps them, and the process exits under it: closing them would only fail that export early.
                if (sent.IsCompleted)
                    _connections?.Dispose();
            }
        }

        private static bool Answered(Task<bool> probe) => probe.IsCompletedSuccessfully && probe.Result;

        // The shorter of two spans of time left, never below zero.
        private static TimeSpan Least(TimeSpan one, TimeSpan other)
        {
            var least = one < other ? one : other;
            return least > TimeSpan.Zero ? least : TimeSpan.Zero;
        }

        private static T? Built<T>(Task<T> building)
            where T : class
        {
            try
            {
                return building.GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                // Telemetry must never fail a command (for one, a missing OpenTelemetry assembly fails here).
                return null;
            }
        }
    }
}
