using System.ComponentModel;
using Protostar.Cli.Harness;
using Protostar.Cli.Install;
using Protostar.Cli.Mcp;
using Protostar.Cli.Search;
using Protostar.Cli.Sessions;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar mcp</c>: an MCP server on stdio that gives coding agents the registry's tools, signed in as this machine.</summary>
/// <remarks>
/// <para>
/// Registry ADR 0007: it forwards to the registry's <c>/mcp</c> (<see cref="RegistryProxy"/>), with <c>project: "."</c> resolved to
/// this folder's project. When it cannot connect (the registry is not answering, this machine has no MCP sign-in, or the registry
/// is older than this CLI uses), it runs the local read-only server (<see cref="HistoryServer"/>) and says why on standard error;
/// while the registry is still waking up, <see cref="WakingBridge"/> serves the local tools until it answers.
/// </para>
/// <para>
/// Either way it uses the registry the CLI resolves (<c>--registry</c>, then <c>$PROTOSTAR_REGISTRY_URL</c>, then the saved registry)
/// and the CLI's stored session. See <see cref="HistoryServer"/> for how standard output is kept for the protocol alone.
/// </para>
/// </remarks>
internal sealed class McpCommand : AsyncCommand<McpCommand.Settings>
{
    private readonly ISearchService _search;
    private readonly IAgentHistoryService _history;
    private readonly ISessionReader _reader;
    private readonly IHarnessCatalog _catalog;
    private readonly IRegistryForwarding _forwarding;

    public McpCommand(
        ISearchService search, IAgentHistoryService history, ISessionReader reader, IHarnessCatalog catalog, IRegistryForwarding forwarding)
    {
        _forwarding = forwarding;
        _search = search;
        _history = history;
        _reader = reader;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--registry <URL>")]
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        // The server runs as long as the agent's session, so an update may replace the binary under it.
        LoadedProgram.LoadAll();

        // A registry waking up can take longer than a harness waits for a server to start (Claude Code: 30 s), so the server
        // starts after StartupWait at most, and a connection still running then goes on behind it (cli#385).
        var connecting = _forwarding.ConnectAsync(settings.Registry, cancellation);
        var tools = new HistoryTools(_search, _history, _reader, _catalog, settings.Registry);
        if (await Task.WhenAny(connecting, Task.Delay(WakingBridge.StartupWait, cancellation)) != connecting)
            return await WakingBridge.RunAsync(connecting, [.. HistoryServer.Tools(tools)], _forwarding, Environment.CurrentDirectory, cancellation);

        var plan = await connecting;
        if (plan is { Client: { } remote, Registry: { } registry })
            return await RegistryProxy.RunAsync(remote, registry, _forwarding, Environment.CurrentDirectory, cancellation);

        // Standard error, never standard output: that is the protocol's. The agent reads it in the server's instructions.
        if (plan.Reason is { } reason)
            await Console.Error.WriteLineAsync($"protostar mcp: {reason}");
        return await HistoryServer.RunAsync(tools, cancellation, plan.Reason);
    }
}
