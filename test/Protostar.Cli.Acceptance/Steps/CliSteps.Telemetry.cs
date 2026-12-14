using System.Diagnostics;
using System.Text.Json.Nodes;
using Protostar.Cli.Acceptance.Support;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

/// <summary>Telemetry steps (ADR 0006): a local OTLP receiver, the trace context the registry was sent, and the off path.</summary>
public sealed partial class CliSteps
{
    private readonly Dictionary<string, string> _telemetry = [];

    [Given("an OTLP receiver")]
    public void GivenAnOtlpReceiver()
    {
        _otlp.Start();
        SetTelemetry("OTEL_EXPORTER_OTLP_ENDPOINT", _otlp.Url);
        AllowALongExportDeadline();
    }

    // cli#282: a scenario with a receiver that answers proves the export joins the trace, not how fast a loaded runner
    // sends it, so a command or a detached push it starts waits up to 15 s at exit rather than its default 2 s or 5 s,
    // which a busy Windows runner missed. Hooks ignore the variable. The never-answering endpoint keeps the defaults, and
    // a scenario there proves a command still gives up at its own deadline.
    private void AllowALongExportDeadline() => SetTelemetry("OTEL_EXPORTER_OTLP_TIMEOUT", "15000");

    // Started, so a stray export would land in it, but named nowhere.
    [Given("an OTLP receiver that nothing names")]
    public void GivenAnUnnamedOtlpReceiver() => _otlp.Start();

    [Given("an OTLP endpoint that never answers")]
    public void GivenABlackHoledEndpoint()
    {
        _otlp.Start(blackHoled: true);
        SetTelemetry("OTEL_EXPORTER_OTLP_ENDPOINT", _otlp.Url);
    }

    [Given("the telemetry variable {word} is {string}")]
    public void GivenATelemetryVariable(string name, string value) => SetTelemetry(name, value);

    [When("I time protostar with {string} and {string} on standard input")]
    public async Task WhenITimeProtostar(string argLine, string stdin)
    {
        var args = SubstituteArgs(argLine);
        _lastArgs = (args, stdin);
        var started = Stopwatch.StartNew();
        _result = await CliRunner.RunAsync(args, stdin);
        _elapsed = started.Elapsed;
    }

