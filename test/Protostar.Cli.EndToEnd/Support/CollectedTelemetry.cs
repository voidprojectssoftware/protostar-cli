using System.Diagnostics;
using System.Text.Json;

namespace Protostar.Cli.EndToEnd.Support;

/// <summary>What the collector has written, parsed: the spans and log records of every export so far, from both programs.</summary>
/// <remarks>
/// <para>
/// Copied from the registry's acceptance suite (registry PR #192) until the monorepo. The differences: there is no
/// in-process provider to flush (both programs are other processes, which export on their own), so
/// <see cref="WaitForAsync"/> only polls the file; spans keep their times and resource, because this test compares
/// two programs; and <see cref="Locate"/> can be limited to one service.
/// </para>
/// <para>
/// The file is OTLP JSON, one export request per line. That encoding writes trace and span ids as lowercase hex and
/// enums as numbers (<c>kind: 2</c>, <c>status.code: 2</c>); they are turned into names here and nowhere else. Every
/// scenario of the run exports to the one collector, so scenarios select by their own process id or trace id, never
/// "the last span".
/// </para>
/// </remarks>
public sealed class CollectedTelemetry
{
    /// <summary>How long a scenario waits for what it expects before it asserts on what is there.</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);

    private CollectedTelemetry(string raw, IReadOnlyList<CollectedSpan> spans, IReadOnlyList<CollectedLog> logs)
    {
        Raw = raw;
        Spans = spans;
        Logs = logs;
    }

    /// <summary>The file as the collector wrote it, every value included.</summary>
    public string Raw { get; }

    public IReadOnlyList<CollectedSpan> Spans { get; }

    public IReadOnlyList<CollectedLog> Logs { get; }

    /// <summary>The spans of the trace <paramref name="traceId"/>.</summary>
    public IReadOnlyList<CollectedSpan> Trace(string traceId) =>
        Spans.Where(span => span.TraceId == traceId).ToList();

    /// <summary>The log records written inside the trace <paramref name="traceId"/>.</summary>
    public IReadOnlyList<CollectedLog> LogsOf(string traceId) =>
        Logs.Where(log => log.TraceId == traceId).ToList();

