using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Configurations;

/// <summary>Backs up this machine's harness setup as its snapshot, and lists, shows and deletes snapshots, for <c>protostar config</c>.</summary>
internal interface IConfigurationService
{
    /// <summary>Sends this machine's snapshot, or nothing when the registry already holds the same one.</summary>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="harnessHome">The <c>--harness-home</c> option.</param>
    /// <param name="cancellationToken">Cancels the push.</param>
    Task<ConfigRun<ConfigPush>> PushAsync(string? registry, string? harnessHome, CancellationToken cancellationToken);

    /// <summary>Every machine's snapshot.</summary>
    Task<ConfigRun<IReadOnlyList<RemoteSnapshot>>> ListAsync(string? registry, CancellationToken cancellationToken);

    /// <summary>One machine's snapshot, redacted.</summary>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="machine">A machine's name or id, as <c>--machine</c> gives it.</param>
    /// <param name="version">The version; <c>null</c> for the current one.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<ConfigRun<SnapshotContent>> ShowAsync(string? registry, string machine, int? version, CancellationToken cancellationToken);

    /// <summary>Finds the snapshot <paramref name="machine"/> names, so a delete can say what it is about to delete.</summary>
    Task<ConfigRun<RemoteSnapshot>> FindAsync(string? registry, string machine, CancellationToken cancellationToken);

    /// <summary>Deletes the snapshot of <paramref name="machineId"/> with its history; the machine stays.</summary>
    Task<ConfigRun<bool>> DeleteAsync(string? registry, Guid machineId, CancellationToken cancellationToken);
}

/// <summary>The outcome of a <c>config</c> command.</summary>
/// <param name="Value">The result, when <paramref name="Ok"/>.</param>
/// <param name="Ok">Whether it was done.</param>
/// <param name="Failure">Why the registry could not be asked; <see cref="SessionSyncFailure.None"/> when it or this machine refused instead.</param>
/// <param name="Detail">The failure's message, where it has one.</param>
/// <param name="Registry">The registry asked; <c>null</c> when the URL was invalid.</param>
/// <param name="Refusal">Why the registry, or this CLI before asking it, refused.</param>
internal sealed record ConfigRun<T>(T? Value, bool Ok, SessionSyncFailure Failure, string? Detail, Uri? Registry, ConfigRefusal? Refusal)
{
    /// <summary>The snapshots a <c>--machine</c> that fit none, or more than one, could have meant.</summary>
    public IReadOnlyList<RemoteSnapshot> Candidates { get; init; } = [];
}

/// <summary>What <c>config push</c> did.</summary>
/// <param name="Sent">Whether a document was sent; <c>false</c> when the registry already held this one.</param>
/// <param name="Created">Whether the registry stored a new version.</param>
/// <param name="Version">The snapshot's version now.</param>
/// <param name="Entries">How many entries it has.</param>
/// <param name="HeldBack">Every value kept on this machine.</param>
/// <param name="Notes">What the harness left out and why.</param>
/// <param name="Machine">This machine.</param>
/// <param name="Skipped">Folders whose local-scope MCP servers were not backed up, because the registry has no project for them.</param>
internal sealed record ConfigPush(
    bool Sent, bool Created, int Version, int Entries, IReadOnlyList<HeldBackValue> HeldBack, IReadOnlyList<string> Notes, MachineInfo Machine,
    IReadOnlyList<SkippedFolder> Skipped);

/// <summary>Production <see cref="IConfigurationService"/>.</summary>
internal sealed class ConfigurationService : IConfigurationService
{
    /// <summary>The <c>--machine</c> refusal for a name or id that fits no snapshot, or more than one; local, not the registry's.</summary>
    public const string MachineNotFound = "machine-not-found";

    /// <inheritdoc cref="MachineNotFound"/>
    public const string MachineAmbiguous = "machine-ambiguous";

    private const string Harness = "claude-code";

    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IConfigurationApi _api;
    private readonly ITranscriptApi _machines;
    private readonly IMachineIdentity _machine;
    private readonly IHarnessCatalog _catalog;
    private readonly IProjectFactsResolver _projects;
    private readonly IProjectApi _projectApi;

    public ConfigurationService(
        IAccessTokenProvider tokens, IRegistryCapabilities capabilities, IConfigurationApi api, ITranscriptApi machines, IMachineIdentity machine,
        IHarnessCatalog catalog, IProjectFactsResolver projects, IProjectApi projectApi)
    {
        _projects = projects;
        _projectApi = projectApi;
        _tokens = tokens;
        _capabilities = capabilities;
        _api = api;
        _machines = machines;
        _machine = machine;
        _catalog = catalog;
    }

