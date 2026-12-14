using System.Text;

namespace Protostar.Cli.Acceptance.Support;

/// <summary>One span read from an OTLP/HTTP protobuf trace export.</summary>
/// <param name="Export">Which export (in the order received) it came in.</param>
/// <param name="TraceId">The trace id, lower-case hex.</param>
/// <param name="SpanId">The span id, lower-case hex.</param>
/// <param name="ParentSpanId">The parent's span id, lower-case hex, or empty for a root.</param>
/// <param name="Name">The span's name.</param>
/// <param name="Attributes">Its string and integer attributes, as text.</param>
public sealed record OtlpSpan(int Export, string TraceId, string SpanId, string ParentSpanId, string Name, IReadOnlyDictionary<string, string> Attributes);

/// <summary>Reads the spans out of OTLP trace exports: just enough of the protobuf wire format for trace, parent and name.</summary>
/// <remarks>
/// <c>ExportTraceServiceRequest.resource_spans</c> (1) holds <c>scope_spans</c> (2), which holds <c>spans</c> (2). A span's
/// <c>trace_id</c> is field 1, <c>span_id</c> 2, <c>parent_span_id</c> 4, <c>name</c> 5 and <c>attributes</c> 9, each a
/// <c>KeyValue</c> of <c>key</c> (1) and an <c>AnyValue</c> (2) whose <c>string_value</c> is 1 and <c>int_value</c> 3.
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

    private static OtlpSpan Span(int export, byte[] body)
    {
        string traceId = "", spanId = "", parent = "", name = "";
        var attributes = new Dictionary<string, string>();
        foreach (var field in Fields(body))
        {
            switch (field.Number)
            {
                case 1: traceId = Convert.ToHexStringLower(field.Bytes); break;
                case 2: spanId = Convert.ToHexStringLower(field.Bytes); break;
                case 4: parent = Convert.ToHexStringLower(field.Bytes); break;
                case 5: name = Encoding.UTF8.GetString(field.Bytes); break;
                case 9:
                    var key = "";
                    string? value = null;
                    foreach (var kv in Fields(field.Bytes))
                    {
                        if (kv.Number == 1)
                            key = Encoding.UTF8.GetString(kv.Bytes);
                        else if (kv.Number == 2)
                            foreach (var any in Fields(kv.Bytes))
                                value = any.Number switch
                                {
                                    1 => Encoding.UTF8.GetString(any.Bytes),
                                    3 => any.Varint.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                    _ => value,
                                };
                    }

                    if (value is not null)
                        attributes[key] = value;
                    break;
            }
        }

        return new OtlpSpan(export, traceId, spanId, parent, name, attributes);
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
