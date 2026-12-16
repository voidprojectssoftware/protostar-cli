using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;

namespace Protostar.Cli.Infrastructure;

/// <summary>The <c>telemetry</c> section of <c>config.json</c>: the endpoint and the headers that go with it.</summary>
/// <param name="Endpoint">The value of <c>telemetry.endpoint</c> as written, valid or not; <c>null</c> when there is none.</param>
/// <param name="Headers">The names and values of <c>telemetry.headers</c>; empty when there are none.</param>
/// <param name="Unreadable">Why the file could not be used, to follow its path ("is not valid JSON (line 3)"); <c>null</c> when it was read or is missing.</param>
/// <param name="Off">Whether <c>telemetry.off</c> is <c>true</c> (<c>protostar telemetry off</c>), which sends nothing whatever is configured.</param>
internal sealed record ConfiguredTelemetry(string? Endpoint, IReadOnlyDictionary<string, string> Headers, string? Unreadable = null, bool Off = false)
{
    /// <summary>Nothing configured.</summary>
    public static ConfiguredTelemetry None { get; } = new(null, new Dictionary<string, string>());

    /// <summary>The headers as <c>OTEL_EXPORTER_OTLP_HEADERS</c> writes them, values percent-encoded; <c>null</c> when there are none.</summary>
    /// <remarks>The OTLP exporter splits the list at commas and decodes each value, so a value may hold any character.</remarks>
    public string? HeaderList => Headers.Count == 0
        ? null
        : string.Join(",", Headers.Select(h => $"{h.Key}={Uri.EscapeDataString(h.Value)}"));
}

/// <summary>Reads and writes the <c>telemetry</c> section of protostar's <c>config.json</c>.</summary>
/// <remarks>
/// <para>
/// The file is shared with the default registry (<see cref="DefaultRegistryStore"/>). Reading is lenient, so a missing,
/// unreadable or malformed file means no endpoint and never fails a command. Writing is not: a file that exists but
/// cannot be read as a JSON object is never written over, since that would lose the default registry and anything a
/// newer protostar put there. Every other field is kept.
/// </para>
/// <para>
/// The file can hold a collector's API key in <c>telemetry.headers</c>, so it is written owner-only (0600 on Unix), as the
/// credential store is. Header values are never printed; only their names are.
/// </para>
/// </remarks>
internal static class TelemetryConfig
{
    private const string Section = "telemetry";
    private const string EndpointField = "endpoint";
    private const string HeadersField = "headers";
    private const string OffField = "off";

    /// <summary>The telemetry section of the config file, or <see cref="ConfiguredTelemetry.None"/> when there is no folder for it.</summary>
    public static ConfiguredTelemetry Read()
    {
        try
        {
            return Read(ProtostarPaths.ConfigFile());
        }
        catch (NoConfigDirException)
        {
            return ConfiguredTelemetry.None;
        }
    }

    /// <summary>As <see cref="Read()"/>, from the file at <paramref name="path"/>.</summary>
    /// <param name="path">The config file.</param>
    /// <param name="quick">Skip parsing a file that does not mention <c>"telemetry"</c>, as most hold only the default registry.</param>
    internal static ConfiguredTelemetry Read(string path, bool quick = false)
    {
        string text;
        try
        {
            if (!File.Exists(path))
                return ConfiguredTelemetry.None;
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ConfiguredTelemetry.None with { Unreadable = $"could not be read ({ex.Message})" };
        }

        if (quick && !text.Contains($"\"{Section}\"", StringComparison.Ordinal))
            return ConfiguredTelemetry.None;

        JsonObject? config;
        try
        {
            config = JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException ex)
        {
            return ConfiguredTelemetry.None with { Unreadable = NotJson(ex) };
        }

        if (config is null)
            return ConfiguredTelemetry.None with { Unreadable = "does not hold a JSON object" };
        if (config[Section] is not JsonObject telemetry)
            return ConfiguredTelemetry.None;

        var endpoint = telemetry[EndpointField] is JsonValue value && value.TryGetValue<string>(out var saved) ? saved : null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (telemetry[HeadersField] is JsonObject saidHeaders)
        {
            foreach (var (name, header) in saidHeaders)
            {
                if (header is JsonValue v && v.TryGetValue<string>(out var text2) && ValidHeaderName(name))
                    headers[name] = text2;
            }
        }

        var off = telemetry[OffField] is JsonValue offValue && offValue.TryGetValue<bool>(out var saidOff) && saidOff;
        return new ConfiguredTelemetry(endpoint, headers, Off: off);
    }

