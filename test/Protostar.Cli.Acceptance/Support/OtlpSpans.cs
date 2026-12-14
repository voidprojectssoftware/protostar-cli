using System.Text;

namespace Protostar.Cli.Acceptance.Support;

/// <summary>One span read from an OTLP/HTTP protobuf trace export.</summary>
/// <param name="Export">Which export (in the order received) it came in.</param>
/// <param name="TraceId">The trace id, lower-case hex.</param>
/// <param name="SpanId">The span id, lower-case hex.</param>
/// <param name="ParentSpanId">The parent's span id, lower-case hex, or empty for a root.</param>
/// <param name="Name">The span's name.</param>
/// <param name="Attributes">Its string and integer attributes, as text.</param>
/// <param name="Status">Its status code: 0 Unset, 1 Ok, 2 Error.</param>
public sealed record OtlpSpan(int Export, string TraceId, string SpanId, string ParentSpanId, string Name, IReadOnlyDictionary<string, string> Attributes, int Status = 0)
{
    /// <summary>The OTLP status code for Error.</summary>
    public const int Error = 2;
}

/// <summary>One log record read from an OTLP/HTTP protobuf log export.</summary>
/// <param name="TraceId">The trace id of the span it was written in, lower-case hex, or empty.</param>
/// <param name="SpanId">The span id it was written in, lower-case hex, or empty.</param>
/// <param name="Severity">Its severity number: 9 to 12 Info, 13 to 16 Warn, 17 to 20 Error.</param>
/// <param name="Body">Its body, when a string.</param>
/// <param name="Attributes">Its string and integer attributes, as text.</param>
public sealed record OtlpLogRecord(string TraceId, string SpanId, int Severity, string Body, IReadOnlyDictionary<string, string> Attributes)
{
    /// <summary>Whether it is a Warn record (severity 13 to 16).</summary>
    public bool IsWarning => Severity is >= 13 and <= 16;

    /// <summary>Whether its body or any attribute holds <paramref name="text"/>.</summary>
    public bool Says(string text) =>
        Body.Contains(text, StringComparison.Ordinal) || Attributes.Values.Any(v => v.Contains(text, StringComparison.Ordinal));
}

/// <summary>Reads spans and log records out of OTLP exports: just enough of the protobuf wire format for what the steps check.</summary>
/// <remarks>
/// <para>
/// <c>ExportTraceServiceRequest.resource_spans</c> (1) holds <c>scope_spans</c> (2), which holds <c>spans</c> (2). A span's
/// <c>trace_id</c> is field 1, <c>span_id</c> 2, <c>parent_span_id</c> 4, <c>name</c> 5, <c>attributes</c> 9 and
/// <c>status</c> 15, whose <c>code</c> is 3. Each attribute is a <c>KeyValue</c> of <c>key</c> (1) and an <c>AnyValue</c> (2)
/// whose <c>string_value</c> is 1 and <c>int_value</c> 3.
/// </para>
/// <para>
/// <c>ExportLogsServiceRequest.resource_logs</c> (1) holds <c>scope_logs</c> (2), which holds <c>log_records</c> (2). A record's
/// <c>severity_number</c> is field 2, <c>body</c> 5 (an <c>AnyValue</c>), <c>attributes</c> 6, <c>trace_id</c> 9 and
/// <c>span_id</c> 10.
/// </para>
/// </remarks>
public static class OtlpSpans
{
    /// <summary>Every span in <paramref name="exports"/> sent to <c>/v1/traces</c>.</summary>
    public static IReadOnlyList<OtlpSpan> Read(IReadOnlyList<(string Path, byte[] Body)> exports)
    {
        var spans = new List<OtlpSpan>();
        for (var i = 0; i < exports.Count; i++)
        {
            if (exports[i].Path != "/v1/traces")
                continue;
            foreach (var resource in Fields(exports[i].Body).Where(f => f.Number == 1))
                foreach (var scope in Fields(resource.Bytes).Where(f => f.Number == 2))
                    foreach (var span in Fields(scope.Bytes).Where(f => f.Number == 2))
                        spans.Add(Span(i, span.Bytes));
        }

        return spans;
    }

