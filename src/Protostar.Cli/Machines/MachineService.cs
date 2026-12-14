using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Machines;

/// <summary>Every machine that has backed something up, with what the registry holds from each.</summary>
internal interface IMachineService
{
    /// <summary>The signed-in user's machines, most recently seen first, each with its sessions, setup snapshot and memory.</summary>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    Task<MachineListResult> ListAsync(string? registry, CancellationToken cancellationToken);
}

/// <summary>One machine and what the registry holds from it.</summary>
/// <param name="ThisMachine">Whether it is the machine the command runs on.</param>
/// <param name="Sessions">How many of its sessions the registry holds, up to <see cref="MachineService.SessionLimit"/>; <c>null</c> when that could not be asked.</param>
/// <param name="Snapshot">Its setup snapshot; <c>null</c> when it has none, or <see cref="MachineListResult.SnapshotsKnown"/> is false.</param>
/// <param name="MemoryFiles">How many memory files it holds a copy of; <c>null</c> when that could not be asked.</param>
/// <param name="MemoryProjects">How many projects those files are in.</param>
internal sealed record MachineHoldings(
    RemoteMachine Machine, bool ThisMachine, int? Sessions, DateTimeOffset? LastSessionAt, RemoteSnapshot? Snapshot, int? MemoryFiles, int MemoryProjects)
{
    /// <summary>Whether <see cref="Sessions"/> stopped at the limit, so there are at least that many.</summary>
    public bool MoreSessions => Sessions >= MachineService.SessionLimit;
}

/// <summary>The machines, or why they could not be listed.</summary>
/// <param name="SnapshotsKnown">Whether the registry was asked for setup snapshots and answered; false leaves <see cref="MachineHoldings.Snapshot"/> unknown, not absent.</param>
internal sealed record MachineListResult(
    SessionSyncFailure Failure, string? Detail, Uri? Registry, IReadOnlyList<MachineHoldings> Machines, bool SnapshotsKnown = false);

/// <summary>Production <see cref="IMachineService"/>.</summary>
/// <remarks>
/// <para>
/// The registry's <c>GET /v1/machines</c> names the machines; what each holds comes from the lists the other commands use,
/// so nothing here is new to the registry: one page of sessions per machine (<c>sessions list --machine</c>), the setup
/// snapshots (<c>configs list</c>), and each project's memory files with the machines that hold a copy (<c>memories list</c>).
/// </para>
/// <para>
/// Only the machine list is required. A registry without snapshots or memory, or a request for either that fails, leaves
/// that column unknown rather than failing the command, since a person asking "which machines do I have" still gets the
/// answer. Requests for the parts run at the same time.
/// </para>
/// </remarks>
internal sealed class MachineService : IMachineService
{
    /// <summary>The most sessions counted per machine: one page of the registry's list.</summary>
    internal const int SessionLimit = 200;

    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly ITranscriptApi _transcripts;
    private readonly IConfigurationApi _snapshots;
    private readonly IMemoryApi _memory;
    private readonly IMachineIdentity _machine;

    public MachineService(
        IAccessTokenProvider tokens, IRegistryCapabilities capabilities, ITranscriptApi transcripts, IConfigurationApi snapshots, IMemoryApi memory,
        IMachineIdentity machine)
    {
        _tokens = tokens;
        _capabilities = capabilities;
        _transcripts = transcripts;
        _snapshots = snapshots;
        _memory = memory;
        _machine = machine;
    }

    /// <inheritdoc />
    public async Task<MachineListResult> ListAsync(string? registryOption, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException ex)
        {
            return new MachineListResult(SessionSyncFailure.InvalidRegistry, ex.Message, null, []);
        }

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return new MachineListResult(SessionSyncService.SessionFailure(lookup.State), lookup.Problem, registry, []);
        var check = await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Sessions);
        if (!check.Ok)
            return new MachineListResult(SessionSyncService.CheckFailure(check), check.Detail, registry, []);

        var token = session.AccessToken;
        var listed = await _transcripts.ListMachinesAsync(registry, token, cancellationToken);
        if (!listed.Ok)
            return new MachineListResult(SessionSyncFailure.RegistryUnreachable, listed.Error, registry, []);
        var machines = listed.Value!;

        var sessions = machines.Select(m => _transcripts.ListAsync(registry, token, new TranscriptListQuery(null, m.Id, null, null, SessionLimit), cancellationToken)).ToList();
        var snapshots = check.Supports(RegistryCapability.ConfigSnapshots) == CapabilitySupport.Missing
            ? Task.FromResult<ConfigReply<IReadOnlyList<RemoteSnapshot>>?>(null)
            : SnapshotsAsync();
        var memory = check.Supports(RegistryCapability.Memory) == CapabilitySupport.Missing
            ? Task.FromResult<Dictionary<Guid, (int Files, int Projects)>?>(null)
            : MemoryByMachineAsync(registry, token, cancellationToken);
        await Task.WhenAll([.. sessions, snapshots, memory]);

        // Typed as nullable so a registry without snapshots can stand in as null: unknown, never none.
        async Task<ConfigReply<IReadOnlyList<RemoteSnapshot>>?> SnapshotsAsync() => await _snapshots.ListSnapshotsAsync(registry, token, cancellationToken);

        var snapshotList = snapshots.Result is { Ok: true, Value: { } found } ? found : null;
        var held = memory.Result;
        var thisMachine = _machine.Get().Id;
        var rows = machines.Select((m, i) =>
        {
            var page = sessions[i].Result;
            var copies = held is null ? ((int, int)?)null : held.GetValueOrDefault(m.Id);
            return new MachineHoldings(
                m, m.Id == thisMachine,
                page.Ok ? page.Value!.Count : null,
                page.Ok ? page.Value!.Max(t => t.LastActivityAt) : null,
                snapshotList?.FirstOrDefault(s => s.MachineId == m.Id),
                copies?.Item1, copies?.Item2 ?? 0);
        }).ToList();
        return new MachineListResult(SessionSyncFailure.None, null, registry, rows, SnapshotsKnown: snapshotList is not null);
    }

    // Each machine's live memory copies: how many files, in how many projects. Null when any project could not be read,
    // since a count missing one project would be wrong without saying so.
    private async Task<Dictionary<Guid, (int Files, int Projects)>?> MemoryByMachineAsync(Uri registry, string token, CancellationToken cancellationToken)
    {
        var projects = await _memory.ListMemoryProjectsAsync(registry, token, cancellationToken);
        if (!projects.Ok)
            return null;
        var files = await Task.WhenAll(projects.Value!.Select(p => _memory.ListMemoryFilesAsync(registry, token, p.ProjectId, cancellationToken)));
        if (files.Any(f => !f.Ok))
            return null;

        return files
            .SelectMany(f => f.Value!.Files
                .Where(file => file.DeletedAt is null)
                .SelectMany(file => file.Copies.Where(c => c.DeletedAt is null).Select(c => (c.MachineId, Project: f.Value.ProjectId, file.Path)))
                .Distinct())
            .GroupBy(c => c.MachineId)
            .ToDictionary(g => g.Key, g => (g.Count(), g.Select(c => c.Project).Distinct().Count()));
    }
}
