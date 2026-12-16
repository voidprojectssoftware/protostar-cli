using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Protostar.Cli.Acceptance.Support;

/// <summary>
/// A loopback "registry" that answers <c>GET /v1/meta</c> with a chosen document, the routes a scenario adds with
/// <see cref="Answer"/>, and every other request with 500, recording the paths asked for. One per scenario (Reqnroll
/// resolves and disposes it).
/// </summary>
/// <remarks>
/// Plain HTTP over a <see cref="TcpListener"/>, one request per connection (<c>Connection: close</c>), so it needs no
/// certificate and no URL reservation on Windows. Enough to show how a command treats a registry's capabilities
/// without running one.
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
    private string _meta = "{}";
    private bool _started;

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

    /// <summary>Starts answering <c>/v1/meta</c> with <paramref name="meta"/>.</summary>
    public void Start(string meta)
    {
        _meta = meta;
        if (_started)
            return;
        _listener.Start();
        _started = true;
        _ = Task.Run(AcceptAsync);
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
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => AnswerAsync(client));
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var stream = client.GetStream();
                var reader = new StreamReader(stream, Encoding.ASCII);
                var requestLine = await reader.ReadLineAsync(timeout.Token) ?? "";
                string? traceparent = null;
                string? authorization = null;
                string? machine = null;
                var length = 0;
                var chunked = false;
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } header)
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
                var requestBody = chunked ? await ReadChunkedAsync(reader, timeout.Token) : await ReadAsync(reader, length, timeout.Token);

                lock (_requests)
                {
                    _requests.Add(requestLine);
                    _traceparents.Add(traceparent);
                    _authorizations.Add(authorization);
                    _machines.Add(machine);
                    _bodies.Add(requestBody);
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
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), timeout.Token);
                await stream.WriteAsync(body, timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
            {
                // A client that went away; nothing to answer.
            }
        }
    }

    private static async Task<string> ReadAsync(StreamReader reader, int length, CancellationToken cancellationToken)
    {
        var read = new char[length];
        var got = 0;
        while (got < length && await reader.ReadAsync(read.AsMemory(got, length - got), cancellationToken) is var n and > 0)
            got += n;
        return new string(read, 0, got);
    }

    // A body sent in chunks (RFC 9112 section 7.1), as a client streaming JSON sends it: each chunk's size in hex, then the chunk.
    private static async Task<string> ReadChunkedAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var body = new StringBuilder();
        while (await reader.ReadLineAsync(cancellationToken) is { } sizeLine)
        {
            var size = int.Parse(sizeLine.Split(';')[0].Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
            if (size == 0)
            {
                while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 })
                {
                }
                break;
            }

            body.Append(await ReadAsync(reader, size, cancellationToken));
            await reader.ReadLineAsync(cancellationToken);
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
