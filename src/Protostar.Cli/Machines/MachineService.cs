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

    /// <summary>Renames a machine in the registry: this one, or the one <paramref name="machine"/> names.</summary>
    /// <remarks>
    /// The registry keeps one name per machine, and every list, history and search shows it. Renaming this machine also keeps
    /// the name in <c>machine.json</c>, so its next registration sends it rather than the old one.
    /// </remarks>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="name">The new name, trimmed.</param>
    /// <param name="machine">Another machine's id, the start of it, or its name; <c>null</c> for this machine.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    Task<MachineRenameResult> RenameAsync(string? registry, string name, string? machine, CancellationToken cancellationToken);
}

/// <summary>A renamed machine, or why it was not renamed.</summary>
/// <param name="Before">The machine as the registry had it; <c>null</c> for this machine when it was not registered yet.</param>
/// <param name="Candidates">The machines <c>--machine</c> could mean, when it was not found or matched several.</param>
internal sealed record MachineRenameResult(
    SessionSyncFailure Failure, string? Detail, Uri? Registry, Guid MachineId, RemoteMachine? Before, string Name, bool ThisMachine,
    IReadOnlyList<RemoteMachine> Candidates)
{
    /// <summary>Whether <c>--machine</c> matched no machine, or more than one.</summary>
    public bool NoMatch => Failure == SessionSyncFailure.None && Detail is not null;

    public bool Renamed => Failure == SessionSyncFailure.None && Detail is null;
}

