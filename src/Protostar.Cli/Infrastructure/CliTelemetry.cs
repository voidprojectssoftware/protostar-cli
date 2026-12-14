using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Protostar.Cli.Auth;

namespace Protostar.Cli.Infrastructure;

/// <summary>Where telemetry goes when it is on, and where that was configured.</summary>
/// <param name="Endpoint">The OTLP endpoint, an absolute <c>http</c> or <c>https</c> URL.</param>
/// <param name="FromEnvironment">
/// True when it came from <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, which the exporter then reads itself (and appends the
/// signal's path to for <c>http/protobuf</c>); false when it came from <c>telemetry.endpoint</c> in <c>config.json</c>.
/// </param>
internal sealed record TelemetryEndpoint(Uri Endpoint, bool FromEnvironment);

/// <summary>Decides whether this process sends telemetry and, only when it does, starts it.</summary>
/// <remarks>
/// <para>
/// ADR 0006, "When it is on". On when an OTLP endpoint is configured: <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, then
/// <c>telemetry.endpoint</c> in protostar's <c>config.json</c>. Valid means an absolute <c>http</c> or <c>https</c> URL;
/// anything else turns nothing on and never fails a command. <c>OTEL_SDK_DISABLED=true</c> turns it off whatever is
/// configured.
/// </para>
/// <para>
/// Off costs nothing: this class touches no OpenTelemetry type. The one method that does, <see cref="StartOn"/>, is
/// called only on the on path and is never inlined, and the JIT loads an assembly only when it compiles a method that
/// uses one of its types, so a process with no endpoint never loads the SDK. Keep it that way: an OpenTelemetry type
/// anywhere outside <see cref="TelemetryPipeline"/> would load the SDK for every command.
/// </para>
/// </remarks>
internal static class CliTelemetry
{
    /// <summary>The standard variable that names the OTLP endpoint.</summary>
    public const string EndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";

    /// <summary>The standard variable that turns the SDK off when it is <c>true</c>.</summary>
    public const string DisabledVariable = "OTEL_SDK_DISABLED";

    /// <summary>The standard variable that picks <c>grpc</c> or <c>http/protobuf</c>.</summary>
    public const string ProtocolVariable = "OTEL_EXPORTER_OTLP_PROTOCOL";

    /// <summary>How long a command waits at exit for its telemetry to be sent.</summary>
    public static readonly TimeSpan CommandDeadline = TimeSpan.FromSeconds(2);

    /// <summary>How long a hook (<c>capture</c>) waits, which bounds what a dead collector costs every hook.</summary>
    public static readonly TimeSpan HookDeadline = TimeSpan.FromMilliseconds(300);

    /// <summary>How long a detached push started by a hook, or <c>mcp</c> at shutdown, waits: nobody waits for them.</summary>
    public static readonly TimeSpan DetachedDeadline = TimeSpan.FromSeconds(5);

    /// <summary>Starts telemetry for this process when an endpoint is configured; <c>null</c> when it is off.</summary>
    /// <remarks>Never throws: telemetry that cannot start leaves the command as it would be without it.</remarks>
    public static ITelemetrySession? Start(string[] args)
    {
        var endpoint = Choose(Environment.GetEnvironmentVariable, ConfiguredEndpoint);
        return endpoint is null ? null : StartOn(endpoint, args);
    }

