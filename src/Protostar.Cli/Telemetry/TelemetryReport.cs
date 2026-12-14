using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Telemetry;

/// <summary>Where a telemetry endpoint, or its headers, came from.</summary>
internal enum TelemetrySource
{
    /// <summary>Nowhere: nothing is configured.</summary>
    None,

    /// <summary><c>OTEL_EXPORTER_OTLP_ENDPOINT</c> (and <c>OTEL_EXPORTER_OTLP_HEADERS</c>).</summary>
    Environment,

    /// <summary><c>telemetry.endpoint</c> (and <c>telemetry.headers</c>) in <c>config.json</c>.</summary>
    Setting,
}

/// <summary>Something about the telemetry configuration a person should know, with a stable code for scripts.</summary>
/// <param name="Code">camelCase, stable: <see cref="TelemetryReport"/> lists them.</param>
/// <param name="Message">One or two sentences, for people.</param>
internal sealed record TelemetryNote(string Code, string Message);

/// <summary>Whether telemetry is on, where it goes and why, as <c>protostar telemetry</c> and <c>protostar status</c> explain it.</summary>
/// <remarks>
/// <para>
/// Decided exactly as <see cref="CliTelemetry.Choose"/> decides for every process (a unit test holds the two together),
/// but reading everything, so it can say why a value was not used. It never holds a header value or an endpoint's
/// credentials: only header names, and endpoints as <see cref="Display"/> writes them.
/// </para>
/// <para>
/// Note codes: <c>disabled</c>, <c>invalidVariable</c>, <c>invalidSetting</c>, <c>settingOverridden</c>,
/// <c>settingHeadersUnused</c>, <c>variableHeadersUnused</c>, <c>unsupportedProtocol</c>, <c>configUnreadable</c>.
/// </para>
/// </remarks>
/// <param name="On">Whether this process, and any other with the same environment and config file, sends telemetry.</param>
/// <param name="Disabled">Whether <c>OTEL_SDK_DISABLED</c> is <c>true</c>, which turns it off whatever is configured.</param>
/// <param name="Source">Where the endpoint in use came from; <see cref="TelemetrySource.None"/> when none is valid.</param>
/// <param name="Endpoint">The endpoint in use (or, when disabled, the one that would be), as <see cref="Display"/> writes it.</param>
/// <param name="Protocol"><c>http/protobuf</c> or <c>grpc</c>.</param>
/// <param name="HeaderNames">The names of the headers sent with each export, never their values.</param>
/// <param name="HeadersFrom">Where those headers came from.</param>
/// <param name="Saved">The endpoint saved in <c>config.json</c>, valid or not, as <see cref="Display"/> writes it; <c>null</c> when none.</param>
/// <param name="ConfigFile">The config file, for people.</param>
/// <param name="Notes">What was ignored and why, and anything else worth knowing, in the order to read them.</param>
internal sealed record TelemetryReport(
    bool On, bool Disabled, TelemetrySource Source, string? Endpoint, string Protocol, IReadOnlyList<string> HeaderNames,
    TelemetrySource HeadersFrom, string? Saved, string ConfigFile, IReadOnlyList<TelemetryNote> Notes)
{
    /// <summary>The setting's name in <c>config.json</c>.</summary>
    public const string EndpointSetting = "telemetry.endpoint";

    /// <summary>The headers' setting in <c>config.json</c>.</summary>
    public const string HeadersSetting = "telemetry.headers";

    /// <summary>The standard variable that holds headers for the variable's endpoint.</summary>
    public const string HeadersVariable = "OTEL_EXPORTER_OTLP_HEADERS";

    /// <summary>Explains the telemetry of a process with <paramref name="environment"/> and <paramref name="configured"/>.</summary>
    /// <param name="environment">Reads an environment variable.</param>
    /// <param name="configured">The telemetry section of the config file.</param>
    /// <param name="configFile">The config file's path, for people.</param>
    public static TelemetryReport Explain(Func<string, string?> environment, ConfiguredTelemetry configured, string configFile)
    {
        var notes = new List<TelemetryNote>();
        var disabled = CliTelemetry.IsDisabled(environment);

        if (configured.Unreadable is { } unreadable)
            notes.Add(new("configUnreadable", $"{configFile} {unreadable}, so no telemetry setting is read from it."));

        var variable = environment(CliTelemetry.EndpointVariable);
        var variableSet = !string.IsNullOrWhiteSpace(variable);
        var saved = configured.Endpoint is { } s ? Display(s) : null;

        var source = TelemetrySource.None;
        Uri? endpoint = null;
        if (variableSet)
        {
            endpoint = CliTelemetry.Valid(variable);
            if (endpoint is null)
                notes.Add(new("invalidVariable", $"{CliTelemetry.EndpointVariable} is set, but {Problem(variable!)}, so telemetry is off. It wins over {EndpointSetting} even so: fix it or unset it."));
            else
                source = TelemetrySource.Environment;

            if (configured.Endpoint is not null)
                notes.Add(new("settingOverridden", $"{EndpointSetting} ({saved}) is not used while {CliTelemetry.EndpointVariable} is set: the variable wins. Hooks use the setting unless your harness sets the variable too."));
        }
        else if (configured.Endpoint is { } value)
        {
            endpoint = CliTelemetry.Valid(value);
            if (endpoint is null)
                notes.Add(new("invalidSetting", $"{EndpointSetting} in {configFile} is ignored: {Problem(value)}. Run `protostar telemetry endpoint URL` to replace it."));
            else
                source = TelemetrySource.Setting;
        }

        var headerNames = (IReadOnlyList<string>)[];
        var headersFrom = TelemetrySource.None;
        var variableHeaders = NamesIn(environment(HeadersVariable));
        if (source == TelemetrySource.Environment)
        {
            headerNames = variableHeaders;
            if (configured.Headers.Count > 0)
                notes.Add(new("settingHeadersUnused", $"{HeadersSetting} is not sent: it goes only with {EndpointSetting}, and the variable's endpoint is in use."));
        }
        else if (source == TelemetrySource.Setting)
        {
            headerNames = [.. configured.Headers.Keys.Order(StringComparer.OrdinalIgnoreCase)];
            if (variableHeaders.Count > 0)
                notes.Add(new("variableHeadersUnused", $"{HeadersVariable} is set but not sent: it goes only with {CliTelemetry.EndpointVariable}, and the setting's endpoint is in use."));
        }

        if (headerNames.Count > 0)
            headersFrom = source;

        var protocol = ProtocolOf(environment(CliTelemetry.ProtocolVariable), notes);

        if (disabled)
            notes.Insert(0, new("disabled", $"{CliTelemetry.DisabledVariable} is true, which turns telemetry off whatever is configured."));

        var on = !disabled && endpoint is not null;
        return new TelemetryReport(
            on, disabled, source, endpoint is null ? null : Display(endpoint), protocol, headerNames, headersFrom, saved, configFile, notes);
    }

    /// <summary>Explains this process's telemetry.</summary>
    public static TelemetryReport Current()
    {
        string file;
        try
        {
            file = Auth.ProtostarPaths.ConfigFile();
        }
        catch (Auth.NoConfigDirException)
        {
            file = "config.json";
        }

        return Explain(System.Environment.GetEnvironmentVariable, TelemetryConfig.Read(), CliTable.FromHome(file));
    }

    /// <summary>An endpoint for people and scripts: scheme, host, port and path, never a user name, password or query.</summary>
    /// <remarks>A URL can carry a key in its user info or query string; those parts are written as <c>…</c>, so it is clear something was left out.</remarks>
    public static string Display(Uri endpoint)
    {
        var shown = $"{endpoint.Scheme}://{(endpoint.UserInfo.Length > 0 ? "…@" : "")}{endpoint.Authority}{endpoint.AbsolutePath}";
        if (endpoint.AbsolutePath == "/" && !endpoint.OriginalString.TrimEnd().EndsWith('/') && endpoint.Query.Length == 0)
            shown = shown[..^1];
        return endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0 ? shown + "?…" : shown;
    }

    /// <summary>As <see cref="Display(Uri)"/>, for a value that may not be a URL at all: then it is not shown.</summary>
    public static string Display(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? Display(uri) : "a value that is not a URL";

    /// <summary>Why <paramref name="value"/> is not an endpoint, without repeating it: it may be something pasted by mistake, such as a key.</summary>
    public static string Problem(string value)
    {
        // "/v1/traces" parses as a file URL on Unix, and "collector:4318" as the scheme "collector": both lack http://.
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.IsFile || !value.Contains("://", StringComparison.Ordinal))
            return "it is not an absolute URL, such as http://localhost:4318";
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return uri.Scheme.Length <= 16 && uri.Scheme.All(char.IsAsciiLetterOrDigit)
                ? $"its scheme is {uri.Scheme}, and only http and https can be sent to"
                : "it is not an http or https URL";
        return string.IsNullOrEmpty(uri.Host) ? "it names no host" : "it is not an http or https URL with a host";
    }

    /// <summary>The header names in an <c>OTEL_EXPORTER_OTLP_HEADERS</c> list (<c>name=value,name=value</c>); the values are dropped here.</summary>
    public static IReadOnlyList<string> NamesIn(string? list) =>
        string.IsNullOrWhiteSpace(list)
            ? []
            : [.. list.Split(',')
                .Select(pair => pair.Split('=', 2)[0].Trim())
                .Where(name => name.Length > 0 && TelemetryConfig.ValidHeaderName(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)];

    // As TelemetryPipeline.Protocol decides: grpc when it says so, otherwise http/protobuf.
    private static string ProtocolOf(string? value, List<TelemetryNote> notes)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, "grpc", StringComparison.OrdinalIgnoreCase))
            return "grpc";
        if (!string.IsNullOrEmpty(trimmed) && !string.Equals(trimmed, "http/protobuf", StringComparison.OrdinalIgnoreCase))
            notes.Add(new("unsupportedProtocol", $"{CliTelemetry.ProtocolVariable} is not grpc or http/protobuf, so http/protobuf is used."));
        return "http/protobuf";
    }
}
