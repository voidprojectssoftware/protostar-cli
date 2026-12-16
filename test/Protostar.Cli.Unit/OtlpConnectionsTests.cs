using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenTelemetry.Exporter;
using Protostar.Cli.Infrastructure;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The connections a hook's probe and both exporters share (cli#302): warmed by the probe, closed once.</summary>
/// <remarks>
/// Alone, not beside other tests: a session shuts its providers down on the thread pool, and on a loaded Windows runner
/// other tests blocking pool threads kept the flush from starting within its deadline.
/// </remarks>
[Collection(nameof(OtlpConnectionsTests))]
public sealed class OtlpConnectionsTests
{
    [Fact]
    public void The_connections_are_closed_exactly_once_however_many_clients_and_threads_let_go_of_them()
    {
        var pool = new CountingHandler();
        var connections = new OtlpConnections(() => pool, TimeSpan.FromMilliseconds(300));
        var clients = Enumerable.Range(0, 3).Select(_ => connections.Client()).ToList();

        // What a session does at exit: the exporters let go of their clients and the session closes the connections,
        // on several threads at once.
        Parallel.For(0, 32, i =>
        {
            clients[i % clients.Count].Dispose();
            connections.Dispose();
        });

        Assert.Equal(1, pool.Disposed);
    }

    [Fact]
    public void Disposing_a_client_leaves_the_shared_connections_open()
    {
        var pool = new CountingHandler();
        var connections = new OtlpConnections(() => pool, TimeSpan.FromMilliseconds(300));

        connections.Client().Dispose();
        connections.Client().Dispose();

        Assert.Equal(0, pool.Disposed);
    }

    [Fact]
    public void Connections_never_used_are_never_made()
    {
        var made = 0;
        var connections = new OtlpConnections(() => { made++; return new CountingHandler(); }, TimeSpan.FromMilliseconds(300));

        connections.Dispose();

        Assert.Equal(0, made);
        Assert.Throws<ObjectDisposedException>(connections.Client);
    }

    [Fact]
    public async Task A_probe_over_closed_connections_says_not_answered_and_throws_nothing()
    {
        await using var receiver = await Receiver.Start();
        var connections = new OtlpConnections(TimeSpan.FromSeconds(2));
        connections.Client().Dispose();
        connections.Dispose();

        // An ObjectDisposedException inside is the probe's to catch: nothing reaches the person running the hook.
        var answered = await Task.Run(() => TelemetryPipeline.Probe(connections, new TelemetryEndpoint(receiver.Url, false)));

        Assert.False(answered);
    }

    [Fact]
    public async Task A_hook_sends_its_span_over_the_connection_its_probe_opened_and_closes_it_once()
    {
        await using var receiver = await Receiver.Start();
        var pool = new CountingHandler(UntracedHttp.Connections());
        var deadline = TimeSpan.FromSeconds(2);
        var session = TelemetryPipeline.Start(new TelemetryEndpoint(receiver.Url, false), deadline, hasRoot: true, isHook: true,
            OtlpExportProtocol.HttpProtobuf, new OtlpConnections(() => pool, deadline));
        session.Begin();
        session.CommandIs("capture");
        await receiver.WaitFor(r => r.Path == "/v1/traces" && r.Bytes == 0);
        session.Ended(0);

        var thrown = Record.Exception(session.Dispose);

        Assert.Null(thrown);
        Assert.Contains(receiver.Requests, r => r.Path == "/v1/traces" && r.Bytes > 0);
        Assert.Equal(1, receiver.Connections);
        Assert.Equal(1, pool.Disposed);
    }

