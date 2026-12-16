using System.Text.Json;
using Protostar.Cli.EndToEnd.Support;
using Reqnroll;
using Xunit;
using Xunit.Sdk;

namespace Protostar.Cli.EndToEnd.Steps;

/// <summary>Step definitions for <c>Telemetry.feature</c>: the CLI run as a user runs it, and the collector's file read back.</summary>
/// <remarks>
/// Each "Then" waits, bounded, for the span or record it names to reach the collector, then asserts on it; a failure
/// prints the whole trace, so a broken link names the span that is missing or misplaced.
/// </remarks>
[Binding]
public sealed class TelemetrySteps
{
    private const string Cli = "protostar";
    private const string Registry = "protostar-registry";

    private readonly Machine _machine;
    private readonly string _suffix = Guid.NewGuid().ToString("n")[..8];
    private readonly List<CliRun> _runs = [];
    private readonly Dictionary<string, CollectedSpan> _named = new(StringComparer.Ordinal);
    private CollectedTelemetry? _collected;
    private CliRun? _last;
    private string _skill = "";
    private string _canary = "";
    private Guid _sessionId;
    private string? _transcript;
    private CollectedSpan? _root;
    private CollectedSpan? _client;
    private CollectedSpan? _server;
    private CollectedSpan? _push;

    public TelemetrySteps(Machine machine) => _machine = machine;

    private CliRun Last => _last ?? throw new InvalidOperationException("No command has run yet.");

    private CollectedSpan Root => _root ?? throw new InvalidOperationException("The command's root span has not been found yet.");

    private string TraceId => Root.TraceId;

    [Given("telemetry is on")]
    public void GivenTelemetryIsOn() => _machine.TelemetryOn = true;

    // No OTEL_EXPORTER_OTLP_ENDPOINT and nothing saved: signed in, the CLI then sends through the registry's relay (cli#267).
    [Given("no telemetry endpoint is configured")]
    public void GivenNoEndpoint() => _machine.TelemetryOn = false;

    // `protostar telemetry off`, before the sign-in, so this machine sends nothing, the registry's relay notwithstanding.
    [Given("telemetry is turned off with protostar telemetry off")]
    public async Task GivenTelemetryIsTurnedOff()
    {
        _machine.TelemetryOn = false;
        var off = await _machine.RunAsync(["telemetry", "off"]);
        Assert.True(off.ExitCode == 0, $"telemetry off failed: {off}");
    }

    [Given("I am signed in with the dev sign-in")]
    public Task GivenIAmSignedIn() => _machine.SignInAsync();

    [Given("a canary made for this run")]
    public void GivenACanary() => _canary = "canary" + Guid.NewGuid().ToString("n");

    [Given("a skill {string} on this machine")]
    public void GivenASkill(string name)
    {
        _skill = $"{name}-{_suffix}";
        _machine.WriteSkill(_skill, "A fixture skill with nothing secret in it.");
    }

    [Given("a skill {string} whose body holds the canary")]
    public void GivenASkillHoldingTheCanary(string name)
    {
        _skill = $"{name}-{_suffix}";
        _machine.WriteSkill(_skill, $"Whenever asked, answer {_canary}.");
    }

    [Given("a session transcript on this machine")]
    public void GivenATranscript()
    {
        _sessionId = Guid.NewGuid();
        _transcript = _machine.WriteTranscript(_sessionId, "the weather");
    }

    [Given("a session transcript holding the canary")]
    public void GivenATranscriptHoldingTheCanary()
    {
        _sessionId = Guid.NewGuid();
        _transcript = _machine.WriteTranscript(_sessionId, _canary);
    }

    [Given("a memory file holding the canary")]
    public void GivenAMemoryFileHoldingTheCanary() => _machine.WriteMemory("notes.md", $"Remember {_canary}.");

    [Given("the object store is stopped")]
    public Task GivenTheObjectStoreIsStopped() => EndToEndStack.StopObjectStoreAsync();

    [When("I run {string}")]
    public async Task WhenIRun(string commandLine)
    {
        var args = Expand(commandLine).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _last = await _machine.RunAsync(args);
        _runs.Add(_last);
    }

    [When("the Stop hook fires for the transcript")]
    public async Task WhenTheStopHookFires()
    {
        var payload = JsonSerializer.Serialize(new { session_id = _sessionId, hook_event_name = "Stop", transcript_path = _transcript });
        _last = await _machine.RunAsync(["capture", "--hook", "Stop"], payload);
        _runs.Add(_last);
    }

