using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Protostar.Cli.Auth;

namespace Protostar.Cli.Infrastructure;

/// <summary>Where telemetry goes when it is on, and where that was configured.</summary>
/// <param name="Endpoint">The OTLP endpoint, an absolute <c>http</c> or <c>https</c> URL.</param>
/// <param name="FromEnvironment">
/// True when it came from <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, which the exporter then reads itself (and appends the
/// signal's path to for <c>http/protobuf</c>); false when it came from <c>telemetry.endpoint</c> in <c>config.json</c>.
/// </param>
/// <param name="Headers">
/// For an endpoint from <c>config.json</c>, its <c>telemetry.headers</c> as an OTLP header list, or <c>null</c> for none.
/// Headers go with the endpoint they were configured with: <c>OTEL_EXPORTER_OTLP_HEADERS</c> with the variable (the
/// exporter reads it itself), these with the setting, and never one source's headers to the other's endpoint.
/// </param>
/// <param name="Relay">
/// True when it is the registry's OTLP relay (cli#267): always <c>http/protobuf</c>, with the bearer token (and the machine)
/// in <paramref name="Headers"/>, and every refusal the relay answers dropped at once, never retried.
/// </param>
/// <remarks><see cref="ToString"/> leaves the headers out: they can hold a collector's key or the relay's bearer token.</remarks>
internal sealed record TelemetryEndpoint(Uri Endpoint, bool FromEnvironment, string? Headers = null, bool Relay = false)
{
    /// <inheritdoc />
    public override string ToString() => $"TelemetryEndpoint {{ Endpoint = {Endpoint.GetLeftPart(UriPartial.Path)}, FromEnvironment = {FromEnvironment}, Relay = {Relay} }}";
}

