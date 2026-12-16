using System.ComponentModel;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Telemetry;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar telemetry</c>: whether telemetry is on, where it goes, and why.</summary>
internal sealed class TelemetryShowCommand : AsyncCommand<TelemetryShowCommand.Settings>
{
    private readonly ITelemetryService _telemetry;

    public TelemetryShowCommand(ITelemetryService telemetry) => _telemetry = telemetry;

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Print one JSON object instead of the report.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        TelemetryPresenter.RenderReport(await _telemetry.ReportAsync(cancellation), settings.Json);
}

/// <summary><c>protostar telemetry off</c> and <c>on</c>: saves or removes <c>telemetry.off</c> in <c>config.json</c>.</summary>
internal abstract class TelemetrySwitchCommand : Command<TelemetrySwitchCommand.Settings>
{
    private readonly ITelemetryService _telemetry;
    private readonly bool _off;

    protected TelemetrySwitchCommand(ITelemetryService telemetry, bool off)
    {
        _telemetry = telemetry;
        _off = off;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Print one JSON object instead of text.")]
        public bool Json { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        try
        {
            return TelemetryPresenter.RenderSwitch(_telemetry.Switch(_off), settings.Json);
        }
        catch (TelemetryConfigException ex)
        {
            return TelemetryPresenter.RenderRefused(TelemetryInput.ConfigUnusable, ex.Message, settings.Json);
        }
    }
}

/// <summary><c>protostar telemetry off</c>: sends nothing from this machine, whatever endpoint or relay is configured.</summary>
internal sealed class TelemetryOffCommand : TelemetrySwitchCommand
{
    public TelemetryOffCommand(ITelemetryService telemetry)
        : base(telemetry, off: true)
    {
    }
}

/// <summary><c>protostar telemetry on</c>: undoes <c>telemetry off</c>.</summary>
internal sealed class TelemetryOnCommand : TelemetrySwitchCommand
{
    public TelemetryOnCommand(ITelemetryService telemetry)
        : base(telemetry, off: false)
    {
    }
}

/// <summary><c>protostar telemetry endpoint</c>: saves or clears <c>telemetry.endpoint</c> and its headers in <c>config.json</c>.</summary>
internal sealed class TelemetryEndpointCommand : Command<TelemetryEndpointCommand.Settings>
{
    private readonly ITelemetryService _telemetry;

    public TelemetryEndpointCommand(ITelemetryService telemetry) => _telemetry = telemetry;

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[URL]")]
        [Description("The OTLP endpoint, such as http://localhost:4318.")]
        public string? Url { get; init; }

        [CommandOption("--clear")]
        [Description("Remove the saved endpoint and its headers.")]
        public bool Clear { get; init; }

        [CommandOption("--header <NAME=VALUE>")]
        [Description("A header to send, such as an API key. Repeatable.")]
        public string[] Headers { get; init; } = [];

        [CommandOption("--json")]
        [Description("Print one JSON object instead of text.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            Clear && Url is not null ? ValidationResult.Error("Give a URL to save, or --clear to remove the saved one, not both.")
            : Clear && Headers.Length > 0 ? ValidationResult.Error("--header goes with a URL to save; --clear removes the headers too.")
            : !Clear && string.IsNullOrWhiteSpace(Url) ? ValidationResult.Error("Give the endpoint's URL, such as http://localhost:4318, or --clear to remove the saved one.")
            : ValidationResult.Success();
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        try
        {
            if (settings.Clear)
                return TelemetryPresenter.RenderChange(_telemetry.Clear(), settings.Json);

            if (TelemetryInput.Check(settings.Url!, settings.Headers, out var endpoint, out var headers) is { } refused)
                return TelemetryPresenter.RenderRefused(refused.Code, refused.Message, settings.Json);

            return TelemetryPresenter.RenderChange(_telemetry.Save(endpoint!, headers), settings.Json);
        }
        catch (TelemetryConfigException ex)
        {
            return TelemetryPresenter.RenderRefused(TelemetryInput.ConfigUnusable, ex.Message, settings.Json);
        }
    }
}

/// <summary><c>protostar telemetry test</c>: sends one span where telemetry goes and says whether the collector accepted it.</summary>
internal sealed class TelemetryTestCommand : AsyncCommand<TelemetryTestCommand.Settings>
{
    private readonly ITelemetryService _telemetry;

    public TelemetryTestCommand(ITelemetryService telemetry) => _telemetry = telemetry;

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Print one JSON object instead of text.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var where = _telemetry.Report().Endpoint ?? "the collector";
        return TelemetryPresenter.RenderTest(
            await Waiting.ForAsync($"Sending a test span to {where}", () => _telemetry.TestAsync()),
            settings.Json);
    }
}
