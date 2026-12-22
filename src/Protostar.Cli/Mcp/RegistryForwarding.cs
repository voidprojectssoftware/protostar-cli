using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Protostar.Cli.Auth;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Mcp;

/// <summary>Decides whether <c>protostar mcp</c> forwards to the registry's <c>/mcp</c>, and resolves the one argument it rewrites.</summary>
/// <remarks>
/// Registry ADR 0007, "The CLI's <c>protostar mcp</c>": it is a stdio proxy to the registry's <c>/mcp</c>, signed in with this
/// machine's session. When it cannot connect, or the registry is older than this CLI uses (cli#372), the local read-only server runs.
/// </remarks>
internal interface IRegistryForwarding
{
    /// <summary>Connects to the registry's MCP endpoint, or says why the local server should run instead.</summary>
    /// <remarks>Never throws for an unreachable or outdated registry: those are a <see cref="ForwardingPlan"/> with no client.</remarks>
    Task<ForwardingPlan> ConnectAsync(string? registryOption, CancellationToken cancellationToken);

    /// <summary>The id of the project the folder <paramref name="directory"/> is filed under, for <c>project: "."</c>.</summary>
    Task<FolderProject> ResolveFolderAsync(Uri registry, string directory, CancellationToken cancellationToken);
}

/// <summary>Where <c>protostar mcp</c> sends its tools: <see cref="Client"/> when forwarding, otherwise the local server, with why.</summary>
/// <param name="Registry">The registry resolved, or <c>null</c> when the URL given was not one.</param>
/// <param name="Client">The connected client for <c>/mcp</c>, or <c>null</c> to run the local server.</param>
/// <param name="Reason">Why the local server runs, for standard error.</param>
internal sealed record ForwardingPlan(Uri? Registry, McpClient? Client, string? Reason);

/// <summary>This folder's project, or why it has none.</summary>
/// <param name="Id">The project's id, or <c>null</c>.</param>
/// <param name="Name">The project's name when the registry gave one.</param>
/// <param name="Problem">Why there is no id, for the agent; <c>null</c> when there is one.</param>
internal sealed record FolderProject(Guid? Id, string? Name, string? Problem);

/// <summary>Asks a registry for <c>/v1/meta</c> when <c>protostar mcp</c> starts.</summary>
/// <remarks>
/// Outside every trace, as sign-in is (ADR 0006): <c>mcp</c> has no root span, and each MCP request is a trace of its own, so a
/// request made before any of them would start a trace that belongs to no one.
/// </remarks>
internal interface IRegistryProbe
{
    /// <summary>The registry's <c>/v1/meta</c>, or <c>null</c> when it did not answer with one.</summary>
    Task<RegistryMeta?> GetMetaAsync(Uri registry, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="IRegistryProbe"/>, over <see cref="RegistryClient"/>'s untraced client.</summary>
internal sealed class RegistryProbe : IRegistryProbe
{
    /// <inheritdoc />
    public async Task<RegistryMeta?> GetMetaAsync(Uri registry, CancellationToken cancellationToken)
    {
        using var client = new RegistryClient(registry);
        try
        {
            return await client.GetMetaAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, registry);
            return null;
        }
    }
}

/// <summary>Production <see cref="IRegistryForwarding"/>.</summary>
internal sealed class RegistryForwarding : IRegistryForwarding
{
    /// <summary>How long <c>protostar mcp</c> waits for <c>/v1/meta</c> before the local tools run.</summary>
    /// <remarks>
    /// A registry that is asleep (registry ADR 0015) gets its first <see cref="RegistryWakeUp.FirstWait"/>, then one more try for
    /// <see cref="RegistryWakeUp.Patience"/>; one that refuses the connection is not waited for at all. This is longer than a harness
    /// waits for a server to start, so <c>protostar mcp</c> does not wait for it before serving: past
    /// <see cref="WakingBridge.StartupWait"/> the <see cref="WakingBridge"/> serves while it goes on.
    /// </remarks>
    internal static readonly TimeSpan MetaTimeout = RegistryWakeUp.FirstWait + RegistryWakeUp.Patience;

    private readonly IRegistryProbe _meta;
    private readonly RegistryApi _api;
    private readonly IMcpTokenProvider _mcpTokens;
    private readonly IAccessTokenProvider _sessions;
    private readonly IProjectFactsResolver _facts;
    private readonly IProjectApi _projects;
    private readonly IMachineIdentity _machine;
    private readonly IMachineRegistration _registration;

    // The folder's project once found: the server runs in one folder, and a project's id does not change.
    private FolderProject? _folder;

    public RegistryForwarding(
        IRegistryProbe meta,
        RegistryApi api,
        IMcpTokenProvider mcpTokens,
        IAccessTokenProvider sessions,
        IProjectFactsResolver facts,
        IProjectApi projects,
        IMachineIdentity machine,
        IMachineRegistration registration)
    {
        _meta = meta;
        _api = api;
        _mcpTokens = mcpTokens;
        _sessions = sessions;
        _facts = facts;
        _projects = projects;
        _machine = machine;
        _registration = registration;
    }

