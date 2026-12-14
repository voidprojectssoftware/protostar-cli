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
    public OtlpConnections(TimeSpan timeout)
        : this(Pool, timeout)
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
        Diag302.Mark("pool-made");
        var pool = UntracedHttp.Connections();
        pool.AllowAutoRedirect = false;
        pool.ConnectCallback = async (context, token) =>
        {
            Diag302.Mark("connect-start");
            var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(context.DnsEndPoint, token).ConfigureAwait(false);
            Diag302.Mark("connect-done");
            return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
        };
        return new Diag302.Timing(pool);
    }
}