    [Fact]
    public async Task A_probe_waits_for_a_collector_that_answers_after_the_deadline()
    {
        // cli#302: on a loaded Windows runner the probe's connection was made 300 to 650 ms after it was asked. A probe
        // that gave up at the deadline counted the collector as gone, and the hook dropped its span at exit; one still
        // pending gets half a deadline from exit (CliTelemetryTests), which on that runner was enough.
        var deadline = TimeSpan.FromMilliseconds(300);
        await using var receiver = await Receiver.Start(holdTheProbe: true);
        var asking = Task.Run(() => TelemetryPipeline.Probe(new OtlpConnections(deadline), new TelemetryEndpoint(receiver.Url, false)));

        await Task.Delay(deadline * 3);
        Assert.False(asking.IsCompleted, "The probe gave up while the collector was still there.");
        receiver.AnswerTheProbe();

        Assert.True(await asking.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task With_telemetry_on_an_untraced_request_carries_no_traceparent_and_a_registry_request_does()
    {
        // cli#320: the HttpClient instrumentation injected traceparent itself, before its filter ran, so the no-output
        // propagator on UntracedHttp's connections did not stop it, and requests sent through UntracedHttp (sign-in,
        // GitHub, the exporters' and probe's own) carried the trace of whatever span was current.
        await using var receiver = await Receiver.Start();
        var deadline = TimeSpan.FromSeconds(2);
        var connections = new OtlpConnections(deadline);
        using var session = TelemetryPipeline.Start(new TelemetryEndpoint(receiver.Url, false), deadline, hasRoot: true, isHook: false,
            OtlpExportProtocol.HttpProtobuf, connections);
        session.Begin();
        var root = Activity.Current;
        Assert.NotNull(root);

        using (var untraced = connections.Client())
            (await untraced.GetAsync(new Uri(receiver.Url, "/untraced"))).Dispose();
        using (var own = new HttpClient(UntracedHttp.Handler()))
            (await own.GetAsync(new Uri(receiver.Url, "/untraced-own"))).Dispose();

        // RegistryApi's client: no UntracedHttp, so it carries the current trace.
        using (var registry = new HttpClient(new HttpClientHandler()))
            (await registry.GetAsync(new Uri(receiver.Url, "/registry"))).Dispose();
        session.Ended(0);

        Assert.Null(Assert.Single(receiver.Requests, r => r.Path == "/untraced").Traceparent);
        Assert.Null(Assert.Single(receiver.Requests, r => r.Path == "/untraced-own").Traceparent);
        var traced = Assert.Single(receiver.Requests, r => r.Path == "/registry").Traceparent;
        Assert.NotNull(traced);
        Assert.Equal(root.TraceId.ToHexString(), traced.Split('-')[1]);
    }

    // Counts how many times it is disposed, passing requests on to a real pool when it has one.
    private sealed class CountingHandler : DelegatingHandler
    {
        private int _disposed;

        public CountingHandler(HttpMessageHandler? inner = null)
            : base(inner ?? new SocketsHttpHandler())
        {
        }

        public int Disposed => Volatile.Read(ref _disposed);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Interlocked.Increment(ref _disposed);
            base.Dispose(disposing);
        }
    }

    // A collector that answers every request 200 and keeps each connection open, recording what came over which (and
    // each request's traceparent). It runs
    // on threads of its own, with blocking reads, so a test host whose thread pool is busy (a loaded Windows runner, other
    // tests in parallel) cannot keep it from answering: the exporter's flush would then wait out its deadline for it.
    private sealed class Receiver : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly ConcurrentQueue<(string Path, int Bytes, string? Traceparent)> _requests = new();
        private readonly ConcurrentBag<TcpClient> _clients = [];
        private readonly ManualResetEventSlim _probeAnswered = new();
        private bool _holdTheProbe;
        private int _connections;

        public Uri Url => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

        public int Connections => Volatile.Read(ref _connections);

        public IReadOnlyCollection<(string Path, int Bytes, string? Traceparent)> Requests => _requests.ToArray();

        /// <param name="holdTheProbe">Whether the answer to an empty export (the probe) waits for <see cref="AnswerTheProbe"/>.</param>
        public static Task<Receiver> Start(bool holdTheProbe = false)
        {
            var receiver = new Receiver { _holdTheProbe = holdTheProbe };
            receiver._listener.Start();
            new Thread(receiver.Accept) { IsBackground = true, Name = "test OTLP receiver" }.Start();
            return Task.FromResult(receiver);
        }

        public void AnswerTheProbe() => _probeAnswered.Set();

        public async Task WaitFor(Func<(string Path, int Bytes, string? Traceparent), bool> request)
        {
            var waited = Stopwatch.StartNew();
            while (!_requests.Any(request))
            {
                Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10), "The receiver was not sent the request.");
                await Task.Delay(10);
            }
        }

        public ValueTask DisposeAsync()
        {
            _listener.Stop();
            _probeAnswered.Set();
            foreach (var client in _clients)
                client.Dispose();
            return ValueTask.CompletedTask;
        }

        private void Accept()
        {
            try
            {
                while (true)
                {
                    var client = _listener.AcceptTcpClient();
                    _clients.Add(client);
                    Interlocked.Increment(ref _connections);
                    new Thread(() => Serve(client)) { IsBackground = true, Name = "test OTLP connection" }.Start();
                }
            }
            catch (Exception)
            {
                // Stopped.
            }
        }

        private void Serve(TcpClient client)
        {
            var stream = client.GetStream();
            var buffer = new List<byte>();
            var chunk = new byte[8192];
            try
            {
                while (true)
                {
                    int end;
                    while ((end = HeaderEnd(buffer)) < 0)
                    {
                        var read = stream.Read(chunk);
                        if (read == 0)
                            return;
                        buffer.AddRange(chunk.AsSpan(0, read).ToArray());
                    }

                    var head = Encoding.ASCII.GetString(buffer.GetRange(0, end).ToArray());
                    var lines = head.Split("\r\n");
                    var path = lines[0].Split(' ')[1];
                    var length = lines.Skip(1)
                        .Select(l => l.Split(':', 2))
                        .Where(p => p.Length == 2 && p[0].Trim().Equals("content-length", StringComparison.OrdinalIgnoreCase))
                        .Select(p => int.Parse(p[1].Trim(), System.Globalization.CultureInfo.InvariantCulture))
                        .FirstOrDefault();
                    var traceparent = lines.Skip(1)
                        .Select(l => l.Split(':', 2))
                        .Where(p => p.Length == 2 && p[0].Trim().Equals("traceparent", StringComparison.OrdinalIgnoreCase))
                        .Select(p => p[1].Trim())
                        .FirstOrDefault();
                    buffer.RemoveRange(0, end + 4);
                    while (buffer.Count < length)
                    {
                        var read = stream.Read(chunk);
                        if (read == 0)
                            return;
                        buffer.AddRange(chunk.AsSpan(0, read).ToArray());
                    }

                    buffer.RemoveRange(0, length);
                    if (length == 0 && _holdTheProbe)
                        _probeAnswered.Wait();
                    _requests.Enqueue((path, length, traceparent));
                    stream.Write("HTTP/1.1 200 OK\r\nContent-Type: application/x-protobuf\r\nContent-Length: 0\r\n\r\n"u8);
                }
            }
            catch (Exception)
            {
                // The client went, or the receiver stopped.
            }
        }

        private static int HeaderEnd(List<byte> buffer)
        {
            for (var i = 0; i + 3 < buffer.Count; i++)
            {
                if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                    return i;
            }

            return -1;
        }
    }
}

/// <summary>Runs <see cref="OtlpConnectionsTests"/> with nothing else in parallel.</summary>
[CollectionDefinition(nameof(OtlpConnectionsTests), DisableParallelization = true)]
public sealed class OtlpConnectionsCollection;
