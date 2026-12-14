using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Telemetry;

/// <summary>The outcome of <c>protostar telemetry endpoint</c>: what changed, and the telemetry that results.</summary>
/// <param name="Changed">Whether the config file was written: false when clearing found nothing to clear.</param>
/// <param name="Cleared">Whether the endpoint was removed rather than saved.</param>
/// <param name="Report">The telemetry as it now stands for this process.</param>
internal sealed record TelemetryChange(bool Changed, bool Cleared, TelemetryReport Report);

/// <summary>The outcome of <c>protostar telemetry test</c>.</summary>
/// <param name="Report">The telemetry the span was sent by.</param>
/// <param name="Result">What sending it came to; <c>null</c> when telemetry is off and nothing was sent.</param>
/// <param name="Deadline">How long it was given.</param>
internal sealed record TelemetryTest(TelemetryReport Report, TelemetryTestResult? Result, TimeSpan Deadline);

/// <summary>Shows, saves and tests where protostar sends telemetry.</summary>
internal interface ITelemetryService
{
    /// <summary>Whether telemetry is on for this process, where it goes, and why.</summary>
    TelemetryReport Report();

    /// <summary>Saves <paramref name="endpoint"/> with <paramref name="headers"/> as <c>telemetry.endpoint</c> and <c>telemetry.headers</c>.</summary>
    /// <remarks>The headers replace any saved before; none removes them. The caller has validated both.</remarks>
    /// <exception cref="TelemetryConfigException">The config file cannot be read as a JSON object or cannot be written; nothing was saved.</exception>
    TelemetryChange Save(Uri endpoint, IReadOnlyDictionary<string, string> headers);

    /// <summary>Removes the saved endpoint and its headers.</summary>
    /// <exception cref="TelemetryConfigException">The config file cannot be read as a JSON object or cannot be written; nothing was changed.</exception>
    TelemetryChange Clear();

    /// <summary>Sends one test span where telemetry goes, when it is on, and says whether the collector accepted it.</summary>
    Task<TelemetryTest> TestAsync();
}

/// <summary>Production <see cref="ITelemetryService"/>: this process's environment and <c>config.json</c>.</summary>
internal sealed class TelemetryService : ITelemetryService
{
    /// <inheritdoc />
    public TelemetryReport Report() => TelemetryReport.Current();

    /// <inheritdoc />
    public TelemetryChange Save(Uri endpoint, IReadOnlyDictionary<string, string> headers)
    {
        TelemetryConfig.Save(endpoint, headers);
        return new TelemetryChange(true, false, Report());
    }

    /// <inheritdoc />
    public TelemetryChange Clear() => new(TelemetryConfig.Clear(), true, Report());

    /// <inheritdoc />
    public async Task<TelemetryTest> TestAsync()
    {
        var report = Report();
        var endpoint = report.On ? CliTelemetry.Current() : null;
        if (endpoint is null)
            return new TelemetryTest(report, null, CliTelemetry.TestDeadline);

        var result = await Task.Run(() => CliTelemetry.SendTest(endpoint));
        return new TelemetryTest(report, result, CliTelemetry.TestDeadline);
    }
}
