using Protostar.Cli.Auth;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Clusters;

/// <summary>Reads and changes the user's clusters in the registry, for <c>protostar clusters</c>. Nothing on this machine changes.</summary>
internal interface IClusterService
{
    /// <summary>Every cluster, by name.</summary>
    Task<ClusterRun<IReadOnlyList<RemoteCluster>>> ListAsync(string? registry, CancellationToken cancellationToken);

    /// <summary>One cluster.</summary>
    Task<ClusterRun<RemoteCluster>> ShowAsync(string? registry, string name, CancellationToken cancellationToken);

    /// <summary>What the cluster <paramref name="name"/> covers, by id, when the registry lists <c>cluster-coverage</c>.</summary>
    /// <returns>The run; its value is <c>null</c> and it is <see cref="ClusterRun{T}.Ok"/> with nothing asked when the registry does not list it.</returns>
    Task<ClusterRun<ClusterCoverage>> CoverageAsync(string? registry, string name, CancellationToken cancellationToken);

    /// <summary>Creates an empty cluster.</summary>
    Task<ClusterRun<RemoteCluster>> CreateAsync(string? registry, string name, CancellationToken cancellationToken);

    /// <summary>Renames a cluster, which keeps its members.</summary>
    Task<ClusterRun<RemoteCluster>> RenameAsync(string? registry, string name, string newName, CancellationToken cancellationToken);

    /// <summary>Deletes a cluster and none of its members.</summary>
    Task<ClusterRun<bool>> DeleteAsync(string? registry, string name, CancellationToken cancellationToken);

    /// <summary>Adds every item in <paramref name="items"/> (see <see cref="ClusterItemSyntax"/>), or none, creating the cluster when there is none of that name.</summary>
    /// <param name="directory">The folder <c>project:.</c> stands for.</param>
    Task<ClusterRun<ClusterChange>> AddAsync(string? registry, string name, IReadOnlyList<string> items, string directory, CancellationToken cancellationToken);

    /// <summary>Removes every item in <paramref name="items"/>, or none.</summary>
    /// <param name="directory">The folder <c>project:.</c> stands for.</param>
    Task<ClusterRun<ClusterChange>> RemoveAsync(string? registry, string name, IReadOnlyList<string> items, string directory, CancellationToken cancellationToken);
}

/// <summary>The outcome of a cluster command.</summary>
/// <param name="Value">The result, when <paramref name="Ok"/>.</param>
/// <param name="Ok">Whether it was done.</param>
/// <param name="Failure">Why the registry could not be asked; <see cref="SessionSyncFailure.None"/> when it refused instead.</param>
/// <param name="Detail">The failure's message, where it has one.</param>
/// <param name="Registry">The registry asked; <c>null</c> when the URL was invalid.</param>
/// <param name="Refusal">Why the registry refused.</param>
internal sealed record ClusterRun<T>(T? Value, bool Ok, SessionSyncFailure Failure, string? Detail, Uri? Registry, ClusterRefusal? Refusal);

/// <summary>Production <see cref="IClusterService"/>.</summary>
internal sealed class ClusterService : IClusterService
{
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IClusterApi _api;
    private readonly IProjectApi _projects;
    private readonly IProjectFactsResolver _facts;
    private readonly IMachineIdentity _machine;

    public ClusterService(
        IAccessTokenProvider tokens, IRegistryCapabilities capabilities, IClusterApi api, IProjectApi projects, IProjectFactsResolver facts, IMachineIdentity machine)
    {
        _tokens = tokens;
        _capabilities = capabilities;
        _api = api;
        _projects = projects;
        _facts = facts;
        _machine = machine;
    }

