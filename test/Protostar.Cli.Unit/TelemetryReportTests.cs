using Protostar.Cli.Infrastructure;
using Protostar.Cli.Telemetry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>What <c>protostar telemetry</c> explains, and that it never shows a secret (story 11.8).</summary>
public sealed class TelemetryReportTests
{
    private const string File = "~/.protostar/config.json";

    private static Func<string, string?> Env(params (string Name, string Value)[] set) =>
        name => set.FirstOrDefault(v => v.Name == name).Value;

    private static ConfiguredTelemetry Saved(string? endpoint, params (string Name, string Value)[] headers) =>
        new(endpoint, headers.ToDictionary(h => h.Name, h => h.Value, StringComparer.OrdinalIgnoreCase));

    public static TheoryData<string?, string?, string?> Cases => new()
    {
        { null, null, null },
        { "http://a:4318", null, null },
        { null, "http://b:4318", null },
        { "http://a:4318", "http://b:4318", null },
        { "nonsense", "http://b:4318", null },
        { null, "nonsense", null },
        { "http://a:4318", "http://b:4318", "true" },
        { null, "http://b:4318", "TRUE" },
        { "ftp://a", null, "false" },
        { "", "https://b.example/otlp", null },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void It_decides_exactly_as_every_process_decides(string? variable, string? saved, string? disabled)
    {
        var environment = Env(("OTEL_EXPORTER_OTLP_ENDPOINT", variable!), ("OTEL_SDK_DISABLED", disabled!));
        var configured = Saved(saved);

        var report = TelemetryReport.Explain(environment, configured, File);
        var chosen = CliTelemetry.Choose(environment, () => configured);

        Assert.Equal(chosen is not null, report.On);
        if (chosen is not null)
        {
            Assert.Equal(TelemetryReport.Display(chosen.Endpoint), report.Endpoint);
            Assert.Equal(chosen.FromEnvironment ? TelemetrySource.Environment : TelemetrySource.Setting, report.Source);
        }
    }

    [Fact]
    public void The_variable_wins_and_the_setting_is_named_as_unused()
    {
        var report = TelemetryReport.Explain(Env(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://a:4318")), Saved("http://b:4318", ("x-api-key", "secret")), File);

        Assert.Equal(TelemetrySource.Environment, report.Source);
        Assert.Equal("http://b:4318", report.Saved);
        Assert.Equal(["settingOverridden", "settingHeadersUnused"], report.Notes.Select(n => n.Code));
        Assert.Empty(report.HeaderNames);
    }

    [Fact]
    public void Disabled_is_the_first_reason_and_turns_it_off()
    {
        var report = TelemetryReport.Explain(Env(("OTEL_SDK_DISABLED", "true")), Saved("http://b:4318"), File);

        Assert.False(report.On);
        Assert.True(report.Disabled);
        Assert.Equal("disabled", report.Notes[0].Code);
        Assert.Equal("http://b:4318", report.Endpoint);
    }

    [Theory]
    [InlineData("not a url", "it is not an absolute URL")]
    [InlineData("ftp://collector", "its scheme is ftp")]
    [InlineData("collector:4318", "it is not an absolute URL")]
    [InlineData("/v1/traces", "it is not an absolute URL")]
    public void An_invalid_value_is_explained_and_never_repeated(string value, string because)
    {
        var fromVariable = TelemetryReport.Explain(Env(("OTEL_EXPORTER_OTLP_ENDPOINT", value)), ConfiguredTelemetry.None, File);
        var fromSetting = TelemetryReport.Explain(Env(), Saved(value), File);

        Assert.Equal("invalidVariable", Assert.Single(fromVariable.Notes).Code);
        Assert.Equal("invalidSetting", Assert.Single(fromSetting.Notes).Code);
        Assert.Contains(because, fromVariable.Notes[0].Message);
        Assert.DoesNotContain(value, fromVariable.Notes[0].Message);
        Assert.DoesNotContain(value, fromSetting.Notes[0].Message);
    }

    [Fact]
    public void Headers_are_names_only_and_from_the_endpoints_own_source()
    {
        var fromSetting = TelemetryReport.Explain(
            Env(("OTEL_EXPORTER_OTLP_HEADERS", "x-env=ENV-SECRET")), Saved("http://b:4318", ("x-api-key", "SETTING-SECRET"), ("X-Tenant", "acme")), File);
        var fromVariable = TelemetryReport.Explain(
            Env(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://a:4318"), ("OTEL_EXPORTER_OTLP_HEADERS", "authorization=Bearer%20ENV-SECRET, x-tenant = acme")), ConfiguredTelemetry.None, File);

        Assert.Equal(["x-api-key", "X-Tenant"], fromSetting.HeaderNames);
        Assert.Equal(TelemetrySource.Setting, fromSetting.HeadersFrom);
        Assert.Contains(fromSetting.Notes, n => n.Code == "variableHeadersUnused");
        Assert.Equal(["authorization", "x-tenant"], fromVariable.HeaderNames);

        var everything = string.Join("\n", new[] { fromSetting, fromVariable }.SelectMany(r =>
            r.HeaderNames.Concat(r.Notes.Select(n => n.Message)).Append(r.Endpoint ?? "").Append(TelemetryPresenter.ToJson(r).ToJsonString())));
        Assert.DoesNotContain("SECRET", everything);
    }

    [Theory]
    [InlineData("http://localhost:4318", "http://localhost:4318")]
    [InlineData("http://localhost:4318/", "http://localhost:4318/")]
    [InlineData("https://collector.example/otlp", "https://collector.example/otlp")]
    [InlineData("https://user:pass@collector.example/otlp", "https://…@collector.example/otlp")]
    [InlineData("https://collector.example/otlp?key=abc", "https://collector.example/otlp?…")]
    public void An_endpoint_is_shown_without_credentials_or_query(string endpoint, string shown)
    {
        Assert.Equal(shown, TelemetryReport.Display(new Uri(endpoint)));
    }

    [Theory]
    [InlineData(null, "http/protobuf", false)]
    [InlineData("grpc", "grpc", false)]
    [InlineData("http/protobuf", "http/protobuf", false)]
    [InlineData("http/json", "http/protobuf", true)]
    public void The_protocol_is_the_one_the_pipeline_uses(string? variable, string protocol, bool noted)
    {
        var report = TelemetryReport.Explain(Env(("OTEL_EXPORTER_OTLP_PROTOCOL", variable!)), Saved("http://b:4318"), File);

        Assert.Equal(protocol, report.Protocol);
        Assert.Equal(noted, report.Notes.Any(n => n.Code == "unsupportedProtocol"));
        Assert.Equal(protocol == "grpc", TelemetryPipeline.Protocol(variable) == OpenTelemetry.Exporter.OtlpExportProtocol.Grpc);
    }
}