    /// <summary>Saves <paramref name="endpoint"/> and <paramref name="headers"/> as the telemetry section, replacing what was there.</summary>
    /// <exception cref="TelemetryConfigException">The file exists but is not a JSON object, or cannot be written.</exception>
    public static void Save(Uri endpoint, IReadOnlyDictionary<string, string> headers) =>
        Change(telemetry =>
        {
            telemetry[EndpointField] = endpoint.OriginalString;
            if (headers.Count == 0)
            {
                telemetry.Remove(HeadersField);
            }
            else
            {
                var saved = new JsonObject();
                foreach (var (name, value) in headers)
                    saved[name] = value;
                telemetry[HeadersField] = saved;
            }

            return true;
        });

    /// <summary>Removes the endpoint and its headers; returns false when there was nothing to remove.</summary>
    /// <exception cref="TelemetryConfigException">The file exists but is not a JSON object, or cannot be written.</exception>
    public static bool Clear() =>
        Change(telemetry =>
        {
            var removed = telemetry.Remove(EndpointField);
            removed |= telemetry.Remove(HeadersField);
            return removed;
        });

    /// <summary>Saves <c>telemetry.off</c> (<paramref name="off"/> true) or removes it; returns false when it was already so.</summary>
    /// <remarks>The endpoint and its headers are kept either way, so <c>protostar telemetry on</c> sends where it did before.</remarks>
    /// <exception cref="TelemetryConfigException">The file exists but is not a JSON object, or cannot be written.</exception>
    public static bool SaveOff(bool off) =>
        Change(telemetry =>
        {
            if (!off)
                return telemetry.Remove(OffField);
            if (telemetry[OffField] is JsonValue value && value.TryGetValue<bool>(out var already) && already)
                return false;
            telemetry[OffField] = true;
            return true;
        });

    // Where the JSON breaks, never the parser's message, which can quote the file (and a header value in it).
    private static string NotJson(JsonException ex) =>
        ex.LineNumber is { } line ? $"is not valid JSON (line {line + 1})" : "is not valid JSON";

    /// <summary>Whether <paramref name="name"/> can be an HTTP header name: a token of letters, digits and <c>!#$%&amp;'*+-.^_`|~</c>.</summary>
    public static bool ValidHeaderName(string name) =>
        name.Length > 0 && name.All(c => c < 128 && (char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c)));

    /// <summary>Whether <paramref name="value"/> can be sent as a header value: no control characters, such as a line break.</summary>
    public static bool ValidHeaderValue(string value) => !value.Any(char.IsControl);

    // Reads the whole file as a JSON object, lets `change` edit the telemetry section, and writes it back owner-only.
    private static bool Change(Func<JsonObject, bool> change)
    {
        var path = ProtostarPaths.ConfigFile();
        JsonObject config;
        try
        {
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path);
                config = (string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text) as JsonObject)
                    ?? throw new TelemetryConfigException($"{path} does not hold a JSON object, so nothing was saved. Fix or remove the file, then try again.");
            }
            else
            {
                config = [];
            }
        }
        catch (JsonException ex)
        {
            throw new TelemetryConfigException($"{path} {NotJson(ex)}, so nothing was saved. Fix or remove the file, then try again.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TelemetryConfigException($"{path} could not be read ({ex.Message}), so nothing was saved.", ex);
        }

        if (config[Section] is not JsonObject telemetry)
        {
            telemetry = [];
            config[Section] = telemetry;
        }

        if (!change(telemetry))
            return false;
        if (telemetry.Count == 0)
            config.Remove(Section);

        try
        {
            var folder = Path.GetDirectoryName(path)!;
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
                OwnerOnly.Restrict(folder, isDirectory: true);
            }

            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            OwnerOnly.Restrict(temp, isDirectory: false);
            FileRetry.Replace(temp, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TelemetryConfigException($"{path} could not be written ({ex.Message}), so nothing was saved.", ex);
        }
    }
}

/// <summary>The telemetry setting could not be saved; the message names the file and says why, and nothing was changed.</summary>
internal sealed class TelemetryConfigException(string message, Exception? inner = null) : Exception(message, inner);
