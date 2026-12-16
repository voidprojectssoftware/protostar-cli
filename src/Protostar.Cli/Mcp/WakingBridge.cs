using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Protostar.Cli.Mcp;

/// <summary>Serves at once while the registry is still waking up, and forwards to it once it answers.</summary>
/// <remarks>
/// <para>
/// A harness gives an MCP server a bounded time to start: Claude Code waits 30 s by default (<c>MCP_TIMEOUT</c>, "Timeout in
/// milliseconds for MCP server startup (default: 30000, or 30 seconds)", https://code.claude.com/docs/en/env-vars). A registry whose
/// database paused takes 15 s to answer its first request, 30 s or more after a long pause (registry ADR 0015), and
/// <c>protostar mcp</c> waits up to <see cref="RegistryForwarding.MetaTimeout"/> for it. So <c>protostar mcp</c> waits only
/// <see cref="StartupWait"/> before it starts serving; a registry that answered by then is served as before. Otherwise this
/// bridge serves, and the connection goes on in the background.
/// </para>
/// <para>
/// Until it settles, <c>tools/list</c> answers with the local read-only tools at once. A tool call waits for it to settle, then
/// goes to the registry when it forwards and to the local tool when it does not. When the registry is forwarded to, the bridge
/// says the tool list changed (<c>notifications/tools/list_changed</c>), and the next <c>tools/list</c> is the registry's.
/// Its instructions are the local server's with a note, since the registry's are not known when the client asks.
/// </para>
/// </remarks>
internal static class WakingBridge
{
    /// <summary>How long <c>protostar mcp</c> waits for the registry before it starts serving: well inside a harness's startup limit.</summary>
    public static readonly TimeSpan StartupWait = TimeSpan.FromSeconds(10);

    /// <summary>What the instructions add while the registry has not answered.</summary>
    internal const string Note =
        "The registry had not answered when this server started (it may be waking up). Until it does, these read-only tools answer; " +
        "once it does, the tool list changes to the registry's.";

    /// <summary>Serves until standard input closes or <paramref name="cancellationToken"/> fires, and returns the exit code.</summary>
    /// <param name="connecting">The connection to the registry, still running.</param>
    /// <param name="local">The local read-only tools.</param>
    /// <param name="forwarding">Resolves <c>project: "."</c> for a forwarded call.</param>
    /// <param name="directory">The folder the server runs in.</param>
    /// <param name="cancellationToken">Stops the server.</param>
    public static async Task<int> RunAsync(
        Task<ForwardingPlan> connecting, IReadOnlyList<McpServerTool> local, IRegistryForwarding forwarding, string directory,
        CancellationToken cancellationToken)
    {
        var options = Options(connecting, local, forwarding, directory, HistoryServer.Instructions + " " + Note);
        try
        {
            return await HistoryServer.ServeAsync(options, cancellationToken, server => AnnounceAsync(connecting, server, cancellationToken));
        }
        finally
        {
            if (connecting.IsCompletedSuccessfully && connecting.Result.Client is { } remote)
                await remote.DisposeAsync();
        }
    }

    /// <summary>The server's options: the handlers that serve locally or forward, by how <paramref name="connecting"/> settled.</summary>
    internal static McpServerOptions Options(
        Task<ForwardingPlan> connecting, IReadOnlyList<McpServerTool> local, IRegistryForwarding forwarding, string directory, string instructions) => new()
    {
        ServerInfo = new Implementation { Name = "protostar", Version = CliInfo.Version },
        ServerInstructions = instructions,
        Capabilities = new ServerCapabilities { Tools = new ToolsCapability { ListChanged = true } },
        Handlers = new McpServerHandlers
        {
            ListToolsHandler = async (request, token) =>
                Forwarded(connecting) is { Client: { } remote }
                    ? await remote.ListToolsAsync(request.Params ?? new ListToolsRequestParams(), token)
                    : new ListToolsResult { Tools = [.. local.Select(t => t.ProtocolTool)] },
            CallToolHandler = async (request, token) =>
            {
                var plan = await Settled(connecting, token);
                if (plan is { Client: { } remote, Registry: { } registry })
                    return await RegistryProxy.CallAsync(remote, registry, forwarding, directory, request.Params!, token);
                if (local.FirstOrDefault(t => t.ProtocolTool.Name == request.Params?.Name) is not { } tool)
                    throw new McpProtocolException($"Unknown tool: '{request.Params?.Name}'", McpErrorCode.InvalidParams);
                return await tool.InvokeAsync(request, token);
            },
        },
    };

    // The plan once the connection settled; null while it runs. A connection that failed counts as one that did not forward.
    private static ForwardingPlan? Forwarded(Task<ForwardingPlan> connecting) =>
        connecting.IsCompletedSuccessfully ? connecting.Result : null;

    private static async Task<ForwardingPlan> Settled(Task<ForwardingPlan> connecting, CancellationToken cancellationToken)
    {
        try
        {
            return await connecting.WaitAsync(cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new ForwardingPlan(null, null, null);
        }
    }

    // Once the connection settles: the tool list changed when the registry is forwarded to, and why not on standard error otherwise.
    private static async Task AnnounceAsync(Task<ForwardingPlan> connecting, McpServer server, CancellationToken cancellationToken)
    {
        var plan = await Settled(connecting, cancellationToken);
        if (plan.Client is not null)
            await server.SendNotificationAsync(NotificationMethods.ToolListChangedNotification, cancellationToken);
        else if (plan.Reason is { } reason)
            await Console.Error.WriteLineAsync($"protostar mcp: {reason}");
    }
}