    /// <summary>The endpoint telemetry goes to, or <c>null</c> when it is off.</summary>
    /// <param name="environment">Reads an environment variable.</param>
    /// <param name="configured">Reads <c>telemetry.endpoint</c> from <c>config.json</c>; called only when the variable is not set.</param>
    /// <remarks>A set but invalid <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> turns telemetry off rather than falling back to the file.</remarks>
    internal static TelemetryEndpoint? Choose(Func<string, string?> environment, Func<string?> configured)
    {
        if (string.Equals(environment(DisabledVariable)?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            return null;

        var fromEnvironment = environment(EndpointVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return Valid(fromEnvironment) is { } uri ? new TelemetryEndpoint(uri, FromEnvironment: true) : null;

        return Valid(configured()) is { } saved ? new TelemetryEndpoint(saved, FromEnvironment: false) : null;
    }

    /// <summary><paramref name="value"/> as an absolute <c>http</c> or <c>https</c> URL, or <c>null</c>.</summary>
    internal static Uri? Valid(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(uri.Host)
            ? uri
            : null;

    /// <summary>How long this process waits at exit for its telemetry, from its command line.</summary>
    /// <remarks>
    /// 300 ms for <c>capture</c>; 5 s for <c>mcp</c> and for the pushes a hook starts with its hidden options
    /// (<c>sessions push --session</c>, <c>agents push --from-hook</c>); 2 s for every other command.
    /// </remarks>
    internal static TimeSpan Deadline(IReadOnlyList<string> args)
    {
        var first = args.Count > 0 ? args[0] : "";
        if (first == "capture")
            return HookDeadline;
        if (first == "mcp" || args.Contains("--from-hook") || (first is "sessions" or "session" && args.Contains("--session")))
            return DetachedDeadline;
        return CommandDeadline;
    }

    /// <summary>Whether this process gets a root span: every command but <c>mcp</c>, whose requests are traces of their own.</summary>
    internal static bool HasRoot(IReadOnlyList<string> args) => args.Count == 0 || args[0] != "mcp";

    /// <summary><c>telemetry.endpoint</c> from <c>config.json</c>, or <c>null</c> when there is none or the file cannot be read.</summary>
    /// <remarks>Read leniently, like the default registry: a missing, unreadable or malformed file means no endpoint.</remarks>
    internal static string? ConfiguredEndpoint()
    {
        try
        {
            return ConfiguredEndpoint(ProtostarPaths.ConfigFile());
        }
        catch (NoConfigDirException)
        {
            return null;
        }
    }

    /// <summary>As <see cref="ConfiguredEndpoint()"/>, from the file at <paramref name="path"/>.</summary>
    internal static string? ConfiguredEndpoint(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;

            // Most files hold only the default registry; skip parsing them.
            var text = File.ReadAllText(path);
            if (!text.Contains("\"telemetry\"", StringComparison.Ordinal))
                return null;

            return JsonNode.Parse(text) is JsonObject { } config
                && config["telemetry"] is JsonObject telemetry
                && telemetry["endpoint"] is JsonValue value
                && value.TryGetValue<string>(out var endpoint)
                ? endpoint
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ITelemetrySession? StartOn(TelemetryEndpoint endpoint, string[] args)
    {
        try
        {
            return TelemetryPipeline.Start(endpoint, Deadline(args), HasRoot(args));
        }
        catch (Exception)
        {
            // Telemetry must never fail a command, so a pipeline that cannot be built is no telemetry.
            return null;
        }
    }
}

/// <summary>The telemetry of one process, once it is on: the root span, the loggers, and the flush at exit.</summary>
/// <remarks>
/// Its members name no OpenTelemetry type, so <c>Program</c> can hold one without loading the SDK. Disposing it ends
/// the root span if it is still open and sends what is left, within the process's one deadline.
/// </remarks>
internal interface ITelemetrySession : IDisposable
{
    /// <summary>The loggers, whose records go to the OTLP endpoint with the current span's ids.</summary>
    ILoggerFactory Loggers { get; }

    /// <summary>Waits for the providers and starts the root span, which is then the current activity; call it just before the command runs.</summary>
    void Begin();

    /// <summary>Names the root span for the command that runs, such as <c>skills push</c>.</summary>
    void CommandIs(string commandPath);

    /// <summary>Records an exception that ended the command on the root span, and logs it.</summary>
    void Failed(Exception exception);

    /// <summary>Ends the root span with the command's exit code.</summary>
    void Ended(int exitCode);
}
