using System.Diagnostics;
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
/// command line). The exporter's timeout is the process's whole deadline, set in code, which outranks
/// <c>OTEL_EXPORTER_OTLP_TIMEOUT</c>'s 10 s. Exporter failures are reported only on the SDK's own
/// <c>EventSource</c>, never on the console. Reached only through <see cref="CliTelemetry"/>'s on path.
/// </remarks>
internal static class TelemetryPipeline
{
    /// <summary>The service name every span and record carries.</summary>
    public const string ServiceName = "protostar";

    /// <summary>The MCP SDK's source, whose server span (<c>tools/call search</c>) is each request's root in <c>mcp</c>.</summary>
    public const string McpSourceName = "Experimental.ModelContextProtocol";

    /// <summary>Starts building both providers on the thread pool and returns at once.</summary>
    /// <remarks>
    /// Building them costs a short process most of what telemetry costs (about 150 ms on the dev VM, ADR 0006's probe),
    /// so they are built while <c>Program</c> sets up the command, each on its own thread, and
    /// <see cref="ITelemetrySession.Begin"/> waits for them before the root span starts.
    /// </remarks>
    public static ITelemetrySession Start(TelemetryEndpoint endpoint, TimeSpan deadline, bool hasRoot)
    {
        var protocol = Protocol(Environment.GetEnvironmentVariable(CliTelemetry.ProtocolVariable));

        // mcp has no root: the MCP SDK's server span for each request is the root of its own trace (ADR 0006).
        string[] sources = hasRoot ? [CliActivity.SourceName] : [CliActivity.SourceName, McpSourceName];
        var tracer = Task.Run(() => Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(Resource())
            .AddSource(sources)
            .AddHttpClientInstrumentation(options => options.FilterHttpRequestMessage = UntracedHttp.IsTraced)
            .AddOtlpExporter(options => Configure(options, endpoint, protocol, "v1/traces", deadline))
            .Build());

        var loggers = Task.Run(() => LoggerFactory.Create(logging => logging.AddOpenTelemetry(options =>
        {
            options.SetResourceBuilder(Resource());
            options.IncludeFormattedMessage = true;
            options.AddOtlpExporter(exporter => Configure(exporter, endpoint, protocol, "v1/logs", deadline));
        })));

        return new Session(tracer, loggers, deadline, hasRoot);
    }

    /// <summary>The protocol from <c>OTEL_EXPORTER_OTLP_PROTOCOL</c>: <c>grpc</c> when it says so, otherwise <c>http/protobuf</c>.</summary>
    /// <remarks>
    /// The specification's default is <c>http/protobuf</c> (port 4318), and it is what most collectors and guides assume;
    /// .NET's exporter alone defaults to gRPC, so protostar sets the default itself.
    /// </remarks>
    internal static OtlpExportProtocol Protocol(string? value) =>
        string.Equals(value?.Trim(), "grpc", StringComparison.OrdinalIgnoreCase) ? OtlpExportProtocol.Grpc : OtlpExportProtocol.HttpProtobuf;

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
            Configure(options, endpoint, Protocol(Environment.GetEnvironmentVariable(CliTelemetry.ProtocolVariable)), "v1/traces", deadline);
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
    public const string TestSpanName = "protostar telemetry test";

    // Its own source, so the command's provider, if any, does not send the test span a second time.
    private const string TestSourceName = "Protostar.Cli.TelemetryTest";

    // Not CreateDefault: its detectors read OTEL_SERVICE_NAME and OTEL_RESOURCE_ATTRIBUTES, which another tool's settings in
    // the same shell would put on protostar's spans.
    private static ResourceBuilder Resource() => ResourceBuilder.CreateEmpty()
        .AddService(ServiceName, serviceVersion: CliInfo.Version, autoGenerateServiceInstanceId: false)
        .AddTelemetrySdk();

    private static void Configure(OtlpExporterOptions options, TelemetryEndpoint endpoint, OtlpExportProtocol protocol, string signalPath, TimeSpan deadline)
    {
        options.Protocol = protocol;
        options.Endpoint = SignalEndpoint(endpoint.Endpoint, protocol, signalPath);
        options.TimeoutMilliseconds = (int)deadline.TotalMilliseconds;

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
        private Activity? _root;
        private ILogger? _log;
        private string _command = "";
        private bool _threw;

        public Session(Task<TracerProvider> tracer, Task<ILoggerFactory> loggers, TimeSpan deadline, bool hasRoot)
        {
            _tracer = tracer;
            _loggers = loggers;
            _deadline = deadline;
            _hasRoot = hasRoot;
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
        /// collector (798 ms in ADR 0006's probe). The batch threads are background threads, so what has not been sent
        /// by then is dropped when the process exits: no retry, no queue on disk.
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
            try
            {
                var left = _deadline - started.Elapsed;
                Task.WaitAll([traces, logs], left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }
            catch (AggregateException)
            {
                // A provider that failed to build or to shut down has nothing more to send.
            }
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