    /// <inheritdoc />
    public async Task<ConfigRun<ConfigPush>> PushAsync(string? registryOption, string? harnessHome, CancellationToken cancellationToken)
    {
        if (_catalog.ById(Harness) is not { } harness || harness is not IConfigurationCapability configuration || !harness.TryLocate(harnessHome, out var location))
            return Refused<ConfigPush>(null, $"Claude Code was not found on this machine, so there is no setup to back up.");

        var read = configuration.ReadConfiguration(location);

        return await RunAsync(registryOption, write: true, async (registry, token) =>
        {
            var machine = _machine.Get();
            if (!_machine.IsRegisteredWith(registry) && !await RegisterAsync(registry, token, machine, cancellationToken))
                return new ConfigReply<ConfigPush>(default, null, false);

            // Local-scope MCP servers are keyed by project, which only the registry can say.
            var places = await PlaceFoldersAsync(registry, token, machine.Id, read.LocalMcpServers, cancellationToken);
            if (places.Refusal is not null)
                return new ConfigReply<ConfigPush>(default, places.Refusal, false);
            var local = LocalMcpServers.Place(read.LocalMcpServers, places.Value!);
            var document = ConfigurationDocument.Build(
                Harness, read with { Entries = [.. read.Entries, .. local.Entries] }, ignoreCase: OperatingSystem.IsWindows());

            ConfigPush Pushed(bool sent, bool created, int version) =>
                new(sent, created, version, document.EntryCount, document.HeldBack, [.. read.Notes, .. local.Notes], machine, local.Skipped);

            // The registry's hash of its current version is this machine's own when nothing changed: then nothing is sent.
            var listed = await _api.ListSnapshotsAsync(registry, token, cancellationToken);
            if (!listed.Ok)
                return new ConfigReply<ConfigPush>(default, listed.Refusal, false);
            if (listed.Value!.FirstOrDefault(s => s.MachineId == machine.Id && s.Harness == Harness) is { } current && current.DocumentHash == document.Hash)
                return new ConfigReply<ConfigPush>(Pushed(false, false, current.Version), null, true);

            var pushed = await _api.PushSnapshotAsync(registry, token, machine.Id, document.ToPush(), cancellationToken);
            if (pushed.Refusal?.Type == ConfigRefusal.UnknownMachine && await RegisterAsync(registry, token, machine, cancellationToken))
                pushed = await _api.PushSnapshotAsync(registry, token, machine.Id, document.ToPush(), cancellationToken);
            return pushed.Ok
                ? new ConfigReply<ConfigPush>(Pushed(true, pushed.Value!.Status == "created", pushed.Value.Version), null, true)
                : new ConfigReply<ConfigPush>(default, pushed.Refusal, false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ConfigRun<IReadOnlyList<RemoteSnapshot>>> ListAsync(string? registry, CancellationToken cancellationToken) =>
        RunAsync(registry, write: false, (url, token) => _api.ListSnapshotsAsync(url, token, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public async Task<ConfigRun<SnapshotContent>> ShowAsync(string? registry, string machine, int? version, CancellationToken cancellationToken)
    {
        var found = await FindAsync(registry, machine, cancellationToken);
        if (!found.Ok)
            return new ConfigRun<SnapshotContent>(default, false, found.Failure, found.Detail, found.Registry, found.Refusal) { Candidates = found.Candidates };
        return await RunAsync(registry, write: false, (url, token) => _api.GetSnapshotAsync(url, token, found.Value!.MachineId, version, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigRun<RemoteSnapshot>> FindAsync(string? registry, string machine, CancellationToken cancellationToken)
    {
        var listed = await ListAsync(registry, cancellationToken);
        if (!listed.Ok)
            return new ConfigRun<RemoteSnapshot>(default, false, listed.Failure, listed.Detail, listed.Registry, listed.Refusal);

        var snapshots = listed.Value!.Where(s => s.Harness == Harness).ToList();
        var matches = Guid.TryParse(machine, out var id)
            ? snapshots.Where(s => s.MachineId == id).ToList()
            : snapshots.Where(s => string.Equals(s.MachineName, machine.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            1 => new ConfigRun<RemoteSnapshot>(matches[0], true, SessionSyncFailure.None, null, listed.Registry, null),
            0 => new ConfigRun<RemoteSnapshot>(default, false, SessionSyncFailure.None, null, listed.Registry,
                new ConfigRefusal(MachineNotFound, $"No machine called '{machine}' has a snapshot.")) { Candidates = snapshots },
            _ => new ConfigRun<RemoteSnapshot>(default, false, SessionSyncFailure.None, null, listed.Registry,
                new ConfigRefusal(MachineAmbiguous, $"{matches.Count} machines are called '{machine}'. Name one by its id.")) { Candidates = matches },
        };
    }

    /// <inheritdoc />
    public Task<ConfigRun<bool>> DeleteAsync(string? registry, Guid machineId, CancellationToken cancellationToken) =>
        RunAsync(registry, write: true, (url, token) => _api.DeleteSnapshotAsync(url, token, machineId, cancellationToken), cancellationToken);

    // Asks the registry which project each folder with local-scope MCP servers is in. A folder that is gone is not asked:
    // the resolver would walk up to an ancestor, whose project is not the folder's.
    private async Task<ConfigReply<IReadOnlyDictionary<string, FolderPlace>>> PlaceFoldersAsync(
        Uri registry, string token, Guid machineId, IReadOnlyList<HarnessLocalMcpServer> servers, CancellationToken cancellationToken)
    {
        var places = new Dictionary<string, FolderPlace>(StringComparer.Ordinal);
        foreach (var folder in servers.Select(s => s.Folder).Distinct(StringComparer.Ordinal))
        {
            if (!Directory.Exists(folder))
            {
                places[folder] = new FolderPlace(folder, null, null, false, "the folder is not on this machine any more");
                continue;
            }

            var facts = _projects.Resolve(folder);
            var resolved = await _projectApi.ResolveProjectAsync(registry, token, machineId, facts, cancellationToken);
            if (!resolved.Ok)
            {
                return new ConfigReply<IReadOnlyDictionary<string, FolderPlace>>(default,
                    new ConfigRefusal(null, $"Could not ask the registry which project {folder} is in, so nothing was sent: {resolved.Error}"), false);
            }

            var main = facts.MainWorktree is { } mainWorktree && SamePath(mainWorktree, facts.Directory);
            places[folder] = resolved.Value!.ProjectId is { } id
                ? new FolderPlace(folder, id, resolved.Value.Name, main, null)
                : new FolderPlace(folder, null, null, main, "the registry has no project for it yet; backing up a session from it makes one");
        }

        return new ConfigReply<IReadOnlyDictionary<string, FolderPlace>>(places, null, true);
    }

    private static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private async Task<bool> RegisterAsync(Uri registry, string token, MachineInfo machine, CancellationToken cancellationToken)
    {
        var registered = await _machines.RegisterMachineAsync(registry, token, machine.Id, machine.Name, machine.OperatingSystem, cancellationToken);
        if (registered.Ok)
            _machine.MarkRegistered(registry);
        return registered.Ok;
    }

    // write: a read-only access token is refused here, before anything is read from or sent to the registry.
    private async Task<ConfigRun<T>> RunAsync<T>(string? registryOption, bool write, Func<Uri, string, Task<ConfigReply<T>>> call, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException ex)
        {
            return new ConfigRun<T>(default, false, SessionSyncFailure.InvalidRegistry, ex.Message, null, null);
        }

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return new ConfigRun<T>(default, false, SessionSyncService.SessionFailure(lookup.State), lookup.Problem, registry, null);
        if (write && lookup.ReadOnly)
            return new ConfigRun<T>(default, false, SessionSyncFailure.ReadOnlyToken, null, registry, null);

        // Strict: a registry that lists no capabilities is older than snapshots, and its answer to a push could not be trusted.
        var check = await _capabilities.RequireListedAsync(registry, cancellationToken, RegistryCapability.ConfigSnapshots);
        if (!check.Ok)
            return new ConfigRun<T>(default, false, SessionSyncService.CheckFailure(check), check.Detail, registry, null);

        var reply = await call(registry, session.AccessToken);
        var failure = reply.Ok || reply.Refusal is not null ? SessionSyncFailure.None : SessionSyncFailure.RegistryUnreachable;
        return new ConfigRun<T>(reply.Value, reply.Ok, failure, null, registry, reply.Refusal);
    }

    private static ConfigRun<T> Refused<T>(Uri? registry, string title) =>
        new(default, false, SessionSyncFailure.None, null, registry, new ConfigRefusal(null, title));
}