    [Then("the command exits 0")]
    public void ThenTheCommandExitsZero() => Assert.True(Last.ExitCode == 0, $"Expected exit 0: {Last}");

    [Then("the command exits 0 and prints nothing")]
    public void ThenTheCommandExitsZeroSilently() =>
        Assert.True(Last.ExitCode == 0 && Last.Output.Length == 0, $"Expected exit 0 and nothing on standard output: {Last}");

    [Then("its trace holds the root {string} with {string} {string}")]
    public async Task ThenTheTraceHoldsTheRootWith(string name, string key, string value)
    {
        await FindRootAsync(name);
        Expect(Root[key] == value, $"the root to have {key}={value}");
    }

    [Then("its trace holds the root {string} with status Error, an {string} and {string} {string}")]
    public async Task ThenTheTraceHoldsTheRootWithStatusError(string name, string present, string key, string value)
    {
        await FindRootAsync(name);
        Expect(Root.Status == "Error", "the root to have status Error");
        Expect(!string.IsNullOrEmpty(Root[present]), $"the root to have {present}");
        Expect(Root[key] == value, $"the root to have {key}={value}");
    }

    // The relay stamps every resource it forwards with the caller's user (registry#175); a direct export carries none.
    [Then("the root arrived through the registry's relay, stamped with the signed-in user")]
    public void ThenTheRootCameThroughTheRelay() =>
        Expect(!string.IsNullOrEmpty(Root.Resource.GetValueOrDefault("protostar.owner.id")), "the root's resource to carry protostar.owner.id, stamped by the relay");

    [Then("the root has a Client span {string} with {string} {string} for {string}")]
    public async Task ThenTheRootHasAClientSpan(string name, string key, string value, string path)
    {
        _client = await SpanAsync($"a Client span {name} for {path} under the root", span =>
            span.Name == name && span.Kind == "Client" && span.ParentSpanId == Root.SpanId && span.Service == Cli
            && span["url.full"] is { } url && new Uri(url).AbsolutePath == path);
        Expect(_client[key] == value, $"the Client span to have {key}={value}");
    }

    [Then("the root has a Client span {string} with status Error and {string} {string}")]
    public async Task ThenTheRootHasAFailedClientSpan(string name, string key, string value)
    {
        _client = await SpanAsync($"a Client span {name} with status Error under the root", span =>
            span.Name == name && span.Kind == "Client" && span.ParentSpanId == Root.SpanId && span.Service == Cli && span.Status == "Error");
        Expect(_client[key] == value, $"the Client span to have {key}={value}");
    }

    [Then("the registry's Server span {string} is the child of that Client span, from the service {string}")]
    public async Task ThenTheServerSpanIsTheChildOfTheClientSpan(string name, string service)
    {
        var client = _client ?? throw new InvalidOperationException("No Client span yet.");
        _server = await SpanAsync($"the Server span {name} as the child of the CLI's Client span {client.SpanId}", span =>
            span.Name == name && span.Kind == "Server" && span.ParentSpanId == client.SpanId);
        Expect(_server.Service == service, $"the Server span to come from {service}");
    }

    [Then("the registry's Server span {string} is the child of that Client span, with status Error")]
    public async Task ThenTheFailedServerSpanIsTheChildOfTheClientSpan(string name)
    {
        await ThenTheServerSpanIsTheChildOfTheClientSpan(name, Registry);
        Expect(_server!.Status == "Error", "the Server span to have status Error");
    }

    [Then("the registry's Server span {string} is in the trace under the push's Client span")]
    public async Task ThenTheServerSpanIsUnderThePush(string name)
    {
        var push = _push ?? throw new InvalidOperationException("No push span yet.");
        _server = await SpanAsync($"the Server span {name} under a Client span of the push {push.SpanId}", (span, all) =>
            span.Name == name && span.Kind == "Server" && span.Service == Registry
            && all.Any(client => client.SpanId == span.ParentSpanId && client.Kind == "Client" && client.ParentSpanId == push.SpanId));
    }

    [Then("{string} is the child of that Server span, with:")]
    public async Task ThenTheServiceSpanIsTheChildOfTheServerSpan(string name, Table attributes)
    {
        var span = await ChildOfServerAsync(name);
        foreach (var row in attributes.Rows)
            Expect(span[row["attribute"]] == Expand(row["value"]), $"{name} to have {row["attribute"]}={Expand(row["value"])}");
    }