    /// <inheritdoc />
    public Task<ClusterRun<IReadOnlyList<RemoteCluster>>> ListAsync(string? registry, CancellationToken cancellationToken) =>
        RunAsync(registry, (url, token) => _api.ListClustersAsync(url, token, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<ClusterRun<RemoteCluster>> ShowAsync(string? registry, string name, CancellationToken cancellationToken) =>
        RunAsync(registry, name, (url, token) => _api.GetClusterAsync(url, token, name, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<ClusterRun<ClusterCoverage>> CoverageAsync(string? registry, string name, CancellationToken cancellationToken) =>
        RunAsync(registry, name, async (url, token) =>
            (await _capabilities.RequireAsync(url, cancellationToken)).Supports(RegistryCapability.ClusterCoverage) == CapabilitySupport.Listed
                ? await _api.GetClusterCoverageAsync(url, token, name, cancellationToken)
                : new ClusterReply<ClusterCoverage>(null, null, true), cancellationToken);

    /// <inheritdoc />
    public Task<ClusterRun<RemoteCluster>> CreateAsync(string? registry, string name, CancellationToken cancellationToken) =>
        RunAsync(registry, (url, token) => _api.CreateClusterAsync(url, token, name, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<ClusterRun<RemoteCluster>> RenameAsync(string? registry, string name, string newName, CancellationToken cancellationToken) =>
        RunAsync(registry, name, (url, token) => _api.RenameClusterAsync(url, token, name, newName, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<ClusterRun<bool>> DeleteAsync(string? registry, string name, CancellationToken cancellationToken) =>
        RunAsync(registry, name, (url, token) => _api.DeleteClusterAsync(url, token, name, cancellationToken), cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// A cluster that does not exist yet is created first, as people expect of "add to" (cli#326). When the items are then
    /// refused, the cluster just made is deleted again, so a refusal still changes nothing.
    /// </remarks>
    public Task<ClusterRun<ClusterChange>> AddAsync(
        string? registry, string name, IReadOnlyList<string> items, string directory, CancellationToken cancellationToken) =>
        ChangeAsync(registry, name, items, directory, async (url, token, parsed) =>
        {
            var added = await _api.AddClusterMembersAsync(url, token, name, parsed, cancellationToken);
            if (added.Refusal?.Type != ClusterRefusal.UnknownCluster)
                return added;

            var created = await _api.CreateClusterAsync(url, token, name, cancellationToken);
            if (!created.Ok)
                return new ClusterReply<ClusterChange>(default, created.Refusal, false);
            added = await _api.AddClusterMembersAsync(url, token, name, parsed, cancellationToken);
            if (added is { Ok: true, Value: { } change })
                return added with { Value = change with { Created = true } };
            await _api.DeleteClusterAsync(url, token, name, cancellationToken);
            return added;
        }, cancellationToken);

    /// <inheritdoc />
    public Task<ClusterRun<ClusterChange>> RemoveAsync(
        string? registry, string name, IReadOnlyList<string> items, string directory, CancellationToken cancellationToken) =>
        ChangeAsync(registry, name, items, directory, (url, token, parsed) => _api.RemoveClusterMembersAsync(url, token, name, parsed, cancellationToken), cancellationToken);

    private Task<ClusterRun<ClusterChange>> ChangeAsync(
        string? registry, string name, IReadOnlyList<string> items, string directory,
        Func<Uri, string, IReadOnlyList<ClusterItem>, Task<ClusterReply<ClusterChange>>> change, CancellationToken cancellationToken) =>
        RunAsync(registry, name, async (url, token) =>
        {
            var parsed = items.Select(ClusterItemSyntax.Parse).ToList();
            if (parsed.Any(i => i.Kind == ClusterItemKind.Configuration))
            {
                // An older registry would answer that it has no such item, which reads as a typo rather than its age.
                var check = await _capabilities.RequireListedAsync(url, cancellationToken, RegistryCapability.ClusterConfigurations);
                if (!check.Ok)
                    return Refused<ClusterChange>(check.Detail ?? "The registry is too old to keep a configuration in a cluster.");
            }

            var here = new ClusterItem(ClusterItemKind.Project, ClusterItemSyntax.ThisFolder);
            if (parsed.Contains(here))
            {
                var resolved = await _projects.ResolveProjectAsync(url, token, _machine.Get().Id, _facts.Resolve(Path.GetFullPath(directory)), cancellationToken);
                if (!resolved.Ok)
                    return Refused<ClusterChange>(resolved.Error!);
                if (resolved.Value!.ProjectId is not { } id)
                    return Refused<ClusterChange>($"This folder's project, {resolved.Value.Name}, is not in the registry yet. Back something up from here first, with `protostar sessions push` or `protostar skills push`.");
                parsed = parsed.Select(i => i == here ? i with { Name = id.ToString() } : i).ToList();
            }

            return await change(url, token, parsed);
        }, cancellationToken);

    // An existing cluster's name is never one of these, and in a URL they would lead to another endpoint.
    private Task<ClusterRun<T>> RunAsync<T>(string? registry, string name, Func<Uri, string, Task<ClusterReply<T>>> call, CancellationToken cancellationToken) =>
        RunAsync(
            registry,
            (url, token) => string.IsNullOrWhiteSpace(name) || name is "." or ".."
                ? Task.FromResult(Refused<T>($"You have no cluster named '{name}'.", ClusterRefusal.UnknownCluster))
                : call(url, token),
            cancellationToken);

    private async Task<ClusterRun<T>> RunAsync<T>(string? registryOption, Func<Uri, string, Task<ClusterReply<T>>> call, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException ex)
        {
            return new ClusterRun<T>(default, false, SessionSyncFailure.InvalidRegistry, ex.Message, null, null);
        }

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return new ClusterRun<T>(default, false, SessionSyncService.SessionFailure(lookup.State), lookup.Problem, registry, null);

        // Strict: a registry that lists no capabilities is older than clusters.
        var check = await _capabilities.RequireListedAsync(registry, cancellationToken, RegistryCapability.Clusters);
        if (!check.Ok)
            return new ClusterRun<T>(default, false, SessionSyncService.CheckFailure(check), check.Detail, registry, null);

        var reply = await call(registry, session.AccessToken);
        var failure = reply.Ok || reply.Refusal is not null ? SessionSyncFailure.None : SessionSyncFailure.RegistryUnreachable;
        return new ClusterRun<T>(reply.Value, reply.Ok, failure, null, registry, reply.Refusal);
    }

    private static ClusterReply<T> Refused<T>(string title, string? type = null) => new(default, new ClusterRefusal(type, title), false);
}
