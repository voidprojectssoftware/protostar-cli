using System.Diagnostics;
using System.Text.Json.Nodes;
using Protostar.Cli.Acceptance.Support;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

/// <summary>Steps for Mcp.feature: a scripted MCP client that drives <c>protostar mcp</c> over stdio, one request at a time.</summary>
[Binding]
public sealed class McpSteps : IDisposable
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(30);

    private readonly List<string> _stdout = [];
    private readonly StubRegistry _registry;
    private readonly OtlpReceiver _otlp;
    private Process? _server;
    private int _nextId;
    private JsonNode? _tools;
    private JsonNode? _reply;

    public McpSteps(StubRegistry registry, OtlpReceiver otlp)
    {
        _registry = registry;
        _otlp = otlp;
    }

    private Process Server => _server ?? throw new InvalidOperationException("No MCP server was started in this scenario.");

    [When("an MCP client starts protostar with {string}")]
    public async Task WhenAnMcpClientStarts(string argLine)
    {
        var start = new ProcessStartInfo(CliRunner.BinaryPath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in argLine.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            start.ArgumentList.Add(arg == "{registry}" ? _registry.Url : arg);
        start.Environment["PROTOSTAR_CONFIG_DIR"] = CliRunner.ConfigDir;
        // The scenario's telemetry variables, and none the test runner inherited.
        foreach (var (name, value) in CliRunner.TelemetryEnvironment())
        {
            if (value is null)
                start.Environment.Remove(name);
            else
                start.Environment[name] = value;
        }
        _server = Process.Start(start)!;
        _server.ErrorDataReceived += (_, _) => { };
        _server.BeginErrorReadLine();

        await RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-06-18",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "acceptance", ["version"] = "0" },
        });
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });
        _tools = (await RequestAsync("tools/list", new JsonObject()))["result"]!["tools"];
    }

    [Then("the server offers exactly the tools {string}, each read-only")]
    public void ThenTheServerOffersExactlyTheTools(string names)
    {
        var tools = _tools!.AsArray();
        Assert.Equal(names.Split(','), tools.Select(t => t!["name"]!.GetValue<string>()));
        Assert.All(tools, t =>
        {
            Assert.True(t!["annotations"]!["readOnlyHint"]!.GetValue<bool>());
            Assert.False(t["annotations"]!["destructiveHint"]!.GetValue<bool>());
        });
    }

    [When("the client calls {string} for {string}")]
    public async Task WhenTheClientCalls(string tool, string value)
    {
        var argument = tool switch { "search" => "query", "get_agent" => "name", _ => "id" };
        _reply = await RequestAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = new JsonObject { [argument] = value } });
    }

    [Then("the call is a tool error with code {string}")]
    public void ThenTheCallIsAToolError(string code)
    {
        var result = _reply!["result"]!;
        Assert.True(result["isError"]!.GetValue<bool>());
        var error = JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!["error"]!;
        Assert.Equal(code, error["code"]!.GetValue<string>());
    }

    [Then("the call is refused as an unknown tool")]
    public void ThenTheCallIsRefusedAsAnUnknownTool()
    {
        var refusal = _reply!["error"]?["message"]?.GetValue<string>() ?? _reply!["result"]!["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("delete_session", refusal);
    }

    [Then("the server is still running, and wrote nothing but JSON-RPC to standard output")]
    public void ThenTheServerIsStillRunning()
    {
        Assert.False(Server.HasExited);
        Assert.All(_stdout, line => Assert.Equal("2.0", JsonNode.Parse(line)!["jsonrpc"]!.GetValue<string>()));
    }

    [When("the client ends the session")]
    public void WhenTheClientEndsTheSession()
    {
        Server.StandardInput.Close();
        Assert.True(Server.WaitForExit(TimeSpan.FromSeconds(30)), "The MCP server did not exit when its input closed.");
        _stdout.AddRange(Server.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Then("the server exited 0, having written nothing but JSON-RPC to standard output")]
    public void ThenTheServerExitedCleanly()
    {
        Assert.Equal(0, Server.ExitCode);
        Assert.All(_stdout, line => Assert.Equal("2.0", JsonNode.Parse(line)!["jsonrpc"]!.GetValue<string>()));
    }

    // ADR 0006, "Not for protostar mcp": no process root, so each call's server span starts a trace, and the registry
    // requests the call made are in that trace.
    [Then("the receiver got {int} {string} spans, each the root of its own trace, with the registry requests of that call under it")]
    public void ThenEachCallIsItsOwnTrace(int count, string name)
    {
        var calls = OtlpSpans.Read(_otlp.Exports).Where(s => s.Name == name).ToList();
        Assert.True(calls.Count == count, $"The receiver got {calls.Count} '{name}' spans: {string.Join(", ", OtlpSpans.Read(_otlp.Exports).Select(s => s.Name))}");
        Assert.All(calls, c => Assert.Equal("", c.ParentSpanId));
        Assert.Equal(count, calls.Select(c => c.TraceId).Distinct().Count());
        Assert.DoesNotContain(OtlpSpans.Read(_otlp.Exports), s => s.Name.StartsWith("protostar", StringComparison.Ordinal));

        var traces = _registry.Traceparents.Select(t => Assert.IsType<string>(t).Split('-')[1]).ToList();
        Assert.NotEmpty(traces);
        Assert.All(traces, t => Assert.Contains(t, calls.Select(c => c.TraceId)));
        Assert.All(calls, c => Assert.Contains(c.TraceId, traces));
    }

    private async Task<JsonNode> RequestAsync(string method, JsonObject parameters)
    {
        var id = ++_nextId;
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
        using var timeout = new CancellationTokenSource(ReplyTimeout);
        while (true)
        {
            var line = await Server.StandardOutput.ReadLineAsync(timeout.Token)
                ?? throw new InvalidOperationException("The MCP server closed standard output.");
            _stdout.Add(line);
            var message = JsonNode.Parse(line)!;
            if (message["id"]?.GetValue<int>() == id)
                return message;
        }
    }

    private async Task SendAsync(JsonObject message)
    {
        await Server.StandardInput.WriteLineAsync(message.ToJsonString());
        await Server.StandardInput.FlushAsync();
    }

    public void Dispose()
    {
        if (_server is null)
            return;
        if (!_server.HasExited)
        {
            _server.StandardInput.Close();
            if (!_server.WaitForExit(TimeSpan.FromSeconds(10)))
                _server.Kill(entireProcessTree: true);
        }
        _server.Dispose();
    }
}
