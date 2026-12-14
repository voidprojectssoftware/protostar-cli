using System.Diagnostics;

namespace Protostar.Cli.Infrastructure;

/// <summary>The handler for every <see cref="HttpClient"/> but the registry's: it sends no trace context and is left out of traces.</summary>
/// <remarks>
/// ADR 0006, "Steps inside a command": only <c>RegistryApi</c>'s client carries <c>traceparent</c>, so trace ids are
/// never sent to a third party such as GitHub. The no-output propagator stops the header; the request option lets the
/// tracer's filter (<see cref="IsTraced"/>) drop the client span, which is made inside the inner handler, after this
/// one has marked the request. <c>TelemetryArchitectureTests</c> refuses an <see cref="HttpClient"/> made anywhere
/// else without this handler.
/// </remarks>
internal sealed class UntracedHttp : DelegatingHandler
{
    private static readonly HttpRequestOptionsKey<bool> Untraced = new("protostar.untraced");

    private UntracedHttp(HttpMessageHandler inner)
        : base(inner)
    {
    }

    /// <summary>A handler that sends requests without trace context and marks them to be left out of traces.</summary>
    public static HttpMessageHandler Handler() =>
        new UntracedHttp(new SocketsHttpHandler { ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator() });

    /// <summary>Whether a request should get a client span: false for one sent through <see cref="Handler"/>.</summary>
    public static bool IsTraced(HttpRequestMessage request) =>
        !(request.Options.TryGetValue(Untraced, out var untraced) && untraced);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Options.Set(Untraced, true);
        return base.SendAsync(request, cancellationToken);
    }
}