    /// <summary>Every log record in <paramref name="exports"/> sent to <c>/v1/logs</c>.</summary>
    public static IReadOnlyList<OtlpLogRecord> ReadLogs(IReadOnlyList<(string Path, byte[] Body)> exports)
    {
        var records = new List<OtlpLogRecord>();
        foreach (var export in exports.Where(e => e.Path == "/v1/logs"))
            foreach (var resource in Fields(export.Body).Where(f => f.Number == 1))
                foreach (var scope in Fields(resource.Bytes).Where(f => f.Number == 2))
                    foreach (var record in Fields(scope.Bytes).Where(f => f.Number == 2))
                        records.Add(LogRecord(record.Bytes));

        return records;
    }

    private static OtlpSpan Span(int export, byte[] body)
    {
        string traceId = "", spanId = "", parent = "", name = "";
        var status = 0;
        var attributes = new Dictionary<string, string>();
        foreach (var field in Fields(body))
        {
            switch (field.Number)
            {
                case 1: traceId = Convert.ToHexStringLower(field.Bytes); break;
                case 2: spanId = Convert.ToHexStringLower(field.Bytes); break;
                case 4: parent = Convert.ToHexStringLower(field.Bytes); break;
                case 5: name = Encoding.UTF8.GetString(field.Bytes); break;
                case 9: AddAttribute(field.Bytes, attributes); break;
                case 15:
                    foreach (var part in Fields(field.Bytes).Where(f => f.Number == 3))
                        status = (int)part.Varint;
                    break;
            }
        }

        return new OtlpSpan(export, traceId, spanId, parent, name, attributes, status);
    }

    private static OtlpLogRecord LogRecord(byte[] body)
    {
        string traceId = "", spanId = "", text = "";
        var severity = 0;
        var attributes = new Dictionary<string, string>();
        foreach (var field in Fields(body))
        {
            switch (field.Number)
            {
                case 2: severity = (int)field.Varint; break;
                case 5: text = AnyValue(field.Bytes) ?? ""; break;
                case 6: AddAttribute(field.Bytes, attributes); break;
                case 9: traceId = Convert.ToHexStringLower(field.Bytes); break;
                case 10: spanId = Convert.ToHexStringLower(field.Bytes); break;
            }
        }

        return new OtlpLogRecord(traceId, spanId, severity, text, attributes);
    }

    // A KeyValue: key (1) and an AnyValue (2).
    private static void AddAttribute(byte[] keyValue, Dictionary<string, string> attributes)
    {
        var key = "";
        string? value = null;
        foreach (var kv in Fields(keyValue))
        {
            if (kv.Number == 1)
                key = Encoding.UTF8.GetString(kv.Bytes);
            else if (kv.Number == 2)
                value = AnyValue(kv.Bytes);
        }

        if (value is not null)
            attributes[key] = value;
    }

    // An AnyValue's string_value (1) or int_value (3), as text; null for any other kind.
    private static string? AnyValue(byte[] any)
    {
        string? value = null;
        foreach (var field in Fields(any))
            value = field.Number switch
            {
                1 => Encoding.UTF8.GetString(field.Bytes),
                3 => field.Varint.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => value,
            };
        return value;
    }

    private readonly record struct Field(int Number, byte[] Bytes, long Varint);

    private static IEnumerable<Field> Fields(byte[] buffer)
    {
        var position = 0;
        while (position < buffer.Length)
        {
            var tag = ReadVarint(buffer, ref position);
            var number = (int)(tag >> 3);
            switch ((int)(tag & 7))
            {
                case 0:
                    yield return new Field(number, [], (long)ReadVarint(buffer, ref position));
                    break;
                case 1:
                    position += 8;
                    break;
                case 2:
                    var length = (int)ReadVarint(buffer, ref position);
                    yield return new Field(number, buffer[position..(position + length)], 0);
                    position += length;
                    break;
                case 5:
                    position += 4;
                    break;
                default:
                    throw new InvalidDataException($"Unsupported protobuf wire type in field {number}.");
            }
        }
    }

    private static ulong ReadVarint(byte[] buffer, ref int position)
    {
        ulong value = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = buffer[position++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return value;
        }
    }
}
