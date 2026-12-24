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

    // Transcript uploads (cli#418): the uplink they share, the wait each one adds, how many the registry runs at once, and
    // what it saw of them.
    private readonly Lock _uplink = new();
    private double _bytesPerSecond;
    private double _tokens;
    private long _refilledAt;
    private TimeSpan _uploadWait;
    private int _uploadCeiling = int.MaxValue;
    private int _uploadsInFlight;
    private int _peakUploads;
    private int _refusedUploads;
    private long _uploadBytes;
    private long _firstUploadAt;
    private long _lastUploadAt;

    // Transcripts kept byte for byte (registry#343): the bytes of each key, every append's offset and answer, and which append
    // is kept but answered 500, as a reply lost on the way back.
    private Dictionary<string, List<byte>>? _stored;
    private readonly List<(string Key, long Offset, int Length, bool EndsMidLine, int Status)> _appends = [];
    private int _appendsSeen;
    private int _keptButFailed;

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

    /// <summary>
    /// Sends every transcript upload's body over one shared uplink of <paramref name="bytesPerSecond"/> (a token bucket the
    /// readers of all requests draw from), and answers each one <paramref name="wait"/> after its body arrived, as the network's
    /// round trip and the registry's work do.
    /// </summary>
    public void ShapeUploads(double bytesPerSecond, TimeSpan wait)
    {
        _bytesPerSecond = bytesPerSecond;
        _uploadWait = wait;
        _refilledAt = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    /// <summary>Answers a transcript upload with <c>429</c> while <paramref name="ceiling"/> others are running, as a registry at its reserved concurrency does.</summary>
    public void RunUploadsAtMost(int ceiling) => _uploadCeiling = ceiling;

    /// <summary>The most transcript uploads that were being received or answered at once.</summary>
    public int PeakUploads => Volatile.Read(ref _peakUploads);

    /// <summary>How many transcript uploads were answered <c>429</c>.</summary>
    public int RefusedUploads => Volatile.Read(ref _refusedUploads);

    /// <summary>The upload bodies received, in bytes, as sent; and the time from the first upload's start to the last one's answer.</summary>
    public (long Bytes, TimeSpan Took) Uploaded
    {
        get
        {
            lock (_uplink)
                return (_uploadBytes, System.Diagnostics.Stopwatch.GetElapsedTime(_firstUploadAt, _lastUploadAt));
        }
    }

    /// <summary>
    /// Keeps every transcript registered and appended, as a registry does: a registration answers the length held, and an append
    /// at any other offset answers <c>409</c> with it. A chunk that ends in the middle of a line is taken only while <c>/v1/meta</c>
    /// lists <c>mid-line-chunks</c> (registry ADR 0024); otherwise it is refused with <c>400</c>, as every older registry refuses it.
    /// </summary>
    /// <param name="keepButFail">The append, counting from 1, to keep and then answer with <c>500</c>; 0 for none.</param>
    public void KeepTranscripts(int keepButFail = 0)
    {
        _stored = new Dictionary<string, List<byte>>(StringComparer.Ordinal);
        _keptButFailed = keepButFail;
    }

    /// <summary>The bytes kept of the transcript <paramref name="key"/>; empty when none.</summary>
    public byte[] Stored(string key)
    {
        lock (_appends)
            return _stored is not null && _stored.TryGetValue(key, out var bytes) ? [.. bytes] : [];
    }

    /// <summary>Every append <see cref="KeepTranscripts"/> answered: its offset and length, whether it ended mid-line, and the status answered.</summary>
    public IReadOnlyList<(string Key, long Offset, int Length, bool EndsMidLine, int Status)> Appends
    {
        get
        {
            lock (_appends)
                return [.. _appends];
        }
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
                // Latin-1 maps each byte to one character and back, so an upload's binary body survives; the headers are ASCII.
                var reader = new StreamReader(stream, Encoding.Latin1);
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

                // A transcript upload: counted, shaped and perhaps refused (cli#418).
                var upload = requestLine.StartsWith("POST /v1/transcripts/", StringComparison.Ordinal) &&
                    requestLine.Contains("/content?", StringComparison.Ordinal);
                var refused = false;
                if (upload)
                {
                    lock (_uplink)
                    {
                        if (_firstUploadAt == 0)
                            _firstUploadAt = System.Diagnostics.Stopwatch.GetTimestamp();
                        _peakUploads = Math.Max(_peakUploads, ++_uploadsInFlight);
                        // Past its ceiling the registry refuses at once, though the body still comes over the uplink.
                        refused = _uploadsInFlight > _uploadCeiling;
                    }
                }

                try
                {
                    AnswerRead(stream, reader, requestLine, traceparent, authorization, machine, length, chunked, upload, refused);
                }
                finally
                {
                    if (upload)
                    {
                        lock (_uplink)
                        {
                            _uploadsInFlight--;
                            _lastUploadAt = System.Diagnostics.Stopwatch.GetTimestamp();
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
                // A client that went away; nothing to answer.
            }
        }
    }

    private void AnswerRead(
        Stream stream, StreamReader reader, string requestLine, string? traceparent, string? authorization, string? machine, int length,
        bool chunked, bool upload, bool refused)
    {
        // The bodies sent here are ASCII JSON, so the reader that read the headers reads the body too. An upload's
        // body is binary; read as ASCII, each byte is still one character, which is all that is counted.
        var requestBody = chunked ? ReadChunked(reader) : upload ? ReadShaped(reader, length) : Read(reader, length);
        // Every body but an upload's is read as ASCII, as before, so a route sees what it always saw.
        if (!upload)
            requestBody = Encoding.ASCII.GetString(Encoding.Latin1.GetBytes(requestBody));
        if (upload)
        {
            if (refused)
            {
                Interlocked.Increment(ref _refusedUploads);
                stream.Write(Encoding.ASCII.GetBytes("HTTP/1.1 429 Too Many Requests\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                return;
            }

            lock (_uplink)
                _uploadBytes += length;
            if (_uploadWait > TimeSpan.Zero)
                Thread.Sleep(_uploadWait);
        }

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

        if (_stored is not null && KeptTranscript(requestLine, requestBody) is { } kept)
        {
            Write(stream, kept);
            return;
        }

        Func<string, StubAnswer>? route;
        lock (_routes)
            route = _routes.FirstOrDefault(r => requestLine.StartsWith(r.Start, StringComparison.Ordinal)).Answer;
        var isMeta = requestLine.StartsWith("GET /v1/meta ", StringComparison.Ordinal);
        var answer = route?.Invoke(requestBody)
            ?? (isMeta ? new StubAnswer(200, "application/json", _meta)
                : new StubAnswer(500, "application/problem+json", """{"title":"The stub registry answers only /v1/meta."}"""));
        Write(stream, answer);
    }

    private static void Write(Stream stream, StubAnswer answer)
    {
        var body = Encoding.UTF8.GetBytes(answer.Body);
        var head = $"HTTP/1.1 {answer.Status} Stub\r\n" +
                   (answer.Body.Length > 0 ? $"Content-Type: {answer.ContentType}\r\n" : "") +
                   $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        stream.Write(Encoding.ASCII.GetBytes(head));
        stream.Write(body);
    }

    // A transcript's registration or append, answered from what KeepTranscripts kept; null for any other request.
    private StubAnswer? KeptTranscript(string requestLine, string body)
    {
        var target = requestLine.Split(' ')[1];
        if (!target.StartsWith("/v1/transcripts/", StringComparison.Ordinal))
            return null;
        var path = target.Split('?')[0]["/v1/transcripts/".Length..].Split('/');
        if (path.Length < 2)
            return null;
        var key = path[1];

        lock (_appends)
        {
            if (!_stored!.TryGetValue(key, out var bytes))
                _stored[key] = bytes = [];

            if (requestLine.StartsWith("PUT ", StringComparison.Ordinal) && path.Length == 2)
                return Position(200, bytes.Count);
            if (!requestLine.StartsWith("POST ", StringComparison.Ordinal) || path.Length != 3 || path[2] != "content")
                return null;

            var query = System.Web.HttpUtility.ParseQueryString(target.Split('?', 2)[1]);
            var offset = long.Parse(query["offset"]!, System.Globalization.CultureInfo.InvariantCulture);
            using var decompressor = new ZstdSharp.Decompressor();
            var chunk = decompressor.Unwrap(Encoding.Latin1.GetBytes(body)).ToArray();
            var midLine = chunk.Length > 0 && chunk[^1] != (byte)'\n';
            var seen = ++_appendsSeen;

            StubAnswer answer;
            if (offset != bytes.Count)
            {
                answer = new StubAnswer(409, "application/problem+json",
                    $$"""{"title":"The transcript is at another position.","revision":1,"length":{{bytes.Count}}}""");
            }
            else if (midLine && !ListsMidLineChunks())
            {
                answer = new StubAnswer(400, "application/problem+json", """{"title":"A chunk must end at a line boundary (a newline)."}""");
            }
            else
            {
                bytes.AddRange(chunk);
                answer = seen == _keptButFailed
                    ? new StubAnswer(500, "application/problem+json", """{"title":"The reply was lost."}""")
                    : Position(200, bytes.Count);
            }

            _appends.Add((key, offset, chunk.Length, midLine, answer.Status));
            return answer;
        }

        static StubAnswer Position(int status, long length) => new(status, "application/json", $$"""{"revision":1,"length":{{length}}}""");
    }

    private bool ListsMidLineChunks() =>
        JsonNode.Parse(_meta)?["capabilities"] is JsonArray listed && listed.Any(c => c?.GetValue<string>() == "mid-line-chunks");

    // Reads an upload's body through the shared uplink: each piece waits for its bytes in the token bucket.
    private string ReadShaped(StreamReader reader, int length)
    {
        if (_bytesPerSecond <= 0)
            return Read(reader, length);

        var read = new char[Math.Min(length, 32 * 1024)];
        var got = 0;
        while (got < length && reader.Read(read, 0, Math.Min(read.Length, length - got)) is var n and > 0)
        {
            got += n;
            TimeSpan wait;
            lock (_uplink)
            {
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                // A burst of at most 64 KB, so the rate holds over any stretch longer than a few milliseconds.
                _tokens = Math.Min(64 * 1024, _tokens + (System.Diagnostics.Stopwatch.GetElapsedTime(_refilledAt, now).TotalSeconds * _bytesPerSecond));
                _refilledAt = now;
                _tokens -= n;
                wait = _tokens < 0 ? TimeSpan.FromSeconds(-_tokens / _bytesPerSecond) : TimeSpan.Zero;
            }

            if (wait > TimeSpan.Zero)
                Thread.Sleep(wait);
        }

        return "";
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
