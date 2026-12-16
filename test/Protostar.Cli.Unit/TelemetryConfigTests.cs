using Protostar.Cli.Infrastructure;
using Protostar.Cli.Telemetry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Reading the telemetry section of <c>config.json</c>, and checking what <c>telemetry endpoint</c> is given (story 11.8).</summary>
public sealed class TelemetryConfigTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "protostar-telemetry-config-" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void The_section_is_read_with_its_headers()
    {
        File.WriteAllText(_path, """{ "registry": "https://r", "telemetry": { "endpoint": "http://c:4318", "headers": { "x-api-key": "k", "bad name": "x", "n": 1 } } }""");

        var read = TelemetryConfig.Read(_path);

        Assert.Equal("http://c:4318", read.Endpoint);
        Assert.Equal(["x-api-key"], read.Headers.Keys);
        Assert.Null(read.Unreadable);
    }

    [Theory]
    [InlineData("""{ "telemetry": { "off": true } }""", true)]
    [InlineData("""{ "telemetry": { "off": false, "endpoint": "http://c:4318" } }""", false)]
    [InlineData("""{ "telemetry": { "off": "yes" } }""", false)]
    [InlineData("""{ "registry": "https://r" }""", false)]
    public void Telemetry_off_is_read_only_when_it_is_true(string json, bool off)
    {
        File.WriteAllText(_path, json);

        Assert.Equal(off, TelemetryConfig.Read(_path, quick: true).Off);
    }

    [Fact]
    public void A_malformed_file_says_where_and_never_quotes_it()
    {
        File.WriteAllText(_path, "{\n \"telemetry\": { \"headers\": { \"k\": \"SECRET\" ");

        var read = TelemetryConfig.Read(_path);

        Assert.Null(read.Endpoint);
        Assert.StartsWith("is not valid JSON", read.Unreadable);
        Assert.DoesNotContain("SECRET", read.Unreadable);
    }

    [Fact]
    public void Header_values_are_percent_encoded_for_the_exporter()
    {
        var configured = new ConfiguredTelemetry("http://c", new Dictionary<string, string> { ["authorization"] = "Bearer a,b=c" });

        Assert.Equal("authorization=Bearer%20a%2Cb%3Dc", configured.HeaderList);
        Assert.Null(ConfiguredTelemetry.None.HeaderList);
    }

    [Theory]
    [InlineData("http://localhost:4318", null)]
    [InlineData("https://collector.example/otlp", null)]
    [InlineData("collector:4318", "invalid_endpoint")]
    [InlineData("ftp://collector", "invalid_endpoint")]
    [InlineData("", "invalid_endpoint")]
    public void Only_an_absolute_http_or_https_endpoint_is_accepted(string endpoint, string? code)
    {
        Assert.Equal(code, TelemetryInput.Check(endpoint, [], out _, out _)?.Code);
    }

    [Theory]
    [InlineData("x-api-key=VALUE", null)]
    [InlineData("x-api-key=", null)]
    [InlineData("authorization=Bearer a=b", null)]
    [InlineData("SECRET-WITHOUT-NAME", "invalid_header")]
    [InlineData("=SECRET", "invalid_header")]
    [InlineData("bad name=SECRET", "invalid_header")]
    [InlineData("x=SECRET\nline", "invalid_header")]
    public void A_header_is_NAME_equals_VALUE_and_a_refusal_never_repeats_the_value(string header, string? code)
    {
        var refused = TelemetryInput.Check("http://c:4318", [header], out _, out var headers);

        Assert.Equal(code, refused?.Code);
        if (refused is { } r)
            Assert.DoesNotContain("SECRET", r.Message);
        else
            Assert.Single(headers);
    }

    [Fact]
    public void A_repeated_header_name_replaces_the_earlier_one_in_any_case()
    {
        TelemetryInput.Check("http://c:4318", ["X-Key=a", "x-key=b"], out _, out var headers);

        Assert.Equal("b", Assert.Single(headers).Value);
    }
}

/// <summary>A refused command line never repeats a header value or token typed on it (story 11.8).</summary>
public sealed class UsageErrorRedactionTests
{
    [Theory]
    [InlineData("Could not match 'SECRET' with an argument.", "telemetry endpoint http://x --header k SECRET")]
    [InlineData("Run: protostar telemetry endpoint --header k=SECRET http://x", "telemetry --header k=SECRET endpoint http://x")]
    [InlineData("Could not match 'SECRET'.", "telemetry endpoint http://x --header=k=SECRET")]
    [InlineData("Could not match 'SECRET'.", "auth login --token SECRET extra")]
    public void Secret_values_are_written_as_an_ellipsis(string message, string commandLine)
    {
        var args = commandLine.Split(' ');

        Assert.True(Protostar.Cli.Infrastructure.UsageErrors.HoldsSecret(args));
        var redacted = Protostar.Cli.Infrastructure.UsageErrors.Redact(message, args);
        Assert.DoesNotContain("SECRET", redacted);
        Assert.Contains("…", redacted);
    }

    [Fact]
    public void A_command_line_without_them_is_left_alone() =>
        Assert.False(Protostar.Cli.Infrastructure.UsageErrors.HoldsSecret(["telemetry", "endpoint", "http://x"]));
}
