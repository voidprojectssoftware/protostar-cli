using System.Net;
using OpenTelemetry.Exporter;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Telemetry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The registry's OTLP relay (cli#267): when it is used, what is sent to it, and that its token never shows.</summary>
public sealed class TelemetryRelayTests
{
    private const string Token = "protostar_pat_RELAYCANARY0123456789";
    private const string BrowserToken = "eyJhbGciOi.BROWSERCANARY.sig";
    private static readonly Uri Registry = new("https://registry.example");
    private static readonly Guid Machine = Guid.Parse("7f1c2d9e-0000-4000-8000-000000000002");
    private static readonly RelayTarget Target = new(Registry, Token, null);

    private static Func<string, string?> Env(params (string Name, string Value)[] set) =>
        name => set.FirstOrDefault(v => v.Name == name).Value;

    private static Func<ConfiguredTelemetry> Saved(string? endpoint = null, bool off = false) =>
        () => new ConfiguredTelemetry(endpoint, new Dictionary<string, string>(), Off: off);

    [Fact]
    public void With_nothing_configured_the_relay_is_used()
    {
        var chosen = CliTelemetry.Choose(Env(), Saved(), () => Target);

        Assert.NotNull(chosen);
        Assert.True(chosen.Relay);
        Assert.False(chosen.FromEnvironment);
        Assert.Equal(new Uri("https://registry.example/v1/telemetry"), chosen.Endpoint);
    }

    [Fact]
    public void Without_a_relay_it_stays_off()
    {
        Assert.Null(CliTelemetry.Choose(Env(), Saved(), () => null));
        Assert.Null(CliTelemetry.Choose(Env(), Saved()));
    }

    public static TheoryData<string?, string?, string?, bool, string> Order => new()
    {
        // variable, setting, OTEL_SDK_DISABLED, telemetry.off, what wins
        { "http://variable:4318", null, null, false, "variable" },
        { null, "http://setting:4318", null, false, "setting" },
        { "http://variable:4318", "http://setting:4318", null, false, "variable" },
        { "not a url", null, null, false, "off" },
        { null, "not a url", null, false, "off" },
        { null, null, "true", false, "off" },
        { null, null, null, true, "off" },
        { "http://variable:4318", null, null, true, "off" },
        { null, "http://setting:4318", null, true, "off" },
        { null, null, null, false, "relay" },
    };

    [Theory]
    [MemberData(nameof(Order))]
    public void An_endpoint_of_your_own_telemetry_off_and_OTEL_SDK_DISABLED_win_over_the_relay(
        string? variable, string? setting, string? disabled, bool off, string winner)
    {
        var asked = 0;
        var environment = Env(("OTEL_EXPORTER_OTLP_ENDPOINT", variable!), ("OTEL_SDK_DISABLED", disabled!));
        var chosen = CliTelemetry.Choose(environment, Saved(setting, off), () =>
        {
            asked++;
            return Target;
        });

        var actual = chosen is null ? "off" : chosen.Relay ? "relay" : chosen.FromEnvironment ? "variable" : "setting";
        Assert.Equal(winner, actual);
        // The relay is looked for only when nothing else decides, so a configured machine reads no credentials for it.
        Assert.Equal(winner == "relay" ? 1 : 0, asked);

        var report = TelemetryReport.Explain(environment, Saved(setting, off)(), "config.json", () => Target);
        Assert.Equal(chosen is not null, report.On);
        Assert.Equal(winner == "relay", report.Source == TelemetrySource.Relay && report.On);
    }

    [Fact]
    public void Each_signal_goes_to_the_relays_own_route()
    {
        var endpoint = Target.Endpoint;

        Assert.Equal("https://registry.example/v1/telemetry/v1/traces", TelemetryPipeline.SignalEndpoint(endpoint, OtlpExportProtocol.HttpProtobuf, "v1/traces").AbsoluteUri);
        Assert.Equal("https://registry.example/v1/telemetry/v1/logs", TelemetryPipeline.SignalEndpoint(endpoint, OtlpExportProtocol.HttpProtobuf, "v1/logs").AbsoluteUri);
    }