    /// <summary>The machine to name in <c>Protostar-Machine</c> on every request to <c>/mcp</c>, or <c>null</c> to name none.</summary>
    /// <remarks>
    /// <para>
    /// Only for a browser sign-in: an access token's writes are already its own machine's, so it has nothing to name.
    /// </para>
    /// <para>
    /// Only for a machine registered with the registry, since a value that is not one of the user's machines is answered
    /// <c>400 unknown-machine</c> on every call. A machine not yet registered registers first, with the API session, as a push does;
    /// when that fails, or the session cannot be used, no header is sent and writes stay the sign-in client's, as before.
    /// </para>
    /// </remarks>
    internal async Task<Guid?> MachineForMcpAsync(Uri registry, CancellationToken cancellationToken)
    {
        try
        {
            var lookup = await _sessions.GetSessionAsync(registry, cancellationToken);
            if (lookup.IsAccessToken)
                return null;
            if (lookup is { State: SessionState.Current, Session: { } session })
                await _registration.EnsureAsync(registry, session.AccessToken, cancellationToken);
            return _machine.IsRegisteredWith(registry) ? _machine.Get().Id : null;
        }
        // A machine that cannot say whether it is registered names none; the proxy still runs.
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Forgets this machine's registration with <paramref name="registry"/> and registers it again; whether it is registered now.</summary>
    /// <remarks>
    /// For a registry that answered <c>unknown-machine</c> to a request that named this machine: it no longer knows it (removed there,
    /// say), so the registration this machine remembers is wrong. Forgotten even when registering again fails, so the next
    /// <c>protostar mcp</c> asks again instead of naming a machine the registry refuses.
    /// </remarks>
    internal async Task<bool> RegisterAgainAsync(Uri registry, CancellationToken cancellationToken)
    {
        _machine.ForgetRegistration(registry);
        var lookup = await _sessions.GetSessionAsync(registry, cancellationToken);
        if (!lookup.IsAccessToken && lookup is { State: SessionState.Current, Session: { } session })
            await _registration.EnsureAsync(registry, session.AccessToken, cancellationToken);
        return _machine.IsRegisteredWith(registry);
    }

    /// <inheritdoc />
    public async Task<ForwardingPlan> ConnectAsync(string? registryOption, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException)
        {
            return new ForwardingPlan(null, null, null);
        }

        using var meta = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        meta.CancelAfter(MetaTimeout);
        RegistryMeta? described;
        try
        {
            described = await _meta.GetMetaAsync(registry, meta.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            described = null;
        }
        // A certificate that is not the one trusted: the local tools run, and each refuses with the reason.
        catch (RegistryRefusedException ex)
        {
            return new ForwardingPlan(registry, null, ex.Message);
        }

        if (described is null)
            return new ForwardingPlan(registry, null, "The registry did not answer, so the local tools run; restart your agent once it is back.");
        // A registry this protostar will not use is not forwarded to (cli#372): the local tools run, and each refuses with the reason.
        if (ApiCompatibility.Check(described) is null && MinimumRegistry.Refusal(described, registry) is { } outdated)
            return new ForwardingPlan(registry, null, outdated);
        var token = await _mcpTokens.GetAsync(registry, cancellationToken);
        if (token.Token is null)
            return new ForwardingPlan(registry, null, token.Problem);

        try
        {
            var machine = await MachineForMcpAsync(registry, cancellationToken);
            var named = machine is { } id ? new McpMachineName(id, ct => RegisterAgainAsync(registry, ct)) : null;
            var client = await _api.ConnectMcpAsync(registry, _mcpTokens, named, cancellationToken);
            return new ForwardingPlan(registry, client, null);
        }
        // Whatever stops the connection (refused, a 401, an answer the SDK cannot read), the local server still serves the agent.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new ForwardingPlan(registry, null, $"Could not connect to the registry's MCP endpoint ({ex.Message}), so the local tools run.");
        }
    }

    /// <inheritdoc />
    public async Task<FolderProject> ResolveFolderAsync(Uri registry, string directory, CancellationToken cancellationToken)
    {
        if (_folder is { } found)
            return found;

        var lookup = await _sessions.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return new FolderProject(null, null, lookup.Problem ?? "This machine's sign-in could not be used to find the folder's project. Run `protostar auth login`.");

        var facts = _facts.Resolve(Path.GetFullPath(directory));
        var resolved = await _projects.ResolveProjectAsync(registry, session.AccessToken, _machine.Get().Id, facts, cancellationToken);
        if (!resolved.Ok)
            return new FolderProject(null, null, $"Could not find the folder's project: {resolved.Error}");
        return resolved.Value!.ProjectId is { } id
            ? _folder = new FolderProject(id, resolved.Value.Name, null)
            : new FolderProject(
                null,
                resolved.Value.Name,
                $"This folder has no project in the registry yet (it would be {resolved.Value.Name}): nothing from it is backed up. " +
                "Run `protostar sync` in it first, or name another project.");
    }
}

/// <summary>The one argument <c>protostar mcp</c> changes on its way to the registry: <c>project: "."</c>.</summary>
internal static class FolderArgument
{
    /// <summary>The argument's name.</summary>
    public const string Name = "project";

    /// <summary>Whether <paramref name="arguments"/> has <c>project</c> set to <c>.</c>, the folder the server runs in.</summary>
    public static bool NamesFolder(IDictionary<string, JsonElement>? arguments) =>
        arguments is not null &&
        arguments.TryGetValue(Name, out var value) &&
        value.ValueKind == JsonValueKind.String &&
        value.GetString()?.Trim() == ".";

    /// <summary>The arguments with <c>project</c> set to <paramref name="projectId"/>; every other argument as it came.</summary>
    public static Dictionary<string, JsonElement> WithProject(IDictionary<string, JsonElement> arguments, Guid projectId)
    {
        var rewritten = new Dictionary<string, JsonElement>(arguments)
        {
            [Name] = JsonSerializer.SerializeToElement(projectId.ToString()),
        };
        return rewritten;
    }
}
