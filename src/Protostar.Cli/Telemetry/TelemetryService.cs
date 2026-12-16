using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Telemetry;

/// <summary>The outcome of <c>protostar telemetry endpoint</c>: what changed, and the telemetry that results.</summary>
/// <param name="Changed">Whether the config file was written: false when clearing found nothing to clear.</param>
/// <param name="Cleared">Whether the endpoint was removed rather than saved.</param>
/// <param name="Report">The telemetry as it now stands for this process.</param>
internal sealed record TelemetryChange(bool Changed, bool Cleared, TelemetryReport Report);

/// <summary>The outcome of <c>protostar telemetry off</c> or <c>on</c>.</summary>
/// <param name="Changed">Whether the config file was written: false when it was already so.</param>
/// <param name="Off">Whether telemetry was turned off rather than on.</param>
/// <param name="Report">The telemetry as it now stands for this process.</param>
internal sealed record TelemetrySwitch(bool Changed, bool Off, TelemetryReport Report);

/// <summary>The outcome of <c>protostar telemetry test</c>.</summary>
/// <param name="Report">The telemetry the span was sent by.</param>
/// <param name="Result">What sending it came to; <c>null</c> when telemetry is off and nothing was sent.</param>
/// <param name="Deadline">How long it was given.</param>
internal sealed record TelemetryTest(TelemetryReport Report, TelemetryTestResult? Result, TimeSpan Deadline);

/// <summary>Shows, saves and tests where protostar sends telemetry.</summary>
internal interface ITelemetryService
{
    /// <summary>Whether telemetry is on for this process, where it goes, and why, from what this machine already knows.</summary>
    TelemetryReport Report();

    /// <summary>As <see cref="Report"/>, after asking the signed-in registry whether it relays, when its relay is what would be used.</summary>
    /// <remarks>
    /// Only when nothing else is configured and nothing turns telemetry off, and only with a usable sign-in: then
    /// <c>/v1/meta</c> is read (within 3 seconds), which records the answer for every later process, hooks included.
    /// Never throws for a registry that does not answer.
    /// </remarks>
    Task<TelemetryReport> ReportAsync(CancellationToken cancellationToken);

    /// <summary>Saves <c>telemetry.off</c> (<paramref name="off"/> true), or removes it, keeping the endpoint and headers.</summary>
    /// <exception cref="TelemetryConfigException">The config file cannot be read as a JSON object or cannot be written; nothing was changed.</exception>
    TelemetrySwitch Switch(bool off);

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
    /// <summary>How long <see cref="ReportAsync"/> waits for the registry to say whether it relays.</summary>
    private static readonly TimeSpan RelayQuestion = TimeSpan.FromSeconds(3);

    private readonly IRegistryCapabilities _capabilities;

    public TelemetryService(IRegistryCapabilities capabilities) => _capabilities = capabilities;

    /// <inheritdoc />
    public TelemetryReport Report() => TelemetryReport.Current();

    /// <inheritdoc />
    public async Task<TelemetryReport> ReportAsync(CancellationToken cancellationToken)
    {
        var report = Report();
        if (report.Disabled || report.Off || report.Source is TelemetrySource.Environment or TelemetrySource.Setting || report.Saved is not null ||
            report.Notes.Any(n => n.Code == "invalidVariable") || TelemetryRelay.Candidate() is not { } candidate)
            return report;

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(RelayQuestion);
        try
        {
            // Reading /v1/meta records whether it relays (RelayCapabilityCache).
            await _capabilities.RequireAsync(candidate.Registry, bounded.Token);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A registry that does not answer leaves what was known.
        }

        return Report();
    }

    /// <inheritdoc />
    public TelemetrySwitch Switch(bool off) => new(TelemetryConfig.SaveOff(off), off, Report());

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
        var report = await ReportAsync(CancellationToken.None);
        var endpoint = report.On ? CliTelemetry.Current() : null;
        if (endpoint is null)
            return new TelemetryTest(report, null, CliTelemetry.TestDeadline);

        var result = await Task.Run(() => CliTelemetry.SendTest(endpoint));
        return new TelemetryTest(report, result, CliTelemetry.TestDeadline);
    }
}
