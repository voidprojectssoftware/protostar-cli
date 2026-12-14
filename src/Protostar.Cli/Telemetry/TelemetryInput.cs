using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Telemetry;

/// <summary>What <c>protostar telemetry endpoint</c> was given, checked before anything is saved.</summary>
internal static class TelemetryInput
{
    /// <summary>The <c>--json</c> error code of an endpoint that is not an absolute http or https URL.</summary>
    public const string InvalidEndpoint = "invalid_endpoint";

    /// <summary>The <c>--json</c> error code of a <c>--header</c> that is not <c>NAME=VALUE</c> with a valid name and value.</summary>
    public const string InvalidHeader = "invalid_header";

    /// <summary>The <c>--json</c> error code of a config file that could not be read or written.</summary>
    public const string ConfigUnusable = "config_unusable";

    /// <summary>Checks <paramref name="endpoint"/> and <paramref name="headers"/>; returns the refusal, or <c>null</c> when both are good.</summary>
    /// <param name="endpoint">The URL given.</param>
    /// <param name="headers">Each <c>--header</c>, <c>NAME=VALUE</c>.</param>
    /// <param name="uri">The endpoint, when it is good.</param>
    /// <param name="parsed">The headers by name, the last of a repeated name winning, when all are good.</param>
    /// <remarks>Messages never repeat what was given: an endpoint pasted in the wrong place may be a key, and a header's value is one.</remarks>
    public static (string Code, string Message)? Check(
        string endpoint, IReadOnlyList<string> headers, out Uri? uri, out IReadOnlyDictionary<string, string> parsed)
    {
        parsed = new Dictionary<string, string>();
        uri = CliTelemetry.Valid(endpoint);
        if (uri is null)
            return (InvalidEndpoint, $"That endpoint cannot be used: {TelemetryReport.Problem(endpoint)}. Nothing was saved.");

        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in headers)
        {
            var equals = header.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
                return (InvalidHeader, "Each --header is NAME=VALUE, such as --header x-api-key=VALUE. Nothing was saved.");

            var name = header[..equals].Trim();
            var value = header[(equals + 1)..];
            if (!TelemetryConfig.ValidHeaderName(name))
                return (InvalidHeader, "A --header name may hold only letters, digits and !#$%&'*+-.^_`|~. Nothing was saved.");
            if (!TelemetryConfig.ValidHeaderValue(value))
                return (InvalidHeader, $"The value of --header {name} holds a control character, such as a line break. Nothing was saved.");

            // Keep the name as the user wrote it; a repeated name, in any case, replaces the earlier one.
            byName.Remove(name);
            byName[name] = value;
        }

        parsed = byName;
        return null;
    }
}
