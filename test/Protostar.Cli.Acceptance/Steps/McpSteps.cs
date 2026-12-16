using System.Diagnostics;
using System.Text.Json.Nodes;
using Protostar.Cli.Acceptance.Support;
using Protostar.Cli.Infrastructure;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

/// <summary>Steps for Mcp.feature: a scripted MCP client that drives <c>protostar mcp</c> over stdio, one request at a time.</summary>
[Binding]
public sealed class McpSteps : IDisposable
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(30);

    private readonly List<string> _stdout = [];
    private readonly List<string> _stderr = [];
    private readonly StubRegistry _registry;
    private readonly OtlpReceiver _otlp;
    private Process? _server;
    private int _nextId;
    private JsonNode? _tools;
    private JsonNode? _reply;
    private JsonNode? _initialized;

    // How long the server took to answer initialize, from the moment it was started.
    private TimeSpan _initializedAfter;

    // What the stub registry's /mcp and project resolution answer, and the folder's project id it gives.
    private static readonly Guid FolderProjectId = Guid.Parse("05839cde-47ab-4dc6-b7a4-8f1060c9d1a0");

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
        var started = Stopwatch.StartNew();
        _server = Process.Start(start)!;
        _server.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                lock (_stderr)
                    _stderr.Add(e.Data);
        };
        _server.BeginErrorReadLine();

        _initialized = await RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-06-18",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "acceptance", ["version"] = "0" },
        });
        _initializedAfter = started.Elapsed;
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });
        _tools = (await RequestAsync("tools/list", new JsonObject()))["result"]!["tools"];
    }

    // A registry that lists mcp-endpoint, whose /mcp answers as a stateless Streamable HTTP server with the named tools and echoes
    // each call's arguments, and a browser sign-in stored with a token for /mcp beside the API's.
    [Given("I am signed in to a registry that serves the MCP tools {string}, with a token for its MCP endpoint")]
    public void GivenARegistryWithAnMcpEndpoint(string names) => SignInToMcpRegistry(names, []);

    // The same, from a registry that also takes the machine a request to /mcp names (registry#206), and registers machines.
    [Given("I am signed in to a registry that serves the MCP tools {string} and lists mcp-machine, with a token for its MCP endpoint")]
    public void GivenARegistryThatListsMcpMachine(string names)
    {
        SignInToMcpRegistry(names, ["mcp-machine"]);
        _registry.Answer("PUT /v1/machines/", _ => new StubAnswer(200, "application/json", ""));
    }

    // Every request to /mcp named this machine, by the id in its machine.json, which it registered before naming it.
    [Then("every request to the MCP endpoint named this machine, registered first")]
    public void ThenEveryMcpRequestNamedThisMachine()
    {
        var id = JsonNode.Parse(File.ReadAllText(Path.Combine(CliRunner.ConfigDir, "machine.json")))!["Id"]!.GetValue<string>();
        var requests = _registry.Requests;
        var machines = _registry.Machines;
        var mcp = requests.Select((line, i) => (line, i)).Where(r => r.line.StartsWith("POST /mcp ", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(mcp);
        Assert.All(mcp, r => Assert.Equal(id, machines[r.i]));
        var registered = requests.ToList().FindIndex(line => line.StartsWith($"PUT /v1/machines/{id} ", StringComparison.Ordinal));
        Assert.True(registered >= 0 && registered < mcp[0].i, "The machine was not registered before the first request to /mcp: " + string.Join(", ", requests));
    }

    // Against a registry that does not list mcp-machine, nothing names a machine, and nothing is registered for it.
    [Then("no request named a machine")]
    public void ThenNoRequestNamedAMachine()
    {
        Assert.All(_registry.Machines, m => Assert.Null(m));
        Assert.DoesNotContain(_registry.Requests, line => line.StartsWith("PUT /v1/machines/", StringComparison.Ordinal));
    }

    private void SignInToMcpRegistry(string names, string[] more)
    {
        _registry.Start(new JsonObject
        {
            ["service"] = "protostar-registry",
            ["apiMajors"] = new JsonArray(1),
            ["capabilities"] = new JsonArray([.. new[] { "mcp-endpoint", "mcp-browser-sign-in", "search" }.Concat(more).Select(c => (JsonNode)c)]),
        }.ToJsonString());
        _registry.Answer("POST /mcp ", body => AnswerMcp(body, names.Split(',')));
        _registry.Answer("GET /mcp ", _ => new StubAnswer(405, "text/plain", ""));
        _registry.Answer("DELETE /mcp ", _ => new StubAnswer(405, "text/plain", ""));
        _registry.Answer("POST /v1/projects/resolve ", _ => new StubAnswer(
            200, "application/json", new JsonObject { ["projectId"] = FolderProjectId.ToString(), ["name"] = "web" }.ToJsonString()));

        using var held = CliSteps.Credentials.EnterScope();
        Directory.CreateDirectory(CliRunner.ConfigDir);
        var path = Path.Combine(CliRunner.ConfigDir, "credentials.json");
        var file = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : new JsonObject();
        var registries = file["Registries"] as JsonObject ?? (JsonObject)(file["Registries"] = new JsonObject());
        var expires = DateTimeOffset.UtcNow.AddHours(1).ToString("O");
        registries[_registry.Url] = new JsonObject
        {
            ["Registry"] = _registry.Url,
            ["AccessToken"] = "api-access",
            ["RefreshToken"] = "refresh",
            ["ExpiresAtUtc"] = expires,
            ["Login"] = "octocat",
            ["Mcp"] = new JsonObject { ["AccessToken"] = "mcp-access", ["RefreshToken"] = "mcp-refresh", ["ExpiresAtUtc"] = expires },
        };
        File.WriteAllText(path + ".new", file.ToJsonString());
        FileRetry.Replace(path + ".new", path);
    }

    private static StubAnswer AnswerMcp(string body, string[] tools)
    {
        var request = JsonNode.Parse(body)!;
        if (request["id"] is not { } id)
            return new StubAnswer(202, "application/json", "");

        JsonNode? result = request["method"]!.GetValue<string>() switch
        {
            "initialize" => new JsonObject
            {
                ["protocolVersion"] = request["params"]!["protocolVersion"]!.GetValue<string>(),
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                ["serverInfo"] = new JsonObject { ["name"] = "protostar-registry", ["version"] = "stub" },
                ["instructions"] = "The stub registry's tools.",
            },
            "tools/list" => new JsonObject
            {
                ["tools"] = new JsonArray([.. tools.Select(name => (JsonNode)new JsonObject
                {
                    ["name"] = name,
                    ["description"] = $"The registry's {name}.",
                    ["inputSchema"] = new JsonObject { ["type"] = "object" },
                })]),
            },
            "tools/call" => new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = request["params"]!["arguments"]?.ToJsonString() ?? "{}",
                }),
            },
            _ => null,
        };
        var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone() };
        if (result is null)
            reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" };
        else
            reply["result"] = result;
        return new StubAnswer(200, "application/json", reply.ToJsonString());
    }

    // cli#385: a harness gives a server a bounded time to start (Claude Code: 30 s, MCP_TIMEOUT), however long the registry sleeps.
    [Then("the server answered initialize within {int} seconds")]
    public void ThenTheServerAnsweredInitializeWithin(int seconds) =>
        Assert.True(_initializedAfter < TimeSpan.FromSeconds(seconds), $"initialize was answered after {_initializedAfter.TotalSeconds:0.0} s.");

    [Then("the server offers exactly the tools {string} for now")]
    public void ThenTheServerOffersForNow(string names) =>
        Assert.Equal(names.Split(','), _tools!.AsArray().Select(t => t!["name"]!.GetValue<string>()));

    [Then("the server said its tool list changed, and lists the registry's tools {string}")]
    public async Task ThenTheToolListChanged(string names)
    {
        Assert.Contains(_stdout, line => line.Contains("notifications/tools/list_changed", StringComparison.Ordinal));
        var tools = (await RequestAsync("tools/list", new JsonObject()))["result"]!["tools"]!;
        Assert.Equal(names.Split(','), tools.AsArray().Select(t => t!["name"]!.GetValue<string>()));
    }

    [Then("the server offers exactly the registry's tools {string}")]
    public void ThenTheServerOffersTheRegistrysTools(string names)
    {
        lock (_stderr)
            Assert.True(_stderr.Count == 0, "protostar mcp wrote to standard error: " + string.Join("\n", _stderr));
        Assert.Equal(names.Split(','), _tools!.AsArray().Select(t => t!["name"]!.GetValue<string>()));
    }

    [When("the client calls {string} with project {string} and confirm {string}")]
    public async Task WhenTheClientCallsWithProjectAndConfirm(string tool, string project, string confirm) =>
        _reply = await RequestAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = new JsonObject { ["project"] = project, ["path"] = confirm, ["confirm"] = confirm },
        });

    [When("the client calls {string} with project {string}")]
    public async Task WhenTheClientCallsWithProject(string tool, string project) =>
        _reply = await RequestAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = new JsonObject { ["query"] = "deploy", ["project"] = project },
        });

    [Then("the registry got {string} with project set to this folder's project id and confirm {string}")]
    public void ThenTheRegistryGotTheFolderProject(string tool, string confirm)
    {
        var arguments = ForwardedCall(tool);
        Assert.Equal(FolderProjectId.ToString(), arguments["project"]!.GetValue<string>());
        Assert.Equal(confirm, arguments["confirm"]!.GetValue<string>());
        Assert.Equal(confirm, arguments["path"]!.GetValue<string>());
        Assert.False(_reply!["result"]!["isError"]?.GetValue<bool>() ?? false);
    }

    [Then("the registry got {string} with project {string}")]
    public void ThenTheRegistryGotTheProject(string tool, string project) =>
        Assert.Equal(project, ForwardedCall(tool)["project"]!.GetValue<string>());

    [Then("every request to the MCP endpoint carried the MCP token, never the API token")]
    public void ThenEveryMcpRequestCarriedTheMcpToken()
    {
        var mcp = _registry.Requests.Select((line, i) => (line, i)).Where(r => r.line.StartsWith("POST /mcp ", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(mcp);
        Assert.All(mcp, r => Assert.Equal("Bearer mcp-access", _registry.Authorizations[r.i]));
        var resolve = _registry.Requests.Select((line, i) => (line, i)).Where(r => r.line.StartsWith("POST /v1/projects/resolve ", StringComparison.Ordinal)).ToList();
        Assert.All(resolve, r => Assert.Equal("Bearer api-access", _registry.Authorizations[r.i]));
    }

    // Why the registry's own tools are not served is in the instructions the agent reads, and on standard error.
    [Then("the server's instructions say why it cannot use the registry's MCP endpoint")]
    public void ThenTheInstructionsSayWhy()
    {
        Assert.Contains("MCP endpoint", _initialized!["result"]!["instructions"]!.GetValue<string>());
        lock (_stderr)
            Assert.Contains(_stderr, line => line.StartsWith("protostar mcp: ", StringComparison.Ordinal) && line.Contains("MCP endpoint", StringComparison.Ordinal));
    }

    // The arguments of the last tools/call of <paramref name="tool"/> that reached the stub registry's /mcp.
    private JsonNode ForwardedCall(string tool) =>
        _registry.Bodies
            .Where(b => b.Length > 0 && b.TrimStart().StartsWith('{'))
            .Select(b => JsonNode.Parse(b)!)
            .Last(b => b["method"]?.GetValue<string>() == "tools/call" && b["params"]!["name"]!.GetValue<string>() == tool)["params"]!["arguments"]!;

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

        // The first request is the start-up GET /v1/meta that decides whether to forward to /mcp (cli#226). It belongs to no call, and
        // goes through the untraced client, so it carries no traceparent (cli#320). So does the sign-in discovery that looks for an MCP
        // token, which a registry that lists mcp-endpoint (every one this CLI uses, cli#372) is asked for before the local tools run.
        Assert.StartsWith("GET /v1/meta ", _registry.Requests[0], StringComparison.Ordinal);
        var startUp = _registry.Requests.Select((r, i) => (r, i))
            .Where(x => x.i == 0 || x.r.StartsWith("GET /.well-known/", StringComparison.Ordinal)).Select(x => x.i).ToHashSet();
        Assert.All(startUp, i => Assert.Null(_registry.Traceparents[i]));
        var traces = _registry.Traceparents.Where((_, i) => !startUp.Contains(i)).Select(t => Assert.IsType<string>(t).Split('-')[1]).ToList();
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
                ?? throw new InvalidOperationException("The MCP server closed standard output. Standard error: " + StandardError());
            _stdout.Add(line);
            var message = JsonNode.Parse(line)!;
            if (message["id"]?.GetValue<int>() == id)
                return message;
        }
    }

    private string StandardError()
    {
        Server.WaitForExit(TimeSpan.FromSeconds(5));
        lock (_stderr)
            return string.Join("\n", _stderr);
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
