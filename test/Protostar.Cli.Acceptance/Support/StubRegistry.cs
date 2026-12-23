using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Acceptance.Support;

/// <summary>
/// A loopback "registry" that answers <c>GET /v1/meta</c> with a chosen document, the routes a scenario adds with
/// <see cref="Answer"/>, and every other request with 500, recording the paths asked for. One per scenario (Reqnroll
/// resolves and disposes it).
/// </summary>
/// <remarks>
/// Plain HTTP over a <see cref="TcpListener"/>, one request per connection (<c>Connection: close</c>), so it needs no
/// certificate and no URL reservation on Windows. Enough to show how a command treats a registry's capabilities
/// without running one. It runs on threads of its own with blocking reads, as the unit tests' OTLP receiver does: on a
/// loaded Windows runner the test host's thread pool can be busy for seconds, and a command with a short deadline, such
/// as the 3 s in which <c>status</c> checks the sign-in, then took the stub for a registry that does not answer (cli#316).
/// </remarks>
public sealed class StubRegistry : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<string> _requests = [];
    private readonly List<string?> _traceparents = [];
    private readonly List<string?> _authorizations = [];
    private readonly List<string?> _machines = [];
    private readonly List<string> _bodies = [];
    private readonly List<(string Start, Func<string, StubAnswer> Answer)> _routes = [];
    private readonly Dictionary<string, int> _throttled = new(StringComparer.Ordinal);
    private string _meta = "{}";
    private bool _started;
    private TimeSpan _firstDelay;
    private int _firstStatus;
    private int _answered;

    /// <summary>The registry's base URL.</summary>
    public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    /// <summary>The request lines received, such as <c>GET /v1/meta HTTP/1.1</c>, in order.</summary>
    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_requests)
                return [.. _requests];
        }
    }

    /// <summary>The <c>traceparent</c> header of each request in <see cref="Requests"/>, or <c>null</c> where it had none.</summary>
    public IReadOnlyList<string?> Traceparents
    {
        get
        {
            lock (_requests)
                return [.. _traceparents];
        }
    }

    /// <summary>The <c>Authorization</c> header of each request in <see cref="Requests"/>, or <c>null</c> where it had none.</summary>
    public IReadOnlyList<string?> Authorizations
    {
        get
        {
            lock (_requests)
                return [.. _authorizations];
        }
    }

    /// <summary>The <c>Protostar-Machine</c> header of each request in <see cref="Requests"/>, or <c>null</c> where it had none.</summary>
    public IReadOnlyList<string?> Machines
    {
        get
        {
            lock (_requests)
                return [.. _machines];
        }
    }

    /// <summary>The body of each request in <see cref="Requests"/>, empty where it had none.</summary>
    public IReadOnlyList<string> Bodies
    {
        get
        {
            lock (_requests)
                return [.. _bodies];
        }
    }

    /// <summary>Answers requests whose line starts with <paramref name="requestStart"/> (<c>POST /mcp </c>) with <paramref name="answer"/> of the body.</summary>
    public void Answer(string requestStart, Func<string, StubAnswer> answer)
    {
        lock (_routes)
            _routes.Add((requestStart, answer));
    }

    /// <summary>Answers the first <paramref name="times"/> requests whose line starts with <paramref name="requestStart"/> with <c>429</c> and no <c>Retry-After</c>, as an AWS Lambda function URL past its reserved concurrency does (cli#412).</summary>
    public void Throttle(string requestStart, int times)
    {
        lock (_throttled)
            _throttled[requestStart] = times;
    }

    /// <summary>Starts answering <c>/v1/meta</c> with <paramref name="meta"/>, as a registry this CLI uses describes itself.</summary>
    /// <remarks>
    /// The CLI refuses a registry older than <see cref="MinimumRegistry"/> (cli#372), so a capability list here is answered with every
    /// capability a 0.14.0 registry lists added, and a missing <c>version</c> as <c>0.14.0</c>. A scenario about an older registry uses
    /// <see cref="StartAsIs"/>.
    /// </remarks>
    public void Start(string meta)
    {
        var current = JsonNode.Parse(meta)!.AsObject();
        if (current["capabilities"] is JsonArray listed)
        {
            var names = listed.Select(c => c!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            foreach (var name in MinimumRegistry.Capabilities.Where(c => !names.Contains(c)))
                listed.Add(name);
        }
        current["version"] ??= MinimumRegistry.Version.ToString();
        StartAsIs(current.ToJsonString());
    }

    /// <summary>Serves <paramref name="limits"/> as <c>/v1/meta</c>'s <c>limits</c>, as a deployment that lowered its upload limits does (registry#254).</summary>
    public void ServeLimits(string limits)
    {
        var current = JsonNode.Parse(_meta)!.AsObject();
        current["limits"] = JsonNode.Parse(limits);
        _meta = current.ToJsonString();
    }

    /// <summary>Answers the first request only after <paramref name="delay"/>, as a registry resuming its database does (registry ADR 0015).</summary>
    public void AnswerFirstAfter(TimeSpan delay) => _firstDelay = delay;

    /// <summary>Answers the first request with <paramref name="status"/> and nothing else, as a front door to a registry still starting does.</summary>
    public void AnswerFirstWith(int status) => _firstStatus = status;

    /// <summary>Starts answering <c>/v1/meta</c> with <paramref name="meta"/> exactly, for a registry this CLI may refuse.</summary>
    public void StartAsIs(string meta)
    {
        _meta = meta;
        if (_started)
            return;
        _listener.Start();
        _started = true;
        new Thread(Accept) { IsBackground = true, Name = "stub registry" }.Start();
    }

    private void Accept()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            new Thread(() => Answer(client)) { IsBackground = true, Name = "stub registry request" }.Start();
        }
    }

    private void Answer(TcpClient client)
    {
        using (client)
        {
            try
            {
                // Blocking reads and writes, each bounded, so no answer waits for the thread pool.
                client.ReceiveTimeout = client.SendTimeout = 10_000;
                var stream = client.GetStream();
                var reader = new StreamReader(stream, Encoding.ASCII);
                var requestLine = reader.ReadLine() ?? "";
                string? traceparent = null;
                string? authorization = null;
                string? machine = null;
                var length = 0;
                var chunked = false;
                while (reader.ReadLine() is { Length: > 0 } header)
                {
                    // Of the headers, the trace context (ADR 0006), the credential, the machine named (registry#206) and the body's length matter here.
                    if (header.StartsWith("traceparent:", StringComparison.OrdinalIgnoreCase))
                        traceparent = header["traceparent:".Length..].Trim();
                    else if (header.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                        authorization = header["Authorization:".Length..].Trim();
                    else if (header.StartsWith("Protostar-Machine:", StringComparison.OrdinalIgnoreCase))
                        machine = header["Protostar-Machine:".Length..].Trim();
                    else if (header.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase))
                        chunked = header.Contains("chunked", StringComparison.OrdinalIgnoreCase);
                    else if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        length = int.Parse(header["Content-Length:".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                }

                // The bodies sent here are ASCII JSON, so the reader that read the headers reads the body too.
                var requestBody = chunked ? ReadChunked(reader) : Read(reader, length);

                lock (_requests)
                {
                    _requests.Add(requestLine);
                    _traceparents.Add(traceparent);
                    _authorizations.Add(authorization);
                    _machines.Add(machine);
                    _bodies.Add(requestBody);
                }

                if (Interlocked.Increment(ref _answered) == 1)
                {
                    if (_firstDelay > TimeSpan.Zero)
                        Thread.Sleep(_firstDelay);
                    if (_firstStatus > 0)
                    {
                        stream.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 {_firstStatus} Stub\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                        return;
                    }
                }

                if (Throttled(requestLine))
                {
                    stream.Write(Encoding.ASCII.GetBytes("HTTP/1.1 429 Too Many Requests\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                    return;
                }

                Func<string, StubAnswer>? route;
                lock (_routes)
                    route = _routes.FirstOrDefault(r => requestLine.StartsWith(r.Start, StringComparison.Ordinal)).Answer;
                var isMeta = requestLine.StartsWith("GET /v1/meta ", StringComparison.Ordinal);
                var answer = route?.Invoke(requestBody)
                    ?? (isMeta ? new StubAnswer(200, "application/json", _meta)
                        : new StubAnswer(500, "application/problem+json", """{"title":"The stub registry answers only /v1/meta."}"""));
                var body = Encoding.UTF8.GetBytes(answer.Body);
                var head = $"HTTP/1.1 {answer.Status} Stub\r\n" +
                           (answer.Body.Length > 0 ? $"Content-Type: {answer.ContentType}\r\n" : "") +
                           $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                stream.Write(Encoding.ASCII.GetBytes(head));
                stream.Write(body);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
                // A client that went away; nothing to answer.
            }
        }
    }

    // Whether this request is one of those Throttle said to refuse, counting it if so.
    private bool Throttled(string requestLine)
    {
        lock (_throttled)
        {
            var start = _throttled.Keys.FirstOrDefault(k => requestLine.StartsWith(k, StringComparison.Ordinal) && _throttled[k] > 0);
            if (start is null)
                return false;
            _throttled[start]--;
            return true;
        }
    }

    private static string Read(StreamReader reader, int length)
    {
        var read = new char[length];
        var got = 0;
        while (got < length && reader.Read(read, got, length - got) is var n and > 0)
            got += n;
        return new string(read, 0, got);
    }

    // A body sent in chunks (RFC 9112 section 7.1), as a client streaming JSON sends it: each chunk's size in hex, then the chunk.
    private static string ReadChunked(StreamReader reader)
    {
        var body = new StringBuilder();
        while (reader.ReadLine() is { } sizeLine)
        {
            var size = int.Parse(sizeLine.Split(';')[0].Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
            if (size == 0)
            {
                while (reader.ReadLine() is { Length: > 0 })
                {
                }
                break;
            }

            body.Append(Read(reader, size));
            reader.ReadLine();
        }

        return body.ToString();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _stop.Dispose();
    }
}

/// <summary>What <see cref="StubRegistry"/> answers a route with.</summary>
public sealed record StubAnswer(int Status, string ContentType, string Body);
