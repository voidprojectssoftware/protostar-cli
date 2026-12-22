using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Mcp;

/// <summary>Serves the registry's MCP tools on standard input and output, forwarding each request to <c>/mcp</c>.</summary>
/// <remarks>
/// <para>
/// Registry ADR 0007: the tools, their descriptions and every rule behind them are the registry's, so <c>tools/list</c> and
/// <c>tools/call</c> are passed through as they are, and the server's instructions are the registry's. The one local fact is the
/// folder: a <c>project</c> argument of <c>.</c> becomes this folder's project id before the call goes on (<see cref="FolderArgument"/>).
/// It adds no tools of its own.
/// </para>
/// <para>
/// Standard output is the protocol only, as for the local server (<see cref="HistoryServer"/>). Each request is its own trace: the
/// SDK's server span is the root, and the forwarded HTTP request carries its context to the registry (ADR 0006).
/// </para>
/// </remarks>
internal static class RegistryProxy
{
    /// <summary>Serves until standard input closes or <paramref name="cancellationToken"/> fires, and returns the exit code.</summary>
    public static async Task<int> RunAsync(
        McpClient remote, Uri registry, IRegistryForwarding forwarding, string directory, CancellationToken cancellationToken)
    {
        await using (remote)
        {
            var options = new McpServerOptions
            {
                ServerInfo = new Implementation { Name = "protostar", Version = CliInfo.Version },
                ServerInstructions = remote.ServerInstructions,
                Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
                Handlers = new McpServerHandlers
                {
                    ListToolsHandler = (request, token) => remote.ListToolsAsync(request.Params ?? new ListToolsRequestParams(), token),
                    CallToolHandler = (request, token) => CallAsync(remote, registry, forwarding, directory, request.Params!, token),
                },
            };
            return await HistoryServer.ServeAsync(options, cancellationToken);
        }
    }

    /// <summary>Forwards one tool call, with <c>project: "."</c> resolved to the folder's project id.</summary>
    internal static async ValueTask<CallToolResult> CallAsync(
        McpClient remote, Uri registry, IRegistryForwarding forwarding, string directory, CallToolRequestParams call, CancellationToken cancellationToken)
    {
        if (FolderArgument.NamesFolder(call.Arguments))
        {
            var folder = await forwarding.ResolveFolderAsync(registry, directory, cancellationToken);
            if (folder.Id is not { } id)
                return Failed("folder-project-unknown", folder.Problem!);
            call = new CallToolRequestParams
            {
                Name = call.Name,
                Arguments = FolderArgument.WithProject(call.Arguments!, id),
                Meta = call.Meta,
            };
        }

        try
        {
            return await remote.CallToolAsync(call, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            return Failed("registry-unreachable", $"Could not reach the registry: {ex.Message}");
        }
        catch (RegistryRefusedException ex)
        {
            return Failed("registry-refused", ex.Message);
        }
    }

    // A problem, as the registry's own tool failures are (type, title), so an agent reads both the same way.
    private static CallToolResult Failed(string type, string title) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = new JsonObject { ["type"] = type, ["title"] = title }.ToJsonString() }],
    };
}
