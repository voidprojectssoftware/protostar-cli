using System.Diagnostics;

namespace Protostar.Cli.Infrastructure;

/// <summary>The handler for every <see cref="HttpClient"/> but the registry's: it sends no trace context and is left out of traces.</summary>
/// <remarks>
/// <para>
/// ADR 0006, "Steps inside a command": only <c>RegistryApi</c>'s client carries <c>traceparent</c>, so trace ids are
/// never sent to a third party such as GitHub, and the OTLP exporters' and probe's own requests never join a trace.
/// </para>
/// <para>
/// With telemetry on, each request is sent inside the scope <see cref="LeaveOutOfTracesWith"/> was given (the SDK's
/// suppress-instrumentation scope): the tracer then samples no client span, and the HttpClient instrumentation, which
/// injects <c>traceparent</c> itself before any filter runs, injects nothing (cli#320). The no-output propagator
/// stops the runtime's own header, and the request option lets the tracer's filter (<see cref="IsTraced"/>) drop any
/// client span made in spite of that, inside the inner handler, after this one has marked the request. With telemetry
/// off there is no scope and no OpenTelemetry type is touched.
/// </para>
/// <para>
/// <c>TelemetryArchitectureTests</c> refuses an <see cref="HttpClient"/> made anywhere else without this handler
/// (<see cref="Handler()"/>, or <see cref="Handler(HttpMessageHandler)"/> over shared connections). A client for the registry
/// gets it from <see cref="Registry.RegistryConnections.Untraced"/>, which also knows the keys trusted for it (ADR 0007).
/// </para>
/// </remarks>
internal sealed class UntracedHttp : DelegatingHandler
{
    private static readonly HttpRequestOptionsKey<bool> Untraced = new("protostar.untraced");

    // Set once by TelemetryPipeline when telemetry is on, so this type names no OpenTelemetry type (ADR 0006, "Off costs nothing").
    private static Func<IDisposable>? _leaveOut;

    private readonly bool _ownsInner;

    private UntracedHttp(HttpMessageHandler inner, bool ownsInner)
        : base(inner) => _ownsInner = ownsInner;

    /// <summary>A handler that sends requests without trace context and marks them to be left out of traces.</summary>
    public static HttpMessageHandler Handler() => new UntracedHttp(Connections(), ownsInner: true);

    /// <summary>
    /// A handler like <see cref="Handler()"/> over connections shared with other clients: disposing it leaves
    /// <paramref name="connections"/> open, so whoever made them disposes them, once.
    /// </summary>
    /// <param name="connections">From <see cref="Connections"/>, or a stand-in in a test.</param>
    public static HttpMessageHandler Handler(HttpMessageHandler connections) => new UntracedHttp(connections, ownsInner: false);

    /// <summary>A handler like <see cref="Handler()"/> over <paramref name="connections"/> of its own, which it disposes.</summary>
    public static HttpMessageHandler HandlerOwning(HttpMessageHandler connections) => new UntracedHttp(connections, ownsInner: true);

    /// <summary>A connection pool that sends no trace context, for <see cref="Handler(HttpMessageHandler)"/>.</summary>
    public static SocketsHttpHandler Connections() =>
        new() { ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator() };

    protected override void Dispose(bool disposing)
    {
        // DelegatingHandler disposes its inner handler; shared connections are not this handler's to close.
        if (_ownsInner)
            base.Dispose(disposing);
    }

    /// <summary>Whether a request should get a client span: false for one sent through <see cref="Handler"/>.</summary>
    public static bool IsTraced(HttpRequestMessage request) =>
        !(request.Options.TryGetValue(Untraced, out var untraced) && untraced);

    /// <summary>Called by <see cref="TelemetryPipeline"/> when telemetry is on: every request is then sent inside the scope <paramref name="scope"/> begins.</summary>
    /// <param name="scope">Begins a scope in which instrumentation makes no span and injects no trace context.</param>
    internal static void LeaveOutOfTracesWith(Func<IDisposable> scope) => Volatile.Write(ref _leaveOut, scope);

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Options.Set(Untraced, true);
        using var scope = Volatile.Read(ref _leaveOut)?.Invoke();
        return base.Send(request, cancellationToken);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Options.Set(Untraced, true);
        using var scope = Volatile.Read(ref _leaveOut)?.Invoke();
        return await base.SendAsync(request, cancellationToken);
    }
}