    [Fact]
    public void The_relay_is_sent_http_protobuf_even_when_the_variable_asks_for_grpc()
    {
        var relay = new TelemetryEndpoint(Target.Endpoint, FromEnvironment: false, Target.HeaderList, Relay: true);
        Assert.Equal(OtlpExportProtocol.HttpProtobuf, TelemetryPipeline.ProtocolFor(relay));

        var report = TelemetryReport.Explain(Env(("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc")), ConfiguredTelemetry.None, "config.json", () => Target);
        Assert.Equal("http/protobuf", report.Protocol);
        Assert.Contains(report.Notes, n => n.Code == "relayProtocol");
    }

    [Fact]
    public void An_access_token_is_the_bearer_and_names_no_machine()
    {
        var headers = TelemetryPipeline.HeaderPairs(Target.HeaderList).ToList();

        Assert.Equal([("Authorization", "Bearer " + Token)], headers);
        Assert.Equal(["Authorization"], Target.HeaderNames);
    }

    [Fact]
    public void A_browser_sign_in_on_a_registered_machine_names_the_machine()
    {
        var target = new RelayTarget(Registry, BrowserToken, Machine);

        Assert.Equal([("Authorization", "Bearer " + BrowserToken), ("Protostar-Machine", Machine.ToString("D"))], TelemetryPipeline.HeaderPairs(target.HeaderList).ToList());
        Assert.Equal(["Authorization", "Protostar-Machine"], target.HeaderNames);
    }