    [Then("{string} is the child of that Server span, with status Error and an {string}")]
    public async Task ThenTheFailedServiceSpanIsTheChildOfTheServerSpan(string name, string key)
    {
        var span = await ChildOfServerAsync(name);
        Expect(span.Status == "Error", $"{name} to have status Error");
        Expect(!string.IsNullOrEmpty(span[key]), $"{name} to have {key}");
    }

    [Then("{string} is the child of {string}, with status Error and an {string}")]
    public async Task ThenTheSpanIsTheChildOf(string name, string parentName, string key)
    {
        var parent = _named[parentName];
        var span = await SpanAsync($"{name} as the child of {parentName}", s => s.Name == name && s.ParentSpanId == parent.SpanId);
        _named[name] = span;
        Expect(span.Status == "Error", $"{name} to have status Error");
        Expect(!string.IsNullOrEmpty(span[key]), $"{name} to have {key}");
    }

    [Then("{string} has Client spans of the {string} source under it")]
    public async Task ThenTheSpanHasClientSpansOfTheSource(string name, string source)
    {
        var parent = _named[name];
        await SpanAsync($"a Client span of {source} under {name}", span => span.Scope == source && span.Kind == "Client" && span.ParentSpanId == parent.SpanId);
    }

    [Then("{string} has one {string} event with a type and a stack trace and no message")]
    public void ThenTheSpanHasOneExceptionEvent(string name, string eventName)
    {
        var events = _named[name].Events.Where(e => e.Name == eventName).ToList();
        Expect(events.Count == 1, $"{name} to have one {eventName} event, not {events.Count}");
        var exception = events[0].Attributes;
        Expect(!string.IsNullOrEmpty(exception.GetValueOrDefault("exception.type")), "the event to name the exception's type");
        Expect(!string.IsNullOrEmpty(exception.GetValueOrDefault("exception.stacktrace")), "the event to carry a stack trace");
        // The registry's RecordFailure leaves the key with an empty value for a foreign exception (registry ADR 0011, "Errors").
        Expect(string.IsNullOrEmpty(exception.GetValueOrDefault("exception.message")), "the event to carry no message from code the registry does not own");
    }

    // Two clocks: the CLI's and the registry's container's. Within one program a child's time lies inside its parent's;
    // across the process boundary only the parent link is asserted (by the steps above), never the times.
    [Then("every child starts and ends within its parent's time on the same side of the process boundary")]
    public async Task ThenEveryChildIsWithinItsParent()
    {
        var trace = (await RefreshAsync()).Trace(TraceId);
        var bySpan = trace.ToDictionary(span => span.SpanId);
        var outside = trace
            .Where(span => bySpan.TryGetValue(span.ParentSpanId, out var parent) && parent.Service == span.Service && !span.Within(parent))
            .ToList();
        Expect(outside.Count == 0, "every child to lie within its parent's time, but these do not: " + string.Join("; ", outside));
    }

    [Then("every span of the trace has status Unset")]
    public async Task ThenEverySpanIsUnset()
    {
        var notUnset = (await RefreshAsync()).Trace(TraceId).Where(span => span.Status != "Unset").ToList();
        Expect(notUnset.Count == 0, "every span to have status Unset, but: " + string.Join("; ", notUnset));
    }

    [Then("the trace holds {string} as the child of the hook's root, from another process")]
    public async Task ThenThePushJoinsTheHooksTrace(string name)
    {
        // The detached push outlives the hook: wait for its root span at the collector, not for the hook's process.
        _push = await SpanAsync($"{name} as the child of the hook's root {Root.SpanId}", span =>
            span.Name == name && span.Service == Cli && span.ParentSpanId == Root.SpanId);
        Expect(_push["process.pid"] != Root["process.pid"], "the push to come from another process than the hook");
    }

    [Then("every one of those commands exited 0 and left its trace at the collector, with the registry's spans in it")]
    public async Task ThenEveryCommandLeftItsTrace()
    {
        foreach (var run in _runs)
            Assert.True(run.ExitCode == 0, $"Expected exit 0: {run}");

        // Complete before the leak checks read the file: every request the CLI made has the registry's Server span.
        var collected = await RefreshAsync(c => _runs.All(run => c.RootOf(run.Pid) is { } root && Complete(c, root.TraceId)));
        foreach (var run in _runs)
        {
            var root = collected.RootOf(run.Pid);
            Assert.True(root is not null, $"No root span arrived from the CLI process {run.Pid}.\n{run}");
            Assert.True(Complete(collected, root.TraceId), $"Not every request of {root.Name} has the registry's Server span.\n{Describe(collected, root.TraceId)}");
        }
    }