/// <summary>One machine and what the registry holds from it.</summary>
/// <param name="ThisMachine">Whether it is the machine the command runs on.</param>
/// <param name="Sessions">How many of its sessions the registry holds, up to <see cref="MachineService.SessionLimit"/>; <c>null</c> when that could not be asked.</param>
/// <param name="Snapshot">Its setup snapshot; <c>null</c> when it has none, or <see cref="MachineListResult.SnapshotsKnown"/> is false.</param>
/// <param name="MemoryFiles">How many memory files it backed up, a version of each at least; <c>null</c> when that could not be asked.</param>
/// <param name="MemoryProjects">How many projects those files are in.</param>
/// <param name="MemoryPulled">How many memory files it holds a copy of only because it pulled them: it never backed up a version.</param>
internal sealed record MachineHoldings(
    RemoteMachine Machine, bool ThisMachine, int? Sessions, DateTimeOffset? LastSessionAt, RemoteSnapshot? Snapshot, int? MemoryFiles, int MemoryProjects,
    int MemoryPulled = 0)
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
            ? Task.FromResult<Dictionary<Guid, MemoryHeld>?>(null)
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
            var copies = held?.GetValueOrDefault(m.Id) ?? (held is null ? null : new MemoryHeld(0, 0, 0));
            return new MachineHoldings(
                m, m.Id == thisMachine,
                page.Ok ? page.Value!.Count : null,
                page.Ok ? page.Value!.Max(t => t.LastActivityAt) : null,
                snapshotList?.FirstOrDefault(s => s.MachineId == m.Id),
                copies?.Files, copies?.Projects ?? 0, copies?.Pulled ?? 0);
        }).ToList();
        return new MachineListResult(SessionSyncFailure.None, null, registry, rows, SnapshotsKnown: snapshotList is not null);
    }

    /// <inheritdoc />
    public async Task<MachineRenameResult> RenameAsync(string? registryOption, string name, string? machine, CancellationToken cancellationToken)
    {
        var here = _machine.Get();
        MachineRenameResult Fail(SessionSyncFailure failure, string? detail, Uri? registry) => new(failure, detail, registry, here.Id, null, name, false, []);

        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException ex)
        {
            return Fail(SessionSyncFailure.InvalidRegistry, ex.Message, null);
        }

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return Fail(SessionSyncService.SessionFailure(lookup.State), lookup.Problem, registry);
        if (lookup.ReadOnly)
            return Fail(SessionSyncFailure.ReadOnlyToken, null, registry);
        var check = await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Sessions);
        if (!check.Ok)
            return Fail(SessionSyncService.CheckFailure(check), check.Detail, registry);

        var listed = await _transcripts.ListMachinesAsync(registry, session.AccessToken, cancellationToken);
        if (!listed.Ok)
            return Fail(SessionSyncFailure.RegistryUnreachable, listed.Error, registry);

        // Read again: a token's machine is known only once the registry has described the token, which the session lookup did.
        here = _machine.Get();
        var target = here.Id;
        if (machine is not null)
        {
            var matches = Match(listed.Value!, machine.Trim());
            if (matches.Count != 1)
            {
                var detail = matches.Count == 0 ? $"No machine has the id or name '{machine.Trim()}'." : $"'{machine.Trim()}' could mean {matches.Count} machines.";
                return new MachineRenameResult(SessionSyncFailure.None, detail, registry, Guid.Empty, null, name, false, matches.Count == 0 ? listed.Value! : matches);
            }

            target = matches[0].Id;
        }

        var before = listed.Value!.FirstOrDefault(m => m.Id == target);
        var thisMachine = target == here.Id;
        var registered = await _transcripts.RegisterMachineAsync(registry, session.AccessToken, target, name, before?.OperatingSystem ?? here.OperatingSystem, cancellationToken);
        if (!registered.Ok)
            return Fail(SessionSyncFailure.RegistryUnreachable, registered.Error, registry);

        if (thisMachine)
        {
            _machine.Rename(name);
            _machine.MarkRegistered(registry);
        }

        return new MachineRenameResult(SessionSyncFailure.None, null, registry, target, before, name, thisMachine, []);
    }

    // A full id, the start of one (as tables print it), or a name, ignoring case. An exact id wins outright.
    private static List<RemoteMachine> Match(IReadOnlyList<RemoteMachine> machines, string wanted)
    {
        if (Guid.TryParse(wanted, out var id))
            return [.. machines.Where(m => m.Id == id)];
        var byName = machines.Where(m => string.Equals(m.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byName.Count > 0)
            return byName;
        return wanted.Length >= 4
            ? [.. machines.Where(m => m.Id.ToString().StartsWith(wanted, StringComparison.OrdinalIgnoreCase))]
            : [];
    }

    // What each machine holds of the live memory files: those it backed up (sent a version of), in how many projects, and those
    // it holds only because it pulled them. Null when any project could not be read, since a count missing one project would be
    // wrong without saying so.
    private async Task<Dictionary<Guid, MemoryHeld>?> MemoryByMachineAsync(Uri registry, string token, CancellationToken cancellationToken)
    {
        var projects = await _memory.ListMemoryProjectsAsync(registry, token, cancellationToken);
        if (!projects.Ok)
            return null;
        var files = await Task.WhenAll(projects.Value!.Select(p => _memory.ListMemoryFilesAsync(registry, token, p.ProjectId, cancellationToken)));
        if (files.Any(f => !f.Ok))
            return null;

        var live = files.SelectMany(f => f.Value!.Files.Where(file => file.DeletedAt is null).Select(file => (Project: f.Value.ProjectId, File: file))).ToList();
        var sent = live
            .SelectMany(l => l.File.Versions.Where(v => v.MachineId is not null).Select(v => (MachineId: v.MachineId!.Value, l.Project, l.File.Path)))
            .Distinct()
            .ToList();
        var pulled = live
            .SelectMany(l => l.File.Copies.Where(c => c.DeletedAt is null).Select(c => (c.MachineId, l.Project, l.File.Path)))
            .Distinct()
            .Except(sent)
            .ToList();
        return sent.Select(s => s.MachineId).Concat(pulled.Select(p => p.MachineId)).Distinct().ToDictionary(
            m => m,
            m => new MemoryHeld(
                sent.Count(s => s.MachineId == m),
                sent.Where(s => s.MachineId == m).Select(s => s.Project).Distinct().Count(),
                pulled.Count(p => p.MachineId == m)));
    }

    private sealed record MemoryHeld(int Files, int Projects, int Pulled);
}
