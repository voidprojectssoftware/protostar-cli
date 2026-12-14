using System.Diagnostics;
using Microsoft.Extensions.Logging;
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

    /// <summary>Builds both providers and, when <paramref name="hasRoot"/>, starts the root span.</summary>
    public static ITelemetrySession Start(TelemetryEndpoint endpoint, TimeSpan deadline, bool hasRoot)
    {
        var protocol = Protocol(Environment.GetEnvironmentVariable(CliTelemetry.ProtocolVariable));

        // Not CreateDefault: its detectors read OTEL_SERVICE_NAME and OTEL_RESOURCE_ATTRIBUTES, which another tool's
        // settings in the same shell would put on protostar's spans.
        var resource = ResourceBuilder.CreateEmpty()
            .AddService(ServiceName, serviceVersion: CliInfo.Version, autoGenerateServiceInstanceId: false)
            .AddTelemetrySdk();

        var tracer = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(resource)
            .AddSource(CliActivity.SourceName)
            .AddHttpClientInstrumentation(options => options.FilterHttpRequestMessage = UntracedHttp.IsTraced)
            .AddOtlpExporter(options => Configure(options, endpoint.Endpoint, protocol, "v1/traces", deadline))
            .Build();

        var loggers = LoggerFactory.Create(logging => logging.AddOpenTelemetry(options =>
        {
            options.SetResourceBuilder(resource);
            options.IncludeFormattedMessage = true;
            options.AddOtlpExporter(exporter => Configure(exporter, endpoint.Endpoint, protocol, "v1/logs", deadline));
        }));

        return new Session(tracer, loggers, deadline, hasRoot ? StartRoot() : null);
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

    private static void Configure(OtlpExporterOptions options, Uri endpoint, OtlpExportProtocol protocol, string signalPath, TimeSpan deadline)
    {
        options.Protocol = protocol;
        options.Endpoint = SignalEndpoint(endpoint, protocol, signalPath);
        options.TimeoutMilliseconds = (int)deadline.TotalMilliseconds;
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
        return root;
    }

    /// <summary>The providers and root span of one process.</summary>
    private sealed class Session : ITelemetrySession
    {
        private readonly TracerProvider _tracer;
        private readonly ILoggerFactory _loggers;
        private readonly ILogger _log;
        private readonly TimeSpan _deadline;
        private readonly Activity? _root;
        private string _command = "";
        private bool _threw;

        public Session(TracerProvider tracer, ILoggerFactory loggers, TimeSpan deadline, Activity? root)
        {
            _tracer = tracer;
            _loggers = loggers;
            _log = loggers.CreateLogger(CliLog.Category);
            _deadline = deadline;
            _root = root;
        }

        public ILoggerFactory Loggers => _loggers;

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
            CliLog.CommandThrew(_log, _command, exception.GetType().FullName ?? exception.GetType().Name, CliActivity.IsOurs(exception) ? exception : null);
        }

        public void Ended(int exitCode)
        {
            if (exitCode != 0 && !_threw)
                CliLog.CommandExited(_log, _command, exitCode);

            if (_root is null)
                return;
            _root.SetTag(CliAttributes.ProcessExitCode, exitCode);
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
            var traces = Task.Run(() =>
            {
                _tracer.Shutdown(milliseconds);
                _tracer.Dispose();
            });
            var logs = Task.Run(_loggers.Dispose);
            try
            {
                var left = _deadline - started.Elapsed;
                Task.WaitAll([traces, logs], left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }
            catch (AggregateException)
            {
                // A provider that fails to shut down has nothing more to send.
            }
        }
    }
}