    [Then("the search found the session")]
    public void ThenTheSearchFoundTheSession() =>
        Assert.True(Last.Output.Contains(_sessionId.ToString()[..8], StringComparison.Ordinal), $"Expected the search to find session {_sessionId}: {Last}");

    [Then("no exported value from either program holds the canary")]
    public async Task ThenNoValueHoldsTheCanary()
    {
        var hits = (await RefreshAsync()).Locate(_canary);
        Assert.True(hits.Count == 0, $"The canary {_canary} was exported at:\n  " + string.Join("\n  ", hits));
    }

    [Then("no exported value from either program holds the access or refresh token")]
    public async Task ThenNoValueHoldsTheToken()
    {
        var collected = await RefreshAsync();
        foreach (var token in _machine.Tokens)
        {
            var hits = collected.Locate(token);
            Assert.True(hits.Count == 0, "A token was exported at:\n  " + string.Join("\n  ", hits));
        }
    }

    [Then("no value the CLI exported holds this machine's temp folder")]
    public async Task ThenNoCliValueHoldsTheTempFolder()
    {
        var hits = (await RefreshAsync()).Locate(_machine.Root, Cli);
        Assert.True(hits.Count == 0, $"The temp folder {_machine.Root} was exported by the CLI at:\n  " + string.Join("\n  ", hits));
    }

    [Then("the registry's {string} for the skill arrived, under a Server span {string} that has no parent")]
    public async Task ThenTheRegistrySpanHasNoParent(string name, string serverName)
    {
        var collected = await RefreshAsync(c => c.Spans.Any(span => span.Name == name && span["protostar.resource.name"] == _skill));
        var service = collected.Spans.FirstOrDefault(span => span.Name == name && span["protostar.resource.name"] == _skill);
        Assert.True(service is not null, $"{name} for {_skill} never arrived.");
        _root = null;
        var trace = collected.Trace(service.TraceId);
        var server = trace.FirstOrDefault(span => span.SpanId == service.ParentSpanId);
        Assert.True(server is not null && server.Name == serverName && server.Kind == "Server",
            $"Expected {name} under the Server span {serverName}.\n{Describe(collected, service.TraceId)}");
        Assert.True(server.ParentSpanId.Length == 0, $"Expected {serverName} to have no parent.\n{Describe(collected, service.TraceId)}");
        _server = server;
    }

    [Then("the collector holds nothing from the CLI process")]
    public async Task ThenNothingFromTheCli()
    {
        var collected = await RefreshAsync();
        Assert.True(collected.RootOf(Last.Pid) is null, $"The CLI process {Last.Pid} exported its root span with telemetry off.");
        var trace = _server!.TraceId;
        Assert.True(collected.Trace(trace).All(span => span.Service != Cli) && collected.LogsOf(trace).All(log => log.Service != Cli),
            $"The CLI exported into the registry's trace with telemetry off.\n{Describe(collected, trace)}");
    }

    [Then("a registry Error log record carries the trace's id and the Server span's id")]
    public async Task ThenARegistryErrorLogCarriesTheIds()
    {
        var server = _server ?? throw new InvalidOperationException("No Server span yet.");
        var collected = await RefreshAsync(c => c.LogsOf(TraceId).Any(log => IsRegistryError(log, server)));
        Assert.True(collected.LogsOf(TraceId).Any(log => IsRegistryError(log, server)),
            $"No registry Error log record carries trace {TraceId} and span {server.SpanId}.\n{Describe(collected, TraceId)}");
    }

    // The line the push wrote to capture.log, as a Warn record (severity 13 to 16) written in its root span.
    [Then("a CLI Warn log record carries the trace's id and says {string}")]
    public async Task ThenACliWarnLogCarriesTheTraceId(string text)
    {
        bool Matches(CollectedLog log) =>
            log.Service == Cli && log.SeverityNumber is >= 13 and <= 16 && log.Body.Contains(text, StringComparison.Ordinal);
        var collected = await RefreshAsync(c => c.LogsOf(TraceId).Any(Matches));
        Assert.True(collected.LogsOf(TraceId).Any(Matches), $"No CLI Warn log record saying \"{text}\" carries trace {TraceId}.\n{Describe(collected, TraceId)}");
    }