    [Fact]
    public void The_token_is_never_in_what_a_relay_or_its_endpoint_prints()
    {
        var target = new RelayTarget(Registry, BrowserToken, Machine);
        var endpoint = new TelemetryEndpoint(target.Endpoint, false, target.HeaderList, Relay: true);

        Assert.DoesNotContain("BROWSERCANARY", target.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("BROWSERCANARY", endpoint.ToString(), StringComparison.Ordinal);

        var report = TelemetryReport.Explain(Env(), ConfiguredTelemetry.None, "config.json", () => target);
        var json = TelemetryPresenter.ToJson(report).ToJsonString();
        Assert.DoesNotContain("BROWSERCANARY", json, StringComparison.Ordinal);
        Assert.DoesNotContain("BROWSERCANARY", TelemetryPresenter.StatusJson(report).ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(TelemetrySource.Relay, report.Source);
        Assert.Equal("https://registry.example/v1/telemetry", report.Endpoint);
        Assert.Equal("https://registry.example", report.Registry);
        Assert.Equal(["Authorization", "Protostar-Machine"], report.HeaderNames);
        Assert.Contains("\"source\":\"relay\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Telemetry_off_is_named_as_the_reason()
    {
        var report = TelemetryReport.Explain(Env(), new ConfiguredTelemetry("http://setting:4318", new Dictionary<string, string>(), Off: true), "config.json", () => Target);

        Assert.False(report.On);
        Assert.True(report.Off);
        Assert.Equal("off", report.Notes[0].Code);
        Assert.Equal("turned off with `protostar telemetry off`", TelemetryPresenter.StatusJson(report)["reason"]!.GetValue<string>());
    }

    [Fact]
    public void PROTOSTAR_TOKEN_wins_over_the_stored_session_and_names_no_machine()
    {
        var target = TelemetryRelay.Token(Registry, " " + Token + " ", () => throw new InvalidOperationException("The store is not read."), _ => Machine);

        Assert.Equal(new RelayTarget(Registry, Token, null), target);
    }

    [Fact]
    public void A_PROTOSTAR_TOKEN_that_is_not_an_access_token_is_no_relay()
    {
        Assert.Null(TelemetryRelay.Token(Registry, "not-a-token", () => Stored(BrowserToken), _ => Machine));
    }

    [Fact]
    public void A_current_browser_sign_in_names_this_machine_only_where_it_is_registered()
    {
        Assert.Equal(new RelayTarget(Registry, BrowserToken, Machine), TelemetryRelay.Token(Registry, null, () => Stored(BrowserToken), _ => Machine));
        Assert.Equal(new RelayTarget(Registry, BrowserToken, null), TelemetryRelay.Token(Registry, null, () => Stored(BrowserToken), _ => null));
    }

    [Fact]
    public void An_expired_sign_in_is_no_relay_and_is_never_refreshed_for_it()
    {
        Assert.Null(TelemetryRelay.Token(Registry, null, () => Stored(BrowserToken, expired: true), _ => Machine));
        Assert.Null(TelemetryRelay.Token(Registry, null, () => null, _ => Machine));
    }

    [Fact]
    public void A_stored_access_token_names_no_machine()
    {
        var stored = Stored(Token) with { IsAccessToken = true };

        Assert.Equal(new RelayTarget(Registry, Token, null), TelemetryRelay.Token(Registry, null, () => stored, _ => Machine));
    }

    [Fact]
    public void A_token_that_cannot_go_in_a_header_is_no_relay()
    {
        Assert.Null(TelemetryRelay.Token(Registry, null, () => Stored("two\nlines"), _ => null));
        Assert.Null(TelemetryRelay.Token(Registry, null, () => Stored(""), _ => null));
    }

    [Theory]
    [InlineData(new[] { "status" }, null)]
    [InlineData(new[] { "status", "--registry", "https://other.example" }, "https://other.example")]
    [InlineData(new[] { "skills", "push", "--registry=https://other.example" }, "https://other.example")]
    [InlineData(new[] { "status", "--registry" }, null)]
    public void The_registry_option_is_read_from_the_command_line(string[] args, string? expected) =>
        Assert.Equal(expected, TelemetryRelay.RegistryOption(args));

    [Fact]
    public void The_cache_holds_only_registries_that_relay_and_is_written_only_when_that_changes()
    {
        var dir = Directory.CreateTempSubdirectory("protostar-relay-").FullName;
        try
        {
            var path = Path.Combine(dir, RelayCapabilityCache.FileName);

            // A registry without the relay never makes the file: an older registry leaves nothing new on disk.
            RelayCapabilityCache.Note(path, "https://old.example", relays: false);
            Assert.False(File.Exists(path));

            RelayCapabilityCache.Note(path, "https://registry.example", relays: true);
            Assert.Equal(["https://registry.example"], RelayCapabilityCache.Read(path));

            var written = File.GetLastWriteTimeUtc(path);
            File.SetLastWriteTimeUtc(path, written.AddMinutes(-5));
            RelayCapabilityCache.Note(path, "https://registry.example", relays: true);
            Assert.Equal(written.AddMinutes(-5), File.GetLastWriteTimeUtc(path));

            // A registry that stops listing it is forgotten, and the file goes with the last one.
            RelayCapabilityCache.Note(path, "https://registry.example", relays: false);
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_malformed_cache_knows_no_relay()
    {
        var dir = Directory.CreateTempSubdirectory("protostar-relay-").FullName;
        try
        {
            var path = Path.Combine(dir, RelayCapabilityCache.FileName);
            File.WriteAllText(path, "{ not json");
            Assert.Empty(RelayCapabilityCache.Read(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Every_refusal_from_the_relay_is_final_so_the_exporter_drops_the_batch(HttpStatusCode status)
    {
        using var connections = new OtlpConnections(() => new OtlpConnections.FinalAnswers(new Answering(status)), TimeSpan.FromSeconds(1));
        using var client = connections.Client();

        using var response = await client.PostAsync("https://registry.example/v1/telemetry/v1/traces", new ByteArrayContent([]));

        // 400 is not one the exporter's optional retry takes, and the Retry-After is gone.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.RetryAfter);
    }

    [Fact]
    public async Task An_accepted_export_passes_through()
    {
        using var connections = new OtlpConnections(() => new OtlpConnections.FinalAnswers(new Answering(HttpStatusCode.Accepted)), TimeSpan.FromSeconds(1));
        using var client = connections.Client();

        using var response = await client.PostAsync("https://registry.example/v1/telemetry/v1/traces", new ByteArrayContent([]));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    private static StoredToken Stored(string accessToken, bool expired = false) => new()
    {
        Registry = "https://registry.example",
        AccessToken = accessToken,
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(expired ? -1 : 1),
    };

    // Answers every request with one status, and a Retry-After as the relay sends with 429 and 503.
    private sealed class Answering(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status) { RequestMessage = request };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return Task.FromResult(response);
        }
    }
}