    // A copy of the built binary's folder without OpenTelemetry*.dll, and without the dependency manifest that lists them,
    // so the host loads whatever is there. Any attempt to load the SDK in that copy fails.
    [When("I run a copy of protostar without its OpenTelemetry assemblies with {string}")]
    public async Task WhenIRunWithoutOpenTelemetry(string argLine)
    {
        var built = Path.GetDirectoryName(CliRunner.BinaryPath)!;
        if (!File.Exists(Path.Combine(built, "OpenTelemetry.dll")))
        {
            // A single-file binary (PROTOSTAR_BIN) has no assemblies beside it to take away.
            _runtime.TestIgnore("Needs the framework-dependent build, whose assemblies sit beside the binary.");
            return;
        }

        var copy = Path.Combine(Sandbox.Root, "without-opentelemetry");
        Directory.CreateDirectory(copy);
        foreach (var file in Directory.EnumerateFiles(built))
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith("OpenTelemetry", StringComparison.Ordinal))
                File.Copy(file, Path.Combine(copy, name));
        }

        // The host refuses to start when the manifest lists an assembly that is not there, so the OpenTelemetry packages
        // keep their entries but lose their assemblies.
        var manifest = Directory.EnumerateFiles(copy, "*.deps.json").Single();
        var deps = JsonNode.Parse(File.ReadAllText(manifest))!;
        foreach (var target in deps["targets"]!.AsObject())
            foreach (var package in target.Value!.AsObject().Where(p => p.Key.StartsWith("OpenTelemetry", StringComparison.Ordinal)))
                package.Value!.AsObject().Remove("runtime");
        File.WriteAllText(manifest, deps.ToJsonString());

        _result = await CliRunner.RunBinaryAsync(Path.Combine(copy, Path.GetFileName(CliRunner.BinaryPath)), SubstituteArgs(argLine));
    }

    [Then("the receiver got the span {string}")]
    public async Task ThenTheReceiverGotTheSpan(string name) =>
        Assert.True(await _otlp.WaitForAsync("/v1/traces", name), $"No export to /v1/traces named '{name}' within {OtlpReceiver.ArrivalBound.TotalSeconds:0} s. Exports: {Describe()}");

    [Then("the receiver got the log record {string}")]
    public async Task ThenTheReceiverGotTheLogRecord(string text) =>
        Assert.True(await _otlp.WaitForAsync("/v1/logs", text), $"No export to /v1/logs held '{text}' within {OtlpReceiver.ArrivalBound.TotalSeconds:0} s. Exports: {Describe()}");

    // cli#296: a hook or a push it started exits 0 whatever happened, so its root span is where a failure shows.
    [Then("the receiver got the root span {string} with status Error, an {string} and:")]
    public async Task ThenTheReceiverGotAFailedRoot(string name, string attribute, Table expected)
    {
        var root = await RootSpanAsync(name);
        Assert.True(root.Status == OtlpSpan.Error, $"'{name}' has status {root.Status}, not Error (2). Attributes: {Describe(root)}");
        Assert.False(string.IsNullOrEmpty(root.Attributes.GetValueOrDefault(attribute)), $"'{name}' has no '{attribute}'. Attributes: {Describe(root)}");
        foreach (var row in expected.Rows)
            Assert.True(root.Attributes.GetValueOrDefault(row["attribute"]) == row["value"],
                $"'{name}' has {row["attribute"]}={root.Attributes.GetValueOrDefault(row["attribute"]) ?? "(none)"}, not {row["value"]}. Attributes: {Describe(root)}");
    }

    // ADR 0006, "Logs": the capture.log line is a Warn record written in the root span, so it carries the trace's id.
    [Then("the receiver got a warning log record in the trace of {string} that says {string}")]
    public async Task ThenAWarningLogRecordCarriesTheTrace(string name, string text)
    {
        var root = await RootSpanAsync(name);
        var deadline = DateTime.UtcNow + OtlpReceiver.ArrivalBound;
        IReadOnlyList<OtlpLogRecord> records = [];
        while (DateTime.UtcNow < deadline)
        {
            records = OtlpSpans.ReadLogs(_otlp.Exports);
            if (records.Any(r => r.IsWarning && r.TraceId == root.TraceId && r.Says(text)))
                return;
            await Task.Delay(100);
        }

        Assert.Fail($"No Warn log record in trace {root.TraceId} said '{text}' within {OtlpReceiver.ArrivalBound.TotalSeconds:0} s. Records: " +
            string.Join("; ", records.Select(r => $"severity {r.Severity}, trace {r.TraceId}, body '{r.Body}', {string.Join(", ", r.Attributes.Select(a => $"{a.Key}={a.Value}"))}")));
    }

    // The span named so that has no parent in this run's exports, waited for within the arrival bound.
    private async Task<OtlpSpan> RootSpanAsync(string name)
    {
        var deadline = DateTime.UtcNow + OtlpReceiver.ArrivalBound;
        while (true)
        {
            var root = OtlpSpans.Read(_otlp.Exports).FirstOrDefault(s => s.Name == name && s.ParentSpanId.Length == 0);
            if (root is not null)
                return root;
            Assert.True(DateTime.UtcNow < deadline, $"No root span '{name}' within {OtlpReceiver.ArrivalBound.TotalSeconds:0} s. Exports: {Describe()}");
            await Task.Delay(100);
        }
    }

    private static string Describe(OtlpSpan span) => string.Join(", ", span.Attributes.Select(a => $"{a.Key}={a.Value}"));

    [Then("the receiver got nothing")]
    public void ThenTheReceiverGotNothing() => Assert.Empty(_otlp.Exports);

    // Each request's traceparent names the same trace, and that trace is the one the receiver was sent.
    [Then("every registry request carried the trace the receiver got")]
    public async Task ThenEveryRegistryRequestCarriedTheTrace()
    {
        var traceIds = TraceIds();
        Assert.Single(traceIds.Distinct());
        Assert.True(await _otlp.WaitForAsync("/v1/traces", Convert.FromHexString(traceIds[0])),
            $"The receiver got no span of the trace the registry was sent within {OtlpReceiver.ArrivalBound.TotalSeconds:0} s. Exports: {Describe()}");
    }

    [Then("every registry request carried trace {string}")]
    public void ThenEveryRegistryRequestCarriedTrace(string traceId) =>
        Assert.All(TraceIds(), id => Assert.Equal(traceId, id));

    [Then("no registry request carried trace context")]
    public void ThenNoRegistryRequestCarriedTraceContext()
    {
        Assert.NotEmpty(_registry.Requests);
        Assert.All(_registry.Traceparents, Assert.Null);
    }

    // The same command, run again with every telemetry variable unset: exit code, standard output and standard error alike.
    [Then("the output and exit code are the same as with telemetry off")]
    public async Task ThenTheSameAsOff()
    {
        var on = Result;
        var args = _lastArgs ?? throw new InvalidOperationException("Time a run first.");
        CliRunner.Telemetry.Value = null;
        var off = await CliRunner.RunAsync(args.Args, args.Stdin);

        Assert.Equal(off.ExitCode, on.ExitCode);
        Assert.Equal(off.StandardOutput, on.StandardOutput);
        Assert.Equal(off.StandardError, on.StandardError);
    }

    private (IReadOnlyList<string> Args, string Stdin)? _lastArgs;

    private List<string> TraceIds()
    {
        var traceparents = _registry.Traceparents;
        Assert.NotEmpty(traceparents);
        return [.. traceparents.Select(t =>
        {
            Assert.NotNull(t);
            var parts = t.Split('-');
            Assert.Equal(4, parts.Length);
            return parts[1];
        })];
    }

    private void SetTelemetry(string name, string value)
    {
        _telemetry[name] = value;
        CliRunner.Telemetry.Value = new Dictionary<string, string>(_telemetry);
    }

    private string Describe() =>
        $"{string.Join(", ", _otlp.Exports.Select(e => $"{e.Path} ({e.Body.Length} bytes)"))}. Now {DateTime.UtcNow:HH:mm:ss.fff}; the receiver saw: {string.Join("; ", _otlp.Events)}";
}