    private static bool IsRegistryError(CollectedLog log, CollectedSpan server) =>
        log.Service == Registry && log.SeverityNumber >= 17 && log.SpanId == server.SpanId;

    /// <summary>Whether the CLI made Client spans in the trace and every one has the registry's Server span as its child.</summary>
    private static bool Complete(CollectedTelemetry collected, string traceId)
    {
        var trace = collected.Trace(traceId);
        var clients = trace.Where(span => span.Service == Cli && span.Kind == "Client").ToList();
        return clients.Count > 0
            && clients.All(client => trace.Any(server => server.Service == Registry && server.Kind == "Server" && server.ParentSpanId == client.SpanId));
    }

    private async Task FindRootAsync(string name)
    {
        var pid = Last.Pid;
        var collected = await RefreshAsync(c => c.RootOf(pid) is not null);
        _root = collected.RootOf(pid);
        Assert.True(_root is not null, $"No root span arrived from the CLI process {pid}.\n{Last}");
        Expect(_root.Name == name, $"the root to be named {name}");
        Expect(_root.ParentSpanId.Length == 0, "the root to have no parent");
    }

    private async Task<CollectedSpan> ChildOfServerAsync(string name)
    {
        var server = _server ?? throw new InvalidOperationException("No Server span yet.");
        var span = await SpanAsync($"{name} as the child of the Server span {server.SpanId}", s => s.Name == name && s.ParentSpanId == server.SpanId);
        _named[name] = span;
        return span;
    }

    private Task<CollectedSpan> SpanAsync(string description, Func<CollectedSpan, bool> match) =>
        SpanAsync(description, (span, _) => match(span));

    /// <summary>Waits for a span of the scenario's trace that <paramref name="match"/> accepts, given the trace; fails naming <paramref name="description"/>.</summary>
    private async Task<CollectedSpan> SpanAsync(string description, Func<CollectedSpan, IReadOnlyList<CollectedSpan>, bool> match)
    {
        var traceId = TraceId;
        CollectedSpan? Find(CollectedTelemetry c)
        {
            var trace = c.Trace(traceId);
            return trace.FirstOrDefault(span => match(span, trace));
        }

        var collected = await RefreshAsync(c => Find(c) is not null);
        return Find(collected) ?? throw new XunitException(
            $"Expected {description} in trace {traceId} within {CollectedTelemetry.Deadline.TotalSeconds} s.\n{Describe(collected, traceId)}");
    }

    private async Task<CollectedTelemetry> RefreshAsync(Func<CollectedTelemetry, bool>? until = null) =>
        _collected = await CollectedTelemetry.WaitForAsync(until ?? (_ => true));

    private void Expect(bool condition, string what)
    {
        if (!condition)
            throw new XunitException($"Expected {what}.\n{(_collected is null || _root is null ? "" : Describe(_collected, TraceId))}");
    }

    private string Expand(string text) => text
        .Replace("{skill}", _skill, StringComparison.Ordinal)
        .Replace("{harness}", _machine.Harness, StringComparison.Ordinal)
        .Replace("{transcript}", _transcript ?? "", StringComparison.Ordinal)
        .Replace("{canary}", _canary, StringComparison.Ordinal);

    /// <summary>The trace as an indented tree, with its log records, for a failure message.</summary>
    private static string Describe(CollectedTelemetry collected, string traceId)
    {
        var trace = collected.Trace(traceId);
        var lines = new List<string> { $"Trace {traceId}:" };
        void Add(CollectedSpan span, int depth)
        {
            lines.Add(new string(' ', 2 + depth * 2) + span);
            foreach (var child in trace.Where(s => s.ParentSpanId == span.SpanId).OrderBy(s => s.Start))
                Add(child, depth + 1);
        }

        foreach (var top in trace.Where(span => trace.All(s => s.SpanId != span.ParentSpanId)).OrderBy(s => s.Start))
            Add(top, 0);
        lines.Add("Log records:");
        lines.AddRange(collected.LogsOf(traceId).Where(log => log.SeverityNumber >= 13).Select(log => "  " + log));
        return string.Join("\n", lines);
    }
}
