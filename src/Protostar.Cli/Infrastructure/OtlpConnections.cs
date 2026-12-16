namespace Protostar.Cli.Infrastructure;

/// <summary>The one connection pool a process's OTLP traffic shares: the start-up probe and both exporters.</summary>
/// <remarks>
/// <para>
/// cli#302: a hook's start-up probe opens the connection to the collector and runs the HTTP code for the first time, so
/// the trace exporter's flush at exit finds both warm instead of paying a cold first request out of the hook's 300 ms
/// (130 to 220 ms on a Windows runner, cli#291). Only for <c>http/protobuf</c>; <c>grpc</c> needs HTTP/2 and keeps the
/// exporter's own client.
/// </para>
/// <para>
/// Each user gets an <see cref="HttpClient"/> of its own over the shared connections, never one shared client: at
/// shutdown each OTLP exporter cancels every pending request of its client (<c>HttpClient.CancelPendingRequests</c>),
/// and the two providers shut down at once, so a shared client would let the log exporter's shutdown cancel the trace
/// export still in flight. Disposing a client leaves the connections open. The connections are disposed once, by
/// <see cref="Dispose"/>, which is safe to call from any thread any number of times.
/// </para>
/// </remarks>
internal sealed class OtlpConnections : IDisposable
{
    // The OTLP exporter's own limit on a response (OtlpExporterOptions.MaxResponseSizeBytes' default, 4 MiB), which a
    // client it is given must carry itself.
    private const int MaxResponseBytes = 4 * 1024 * 1024;

    // Made by the first client, on the thread pool, so the HTTP stack is not loaded on the command's thread.
    private readonly Lazy<HttpMessageHandler> _connections;
    private readonly TimeSpan _timeout;
    private int _disposed;

    /// <param name="timeout">Every client's <see cref="HttpClient.Timeout"/>: the process's deadline, which the exporter would otherwise set on a client of its own from its timeout.</param>
    /// <param name="finalAnswers">
    /// Whether every refusal is final (<see cref="FinalAnswers"/>): for the registry's relay, whose 429 and 503 must drop
    /// the batch rather than be retried, whatever <c>OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY</c> asks of the exporter (cli#267).
    /// </param>
    public OtlpConnections(TimeSpan timeout, bool finalAnswers = false)
        : this(finalAnswers ? () => new FinalAnswers(Pool()) : Pool, timeout)
    {
    }

    /// <param name="connections">Makes the pool to share, once; a stand-in in a test.</param>
    /// <param name="timeout">Every client's <see cref="HttpClient.Timeout"/>.</param>
    internal OtlpConnections(Func<HttpMessageHandler> connections, TimeSpan timeout)
    {
        _connections = new Lazy<HttpMessageHandler>(connections, LazyThreadSafetyMode.ExecutionAndPublication);
        _timeout = timeout;
    }

    /// <summary>A new client over the shared connections, sending no trace context, with the deadline as its timeout.</summary>
    /// <exception cref="ObjectDisposedException">After <see cref="Dispose"/>: no pool is made again that nothing would close.</exception>
    public HttpClient Client()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new(UntracedHttp.Handler(_connections.Value)) { Timeout = _timeout, MaxResponseContentBufferSize = MaxResponseBytes };
    }

    /// <summary>Closes the shared connections, the first time only.</summary>
    /// <remarks>A client used after this fails its request with <see cref="ObjectDisposedException"/>, which the probe and the exporters catch.</remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && _connections.IsValueCreated)
            _connections.Value.Dispose();
    }

    // As the exporter's own client: a collector's redirect is not followed.
    private static HttpMessageHandler Pool()
    {
        var pool = UntracedHttp.Connections();
        pool.AllowAutoRedirect = false;
        return pool;
    }

    /// <summary>Makes every answer that is not a success a bare <c>400</c>, which the OTLP exporter drops at once and never retries.</summary>
    /// <remarks>
    /// The registry's relay answers <c>429</c> and <c>503</c> with <c>Retry-After</c> (registry#175), which the exporter's
    /// optional retry would honour; a hook or command must drop the batch instead, quietly. Its own body and headers are
    /// never read, so nothing the relay said reaches a log either.
    /// </remarks>
    internal sealed class FinalAnswers : DelegatingHandler
    {
        public FinalAnswers(HttpMessageHandler inner)
            : base(inner)
        {
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Final(await base.SendAsync(request, cancellationToken), request);

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Final(base.Send(request, cancellationToken), request);

        private static HttpResponseMessage Final(HttpResponseMessage response, HttpRequestMessage request)
        {
            if (response.IsSuccessStatusCode)
                return response;
            response.Dispose();
            return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest) { RequestMessage = request, Content = new ByteArrayContent([]) };
        }
    }
}
