using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Protostar.Cli.Auth;
using Spectre.Console;

namespace Protostar.Cli.Mcp;

/// <summary>Runs the MCP server for <see cref="HistoryTools"/> on standard input and output until the client disconnects.</summary>
/// <remarks>
/// Standard output is the MCP channel, so before the server starts, <see cref="Console.Out"/> and Spectre's console
/// are pointed at standard error: anything else that prints by accident lands there, never in the protocol stream.
/// The server writes to the standard output stream it opened first. It logs nothing.
/// </remarks>
internal static class HistoryServer
{
    /// <summary>The local server's instructions.</summary>
    internal const string Instructions =
        "Read-only access to the developer's backed-up coding sessions and agent memory, from every project and machine. " +
        "Use search to find a past session or memory by what it says, get_session to read how the work was done, get_session_skills to see " +
        "the skills it used, get_session_agents to see the custom agents it delegated to and get_agent to read one (by its currentName), " +
        "list_sessions to browse, and get_memory to read a project's memory. Secrets are redacted.";

    /// <summary>Serves until standard input closes or <paramref name="cancellationToken"/> fires, and returns the exit code.</summary>
    public static Task<int> RunAsync(HistoryTools tools, CancellationToken cancellationToken, string? note = null)
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "protostar", Version = CliInfo.Version },
            ServerInstructions = note is null ? Instructions : $"{Instructions} {note}",
            ToolCollection = [.. Tools(tools)],
        };
        return ServeAsync(options, cancellationToken);
    }

    /// <summary>Serves <paramref name="options"/> on standard input and output, with standard output kept for the protocol.</summary>
    /// <remarks>Shared with <see cref="RegistryProxy"/>, so both servers keep standard output the same way.</remarks>
    /// <param name="options">The server's options.</param>
    /// <param name="cancellationToken">Stops the server.</param>
    /// <param name="alongside">Runs beside the server once it is made, with it, for notifications; its failure never stops the server.</param>
    internal static async Task<int> ServeAsync(McpServerOptions options, CancellationToken cancellationToken, Func<McpServer, Task>? alongside = null)
    {
        var protocol = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });

        // Every tool needs the folder, and a tool that throws tells the client only that it did. Not starting gives the reason.
        _ = ProtostarPaths.ConfigDir();

        await using var transport = new StreamServerTransport(Console.OpenStandardInput(), protocol, "protostar");
        await using var server = McpServer.Create(transport, options);
        var running = server.RunAsync(cancellationToken);
        if (alongside is not null)
            _ = Task.Run(async () =>
            {
                try
                {
                    await alongside(server);
                }
                catch (Exception)
                {
                    // A notification that could not go is not worth ending the agent's server for.
                }
            }, CancellationToken.None);
        await running;
        return 0;
    }

    /// <summary>One tool per <see cref="McpServerToolAttribute"/> method of <paramref name="tools"/>, bound to it.</summary>
    internal static IEnumerable<McpServerTool> Tools(HistoryTools tools) =>
        typeof(HistoryTools).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .Select(m => McpServerTool.Create(m, tools));
}