    /// <summary>The root span the CLI process <paramref name="pid"/> made, or <c>null</c> when it has not arrived (or was never sent).</summary>
    public CollectedSpan? RootOf(int pid) =>
        Spans.FirstOrDefault(span => span.Service == "protostar" && span.Scope == "Protostar.Cli"
            && span["process.pid"] == pid.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Every place a string value holds <paramref name="needle"/>, in what <paramref name="service"/> exported, or in everything when it is <c>null</c>.</summary>
    /// <remarks>
    /// Resource and scope attributes, span names, attributes, status messages, events, log bodies and attributes. Each hit
    /// says where it is, so a failing scenario names the service, span and key that leaked.
    /// </remarks>
    public IReadOnlyList<string> Locate(string needle, string? service = null)
    {
        var hits = new List<string>();
        foreach (var line in Lines(Raw))
        {
            using var document = JsonDocument.Parse(line);
            foreach (var signal in new[] { "resourceSpans", "resourceLogs" })
            {
                foreach (var resource in Array(document.RootElement, signal))
                {
                    var name = Attributes(resource.TryGetProperty("resource", out var r) ? r : default).GetValueOrDefault("service.name", "");
                    if (service is null || name == service)
                        Walk(resource, $"{name}.{signal}", needle, hits);
                }
            }
        }

        return hits;
    }

    /// <summary>Reads the collector again and again until <paramref name="until"/> holds or <see cref="Deadline"/> passes.</summary>
    /// <remarks>
    /// The thing itself, not a sleep: the CLI exports at exit, the registry within its short batch delay, and the
    /// collector writes within 100 ms. The deadline only bounds a failure; the caller asserts on what is there.
    /// </remarks>
    public static async Task<CollectedTelemetry> WaitForAsync(Func<CollectedTelemetry, bool> until)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var collected = Parse(await EndToEndStack.ReadCollectedAsync());
            if (until(collected) || deadline.Elapsed > Deadline)
                return collected;
            await Task.Delay(200);
        }
    }

    /// <summary>Parses the collector's file.</summary>
    public static CollectedTelemetry Parse(string raw)
    {
        var spans = new Dictionary<(string, string), CollectedSpan>();
        var logs = new List<CollectedLog>();
        foreach (var line in Lines(raw))
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            foreach (var resourceSpans in Array(root, "resourceSpans"))
            {
                var resource = Attributes(resourceSpans.TryGetProperty("resource", out var r) ? r : default);
                foreach (var scopeSpans in Array(resourceSpans, "scopeSpans"))
                {
                    var scope = scopeSpans.TryGetProperty("scope", out var s) && s.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    foreach (var span in Array(scopeSpans, "spans"))
                    {
                        var parsed = new CollectedSpan(
                            TraceId: Text(span, "traceId"),
                            SpanId: Text(span, "spanId"),
                            ParentSpanId: Text(span, "parentSpanId"),
                            Name: Text(span, "name"),
                            Kind: KindName(span.TryGetProperty("kind", out var kind) ? kind.GetInt32() : 0),
                            Status: StatusName(span.TryGetProperty("status", out var status) && status.TryGetProperty("code", out var code) ? code.GetInt32() : 0),
                            Scope: scope,
                            Start: Nanoseconds(span, "startTimeUnixNano"),
                            End: Nanoseconds(span, "endTimeUnixNano"),
                            Attributes: Attributes(span),
                            Events: Array(span, "events").Select(e => new CollectedEvent(Text(e, "name"), Attributes(e))).ToList(),
                            Resource: resource);
                        spans.TryAdd((parsed.TraceId, parsed.SpanId), parsed);
                    }
                }
            }

            foreach (var resourceLogs in Array(root, "resourceLogs"))
            {
                var resource = Attributes(resourceLogs.TryGetProperty("resource", out var r) ? r : default);
                foreach (var scopeLogs in Array(resourceLogs, "scopeLogs"))
                {
                    foreach (var record in Array(scopeLogs, "logRecords"))
                    {
                        logs.Add(new CollectedLog(
                            Service: resource.GetValueOrDefault("service.name", ""),
                            TraceId: Text(record, "traceId"),
                            SpanId: Text(record, "spanId"),
                            Severity: Text(record, "severityText"),
                            SeverityNumber: record.TryGetProperty("severityNumber", out var number) ? number.GetInt32() : 0,
                            Body: record.TryGetProperty("body", out var body) ? Value(body) : "",
                            Attributes: Attributes(record)));
                    }
                }
            }
        }

        return new CollectedTelemetry(raw, spans.Values.ToList(), logs);
    }

    /// <summary>The complete lines: a read can catch the collector part way through writing the last one.</summary>
    private static IEnumerable<string> Lines(string raw) =>
        raw[..(raw.LastIndexOf('\n') + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().ToList()
            : [];

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    /// <summary>A time in Unix nanoseconds, which OTLP JSON writes as a string.</summary>
    private static ulong Nanoseconds(JsonElement element, string name) =>
        ulong.TryParse(Text(element, name), out var value) ? value : 0;

    private static IReadOnlyDictionary<string, string> Attributes(JsonElement element)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var attribute in Array(element, "attributes"))
            attributes[Text(attribute, "key")] = attribute.TryGetProperty("value", out var value) ? Value(value) : "";
        return attributes;
    }

    /// <summary>An OTLP <c>AnyValue</c> as text: the string, number or bool itself, an array's values joined by commas.</summary>
    private static string Value(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return value.ToString();
        foreach (var property in value.EnumerateObject())
        {
            return property.Name switch
            {
                "arrayValue" => string.Join(",", Array(property.Value, "values").Select(Value)),
                "kvlistValue" => string.Join(",", Array(property.Value, "values").Select(kv => Text(kv, "key") + "=" + (kv.TryGetProperty("value", out var v) ? Value(v) : ""))),
                _ => property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() ?? "" : property.Value.ToString(),
            };
        }

        return "";
    }

    private static void Walk(JsonElement element, string path, string needle, List<string> hits)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                // Name the span, record or attribute a hit is under, not only its JSON path.
                var label = element.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? $"{path}[{name.GetString()}]"
                    : element.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String ? $"{path}[{key.GetString()}]"
                    : path;
                foreach (var property in element.EnumerateObject())
                    Walk(property.Value, label + "." + property.Name, needle, hits);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    Walk(item, path, needle, hits);
                break;
            case JsonValueKind.String:
                if (element.GetString()!.Contains(needle, StringComparison.Ordinal))
                    hits.Add(path);
                break;
        }
    }

    private static string KindName(int kind) => kind switch
    {
        1 => "Internal",
        2 => "Server",
        3 => "Client",
        4 => "Producer",
        5 => "Consumer",
        _ => "Unspecified",
    };

    private static string StatusName(int code) => code switch
    {
        1 => "Ok",
        2 => "Error",
        _ => "Unset",
    };
}

/// <summary>One span as the collector received it. Ids are lowercase hex; <see cref="ParentSpanId"/> is empty for a root.</summary>
public sealed record CollectedSpan(
    string TraceId,
    string SpanId,
    string ParentSpanId,
    string Name,
    string Kind,
    string Status,
    string Scope,
    ulong Start,
    ulong End,
    IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyList<CollectedEvent> Events,
    IReadOnlyDictionary<string, string> Resource)
{
    /// <summary>The attribute <paramref name="key"/>, or <c>null</c>.</summary>
    public string? this[string key] => Attributes.TryGetValue(key, out var value) ? value : null;

    /// <summary>The program that made it: <c>protostar</c> or <c>protostar-registry</c>.</summary>
    public string Service => Resource.GetValueOrDefault("service.name", "");

    /// <summary>Whether it started and ended within <paramref name="parent"/>'s time, which holds only on one clock.</summary>
    public bool Within(CollectedSpan parent) => Start >= parent.Start && End <= parent.End;

    public override string ToString() =>
        $"{Service}: {Name} ({Kind}, {Status}, {Scope}) {SpanId} <- {(ParentSpanId.Length == 0 ? "root" : ParentSpanId)} "
        + string.Join(" ", Attributes.Where(a => a.Key != "db.query.text").Select(a => $"{a.Key}={a.Value}"));
}

/// <summary>One span event, such as <c>exception</c>.</summary>
public sealed record CollectedEvent(string Name, IReadOnlyDictionary<string, string> Attributes);

/// <summary>One log record as the collector received it.</summary>
public sealed record CollectedLog(
    string Service,
    string TraceId,
    string SpanId,
    string Severity,
    int SeverityNumber,
    string Body,
    IReadOnlyDictionary<string, string> Attributes)
{
    public override string ToString() => $"{Service} {Severity} {TraceId}/{SpanId}: {Body}";
}
