using System.Text.Json.Nodes;
using Protostar.Cli.Acceptance.Support;
using Protostar.Cli.Registry;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

/// <summary>Steps for the registry's OTLP relay (cli#267): a stub registry that lists <c>otlp-relay</c>, and what it was sent.</summary>
public sealed partial class CliSteps
{
    private const string RelayRequest = "POST /v1/telemetry/v1/";
    private static readonly Guid RegisteredMachine = Guid.Parse("5a1e7c3b-0000-4000-8000-0000000000aa");

    // The scenario's own config folder names the stub as the default registry, as `auth login` leaves it, and holds a
    // current browser sign-in for it with the given token.
    [Given("I am signed in with the token {string} to a registry whose capabilities are {string}")]
    public void GivenSignedInToARegistryWithToken(string token, string capabilities)
    {
        var listed = new JsonArray([.. capabilities.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(c => (JsonNode)JsonValue.Create(c.Trim()))]);
        _registry.Start(new JsonObject { ["service"] = "protostar-registry", ["apiMajors"] = new JsonArray(1), ["capabilities"] = listed }.ToJsonString());
        SignedInWith(token);
    }

    // A release older than 0.14.0 that lists every 0.14.0 capability and the relay besides: refused as outdated (cli#372).
    [Given("I am signed in with the token {string} to a registry that reports version {string} and lists the relay")]
    public void GivenSignedInToAnOutdatedRelay(string token, string version)
    {
        var listed = new JsonArray([.. MinimumRegistry.Capabilities.Append("otlp-relay").Select(c => (JsonNode)JsonValue.Create(c))]);
        _registry.StartAsIs(new JsonObject
        {
            ["service"] = "protostar-registry", ["version"] = version, ["apiMajors"] = new JsonArray(1), ["capabilities"] = listed,
        }.ToJsonString());
        SignedInWith(token);
    }

    private void SignedInWith(string token)
    {
        File.WriteAllText(ConfigFile, new JsonObject { ["registry"] = _registry.Url }.ToJsonString());
        File.WriteAllText(Path.Combine(ConfigFolder, "credentials.json"), new JsonObject
        {
            ["Registries"] = new JsonObject
            {
                [_registry.Url] = new JsonObject
                {
                    ["Registry"] = _registry.Url,
                    ["AccessToken"] = token,
                    ["RefreshToken"] = "refresh",
                    ["ExpiresAtUtc"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
                    ["Login"] = "octocat",
                },
            },
        }.ToJsonString());
        AllowALongExportDeadline();
    }

    [Given("the relay answers {int}")]
    public void GivenTheRelayAnswers(int status) =>
        _registry.Answer(RelayRequest, _ => new StubAnswer(status, status < 400 ? "application/x-protobuf" : "application/problem+json",
            status < 400 ? "" : """{"title":"Refused by the stub relay."}"""));

    [Given("this machine is registered with the registry")]
    public void GivenThisMachineIsRegistered() =>
        File.WriteAllText(Path.Combine(ConfigFolder, "machine.json"), new JsonObject
        {
            ["Id"] = RegisteredMachine.ToString("D"),
            ["Name"] = "relay-test",
            ["RegisteredWith"] = new JsonArray(_registry.Url),
        }.ToJsonString());

    // As the CLI keeps it after reading a /v1/meta that listed otlp-relay, so a scenario can start where a hook would.
    [Given("this machine already knows the registry relays telemetry")]
    public void GivenTheRelayIsKnown() =>
        File.WriteAllText(Path.Combine(ConfigFolder, "telemetry-relay.json"), new JsonObject { ["registries"] = new JsonArray(_registry.Url) }.ToJsonString());

    [Given("the exporter is told to retry in memory")]
    public void GivenTheExporterRetries() => SetTelemetry("OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY", "in_memory");

    [Then("the relay got the span {string}")]
    public async Task ThenTheRelayGotTheSpan(string name)
    {
        var deadline = DateTime.UtcNow + OtlpReceiver.ArrivalBound;
        while (!RelayBodies("traces").Any(b => b.Contains(name, StringComparison.Ordinal)))
        {
            Assert.True(DateTime.UtcNow < deadline, $"The relay got no span '{name}'. Requests: {string.Join("; ", _registry.Requests)}");
            await Task.Delay(100);
        }
    }

    [Then("every request to the relay carried the bearer token {string}")]
    public void ThenEveryRelayRequestCarriedTheToken(string token)
    {
        var relayed = RelayRequests().ToList();
        Assert.NotEmpty(relayed);
        Assert.All(relayed, r => Assert.Equal("Bearer " + token, r.Authorization));
    }

    [Then("every request to the relay named this machine")]
    public void ThenEveryRelayRequestNamedTheMachine() =>
        Assert.All(RelayRequests(), r => Assert.Equal(RegisteredMachine.ToString("D"), r.Machine));

    [Then("no request to the relay named a machine")]
    public void ThenNoRelayRequestNamedAMachine() => Assert.All(RelayRequests(), r => Assert.Null(r.Machine));

    [Then("the relay was sent nothing")]
    public void ThenTheRelayWasSentNothing() => Assert.Empty(RelayRequests());

    // A refused export is dropped, not retried: each signal is sent at most once by a command.
    [Then("the relay was sent each signal at most once")]
    public void ThenEachSignalAtMostOnce()
    {
        Assert.InRange(_registry.Requests.Count(r => r.StartsWith(RelayRequest + "traces ", StringComparison.Ordinal)), 1, 1);
        Assert.InRange(_registry.Requests.Count(r => r.StartsWith(RelayRequest + "logs ", StringComparison.Ordinal)), 0, 1);
    }

    [Then("this machine knows the registry relays telemetry")]
    public void ThenTheRelayIsKnown() =>
        Assert.Contains(_registry.Url, File.ReadAllText(Path.Combine(ConfigFolder, "telemetry-relay.json")), StringComparison.Ordinal);

    [Then("this machine keeps no relay file")]
    public void ThenNoRelayFile() => Assert.False(File.Exists(Path.Combine(ConfigFolder, "telemetry-relay.json")));

    // The relay requests made so far, which later assertions leave out: the run that turns telemetry off still sent its own trace.
    private int _relaySetAside;

    [When("the relay's requests so far are set aside")]
    public void WhenTheRelayRequestsAreSetAside() => _relaySetAside = RelayRequests().Count();

    private static string ConfigFolder => CliRunner.ConfigDirOverride.Value ?? CliRunner.ConfigDir;

    private IEnumerable<(string Line, string? Authorization, string? Machine)> RelayRequests()
    {
        var requests = _registry.Requests;
        var authorizations = _registry.Authorizations;
        var machines = _registry.Machines;
        return requests
            .Select((line, i) => (line, authorizations[i], machines[i]))
            .Where(r => r.line.StartsWith(RelayRequest, StringComparison.Ordinal))
            .Skip(_relaySetAside);
    }

    private IEnumerable<string> RelayBodies(string signal)
    {
        var requests = _registry.Requests;
        var bodies = _registry.Bodies;
        return requests.Select((line, i) => (line, bodies[i])).Where(r => r.line.StartsWith(RelayRequest + signal + " ", StringComparison.Ordinal)).Select(r => r.Item2);
    }
}
