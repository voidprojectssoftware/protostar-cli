using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Protostar.Cli.Acceptance.Support;

/// <summary>
/// A loopback OTLP/HTTP endpoint that keeps every export it is sent, or, when black-holed, accepts connections and never
/// answers, as a collector behind a dropped route does. One per scenario.
/// </summary>
/// <remarks>
/// It does not decode protobuf: a span's name, a log's text and the 16 bytes of a trace id appear in an export as they
/// are, so a scenario looks for those. What the exports mean in full is the end-to-end test's job (story 11.9).
/// </remarks>
public sealed class OtlpReceiver : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<(string Path, byte[] Body)> _exports = [];
    private readonly List<TcpClient> _held = [];
    private readonly List<string> _headerLines = [];
    private readonly List<string> _events = [];
    private bool _blackHoled;
    private bool _started;

    /// <summary>The endpoint to give <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>.</summary>
    public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    /// <summary>Each export received: its path (<c>/v1/traces</c>, <c>/v1/logs</c>) and body.</summary>
    public IReadOnlyList<(string Path, byte[] Body)> Exports
    {
        get
        {
            lock (_exports)
                return [.. _exports];
        }
    }

    /// <summary>Starts receiving; <paramref name="blackHoled"/> to accept connections and never read or answer them.</summary>
    public void Start(bool blackHoled = false)
    {
        _blackHoled = blackHoled;
        if (_started)
            return;
        _listener.Start();
        _started = true;
        _ = Task.Run(AcceptAsync);
    }

    /// <summary>How long a scenario waits for an export to arrive before it fails.</summary>
    /// <remarks>
    /// The CLI exports at exit within its deadline, but the receiver can finish reading a request after the process has
    /// gone, and a slow runner (Windows in CI, #282) is slower at both, so a step polls rather than looking once.
    /// </remarks>
    public static readonly TimeSpan ArrivalBound = TimeSpan.FromSeconds(15);

    /// <summary>Waits until any export to <paramref name="path"/> holds <paramref name="bytes"/>, up to <see cref="ArrivalBound"/>.</summary>
    public async Task<bool> WaitForAsync(string path, byte[] bytes)
    {
        var deadline = DateTime.UtcNow + ArrivalBound;
        while (!Holds(path, bytes))
        {
            if (DateTime.UtcNow >= deadline)
                return false;
            await Task.Delay(50);
        }

        return true;
    }

    /// <summary>As <see cref="WaitForAsync(string, byte[])"/>, for <paramref name="text"/> in UTF-8.</summary>
    public Task<bool> WaitForAsync(string path, string text) => WaitForAsync(path, Encoding.UTF8.GetBytes(text));

    /// <summary>Whether any export to <paramref name="path"/> holds <paramref name="bytes"/>.</summary>
    public bool Holds(string path, byte[] bytes) =>
        Exports.Any(e => e.Path == path && e.Body.AsSpan().IndexOf(bytes) >= 0);

    /// <summary>Whether any export to <paramref name="path"/> holds <paramref name="text"/> in UTF-8.</summary>
    public bool Holds(string path, string text) => Holds(path, Encoding.UTF8.GetBytes(text));

    /// <summary>The values every request carried for the header <paramref name="name"/>, in the order received.</summary>
    public IReadOnlyList<string> HeaderValues(string name)
    {
        lock (_exports)
            return [.. _headerLines.Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)).Select(p => p[1].Trim())];
    }

    /// <summary>What happened to each connection, with the time: accepted, each request, and how it closed. For reading a failure by.</summary>
    public IReadOnlyList<string> Events
    {
        get
        {
            lock (_events)
                return [.. _events];
        }
    }

    private void Note(TcpClient client, string what)
    {
        int? port;
        try
        {
            port = (client.Client.RemoteEndPoint as IPEndPoint)?.Port;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            port = null;
        }

        lock (_events)
            _events.Add($"{DateTime.UtcNow:HH:mm:ss.fff} :{port} {what}");
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (SocketException ex) when (!_stop.IsCancellationRequested)
            {
                // An accept can fail for one connection, on Windows for one its client reset before it was accepted
                // (WSAECONNRESET). Ending the loop there stopped every later export from being received, the detached
                // pushes' among them, which went missing in 27 of 250 suite runs on windows-latest before this (cli#282).
                lock (_events)
                    _events.Add($"{DateTime.UtcNow:HH:mm:ss.fff} accept failed: {ex.SocketErrorCode}");
                continue;
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            Note(client, "accepted");
            if (_blackHoled)
            {
                lock (_held)
                    _held.Add(client);
                continue;
            }

            _ = Task.Run(() => ReceiveAsync(client));
        }
    }

    private async Task ReceiveAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var stream = client.GetStream();
                while (await ReadRequestAsync(stream, timeout.Token) is { } read)
                {
                    Note(client, $"{read.Path} {read.Body.Length} bytes");
                    lock (_exports)
                    {
                        _exports.Add((read.Path, read.Body));
                        _headerLines.AddRange(read.Lines.Skip(1));
                    }
                    var head = "HTTP/1.1 200 OK\r\nContent-Type: application/x-protobuf\r\nContent-Length: 0\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head), timeout.Token);
                }
                Note(client, "closed by the exporter");
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
            {
                // The exporter went away, or the connection was open past its 10 s.
                Note(client, $"ended: {ex.GetType().Name}");
            }
        }
    }

    // One HTTP/1.1 request with a Content-Length body; null when the connection closes first. The exporter keeps the
    // connection open between exports, so this is called until it does.
    private static async Task<(string Path, byte[] Body, string[] Lines)?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (!(head.Count >= 4 && head[^4] == '\r' && head[^3] == '\n' && head[^2] == '\r' && head[^1] == '\n'))
        {
            if (await stream.ReadAsync(one, cancellationToken) == 0)
                return null;
            head.Add(one[0]);
        }

        var lines = Encoding.ASCII.GetString([.. head]).Split("\r\n");
        var path = lines[0].Split(' ') is [_, var target, ..] ? target : "";
        var length = lines.Select(l => l.Split(':', 2))
            .Where(p => p.Length == 2 && p[0].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(p => int.Parse(p[1].Trim(), System.Globalization.CultureInfo.InvariantCulture))
            .FirstOrDefault();
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken);
        return (path, body, lines);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        lock (_held)
            foreach (var client in _held)
                client.Dispose();
        _stop.Dispose();
    }
}