/// <summary>Decides whether this process sends telemetry and, only when it does, starts it.</summary>
/// <remarks>
/// <para>
/// ADR 0006, "When it is on". On when an OTLP endpoint is configured: <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, then
/// <c>telemetry.endpoint</c> in protostar's <c>config.json</c>, then, with neither set, the signed-in registry's OTLP relay
/// when it is known to list <c>otlp-relay</c> (<see cref="TelemetryRelay"/>, cli#267). Valid means an absolute <c>http</c>
/// or <c>https</c> URL; anything else turns nothing on and never fails a command. <c>OTEL_SDK_DISABLED=true</c> and
/// <c>telemetry.off</c> (<c>protostar telemetry off</c>) turn it off whatever is configured.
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

    /// <summary>The standard variable that sets, in milliseconds, how long a process other than a hook waits at exit for its telemetry.</summary>
    public const string TimeoutVariable = "OTEL_EXPORTER_OTLP_TIMEOUT";

    /// <summary>How long a command waits at exit for its telemetry to be sent.</summary>
    public static readonly TimeSpan CommandDeadline = TimeSpan.FromSeconds(2);

    /// <summary>How long a hook (<c>capture</c>) waits, which bounds what a dead collector costs every hook.</summary>
    public static readonly TimeSpan HookDeadline = TimeSpan.FromMilliseconds(300);

    /// <summary>How long a detached push started by a hook, or <c>mcp</c> at shutdown, waits (nobody waits for them), unless <see cref="TimeoutVariable"/> says otherwise.</summary>
    public static readonly TimeSpan DetachedDeadline = TimeSpan.FromSeconds(5);

    /// <summary>Starts telemetry for this process when an endpoint is configured; <c>null</c> when it is off.</summary>
    /// <remarks>Never throws: telemetry that cannot start leaves the command as it would be without it.</remarks>
    public static ITelemetrySession? Start(string[] args)
    {
        var endpoint = Choose(Environment.GetEnvironmentVariable, Configured, () => TelemetryRelay.Find(args));
        return endpoint is null ? null : StartOn(endpoint, args);
    }

    /// <summary>The endpoint telemetry goes to now, or <c>null</c> when it is off, for this process's environment and config file.</summary>
    /// <remarks>What <see cref="Start"/> decides; <c>protostar telemetry test</c> sends to it.</remarks>
    public static TelemetryEndpoint? Current() => Choose(Environment.GetEnvironmentVariable, Configured, () => TelemetryRelay.Find([]));

    /// <summary>The endpoint telemetry goes to, or <c>null</c> when it is off.</summary>
    /// <param name="environment">Reads an environment variable.</param>
    /// <param name="configured">Reads the telemetry section of <c>config.json</c>.</param>
    /// <param name="relay">Finds the registry's relay; called only when nothing else is configured and nothing turns telemetry off.</param>
    /// <remarks>
    /// In order: <c>OTEL_SDK_DISABLED=true</c> and <c>telemetry.off</c> turn it off; then <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>
    /// (a set but invalid one turns telemetry off rather than falling back); then <c>telemetry.endpoint</c> (an invalid one
    /// likewise); then the relay.
    /// </remarks>
    internal static TelemetryEndpoint? Choose(Func<string, string?> environment, Func<ConfiguredTelemetry> configured, Func<RelayTarget?>? relay = null)
    {
        if (IsDisabled(environment))
            return null;

        var saved = configured();
        if (saved.Off)
            return null;

        var fromEnvironment = environment(EndpointVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return Valid(fromEnvironment) is { } uri ? new TelemetryEndpoint(uri, FromEnvironment: true) : null;

        if (saved.Endpoint is not null)
            return Valid(saved.Endpoint) is { } endpoint ? new TelemetryEndpoint(endpoint, FromEnvironment: false, saved.HeaderList) : null;

        return relay?.Invoke() is { } target ? new TelemetryEndpoint(target.Endpoint, FromEnvironment: false, target.HeaderList, Relay: true) : null;
    }

    /// <summary>Whether <c>OTEL_SDK_DISABLED</c> is <c>true</c>, which turns telemetry off whatever is configured.</summary>
    internal static bool IsDisabled(Func<string, string?> environment) =>
        string.Equals(environment(DisabledVariable)?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="value"/> as an absolute <c>http</c> or <c>https</c> URL, or <c>null</c>.</summary>
    internal static Uri? Valid(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(uri.Host)
            ? uri
            : null;

    /// <summary>How long this process waits at exit for its telemetry, from its command line and its environment.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="environment">Reads an environment variable: <see cref="TimeoutVariable"/>.</param>
    /// <remarks>
    /// 300 ms for <c>capture</c>, whatever the environment says: the hook budget is a promise about the user's session
    /// (ADR 0006). For every other process, <see cref="TimeoutVariable"/> in milliseconds when it is a positive whole
    /// number, as the OpenTelemetry specification defines it; otherwise 5 s for <c>mcp</c> and for the pushes a hook starts
    /// with its hidden options (<c>sessions push --session</c>, <c>agents push --from-hook</c>), and 2 s for every other
    /// command.
    /// </remarks>
    internal static TimeSpan Deadline(IReadOnlyList<string> args, Func<string, string?> environment)
    {
        if (IsHook(args))
            return HookDeadline;
        if (int.TryParse(environment(TimeoutVariable)?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds) && milliseconds > 0)
            return TimeSpan.FromMilliseconds(milliseconds);
        var first = args.Count > 0 ? args[0] : "";
        if (first == "mcp" || args.Contains("--from-hook") || (first is "sessions" or "session" && args.Contains("--session")))
            return DetachedDeadline;
        return CommandDeadline;
    }

    /// <summary>Whether this process is a hook (<c>capture</c>), which asks the collector first so a dead one does not hold it (cli#268).</summary>
    internal static bool IsHook(IReadOnlyList<string> args) => args.Count > 0 && args[0] == "capture";

    /// <summary>Whether this process gets a root span: every command but <c>mcp</c>, whose requests are traces of their own.</summary>
    internal static bool HasRoot(IReadOnlyList<string> args) => args.Count == 0 || args[0] != "mcp";

    /// <summary>The telemetry section of <c>config.json</c>, read quickly for a process about to start.</summary>
    /// <remarks>Read leniently, like the default registry: a missing, unreadable or malformed file means no endpoint.</remarks>
    internal static ConfiguredTelemetry Configured()
    {
        try
        {
            return TelemetryConfig.Read(ProtostarPaths.ConfigFile(), quick: true);
        }
        catch (NoConfigDirException)
        {
            return ConfiguredTelemetry.None;
        }
    }

    /// <summary><c>telemetry.endpoint</c> from the file at <paramref name="path"/>, or <c>null</c> when there is none or it cannot be read.</summary>
    internal static string? ConfiguredEndpoint(string path) => TelemetryConfig.Read(path, quick: true).Endpoint;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ITelemetrySession? StartOn(TelemetryEndpoint endpoint, string[] args)
    {
        try
        {
            return TelemetryPipeline.Start(endpoint, Deadline(args, Environment.GetEnvironmentVariable), HasRoot(args), IsHook(args));
        }
        catch (Exception)
        {
            // Telemetry must never fail a command, so a pipeline that cannot be built is no telemetry.
            return null;
        }
    }

    /// <summary>How long <c>protostar telemetry test</c> waits for the collector to accept its span.</summary>
    public static readonly TimeSpan TestDeadline = TimeSpan.FromSeconds(5);

    /// <summary>Sends one test span to <paramref name="endpoint"/> and says whether the collector accepted it within <see cref="TestDeadline"/>.</summary>
    /// <remarks>Loads the SDK, so only <c>protostar telemetry test</c> calls it, and only with telemetry on. Never throws.</remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static TelemetryTestResult SendTest(TelemetryEndpoint endpoint)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            return TelemetryPipeline.SendTest(endpoint, TestDeadline);
        }
        catch (Exception)
        {
            // Such as a missing OpenTelemetry assembly: nothing could be sent.
            return new TelemetryTestResult(false, started.Elapsed);
        }
    }
}

/// <summary>What sending one test span came to.</summary>
/// <param name="Accepted">Whether the collector accepted it within the deadline.</param>
/// <param name="Elapsed">How long sending it took, whether or not it was accepted.</param>
internal sealed record TelemetryTestResult(bool Accepted, TimeSpan Elapsed);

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
