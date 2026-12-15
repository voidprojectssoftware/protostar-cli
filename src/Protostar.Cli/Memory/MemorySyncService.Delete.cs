using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Memory;

/// <summary>Which memory file to delete, and whether its versions go too.</summary>
/// <param name="Registry">The <c>--registry</c> option, or <c>null</c> for the environment or default.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="Project">The project's id, text in its name, or <c>.</c> for <paramref name="Directory"/>'s project.</param>
/// <param name="Path">The file's path in the project's memory folder.</param>
/// <param name="AllVersions">Erase every version for good, rather than keep them.</param>
/// <param name="Directory">The folder the command runs in: what <c>.</c> stands for, and a checkout whose copy is named in the question.</param>
/// <param name="Id">The file's id (registry ADR 0009) instead of <paramref name="Project"/> and <paramref name="Path"/>, which are then filled in from the registry.</param>
internal sealed record MemoryDeleteRequest(string? Registry, string? HarnessHome, string Project, string Path, bool AllVersions, string? Directory, MemoryFileId? Id = null);

/// <summary>A memory file found for a delete: what the question names before anything changes.</summary>
/// <param name="Versions">How many versions the registry keeps of it.</param>
/// <param name="AlreadyDeleted">Whether it was already deleted from the registry, its versions kept.</param>
/// <param name="CopiesHere">This machine's copies of it, as full paths: none is deleted.</param>
internal sealed record MemoryDeleteTarget(
    MemoryDeleteRequest Request, Uri Registry, string AccessToken, Guid ProjectId, string ProjectName,
    int Versions, bool AlreadyDeleted, IReadOnlyList<string> CopiesHere);

/// <summary>How a memories delete ended.</summary>
internal enum MemoryDeleteOutcome
{
    /// <summary>Deleted for every machine; its versions are kept.</summary>
    Deleted,

    /// <summary>Every version was erased.</summary>
    Erased,

    /// <summary>It already was deleted (without <c>--all-versions</c>) or erased; nothing changed.</summary>
    AlreadyDone,

    /// <summary>The project or the file is not in the registry; <see cref="MemoryDeleteResult.Detail"/> says which.</summary>
    NotFound,

    /// <summary>The project's name matches more than one project; <see cref="MemoryDeleteResult.Candidates"/> lists them.</summary>
    Ambiguous,

    /// <summary>The registry could not be asked, or refused; <see cref="MemoryDeleteResult.Failure"/> and <see cref="MemoryDeleteResult.Detail"/> say why.</summary>
    Failed,
}

/// <summary>How a memories delete ended, from <see cref="IMemorySyncService.FindDeleteAsync"/> or <see cref="IMemorySyncService.DeleteAsync"/>.</summary>
internal sealed record MemoryDeleteResult(MemoryDeleteOutcome Outcome, SessionSyncFailure Failure, string? Detail, Uri? Registry)
{
    public string Path { get; init; } = "";

    public string? ProjectName { get; init; }

    /// <summary>The <c>--project</c> the command was given, for the commands it prints.</summary>
    public string Project { get; init; } = ".";

    /// <summary>The versions kept after a delete, or erased.</summary>
    public int Versions { get; init; }

    /// <summary>Whether it was erased, for <see cref="MemoryDeleteOutcome.AlreadyDone"/>.</summary>
    public bool Erased { get; init; }

    /// <summary>This machine's copies, untouched.</summary>
    public IReadOnlyList<string> CopiesHere { get; init; } = [];

    /// <summary>For <see cref="MemoryDeleteOutcome.Ambiguous"/> and an unknown project, the projects to choose from.</summary>
    public IReadOnlyList<RemoteMemoryProject> Candidates { get; init; } = [];
}

/// <summary>The start of a delete: the file to ask about, or the result to stop with.</summary>
internal sealed record MemoryDeleteStart(MemoryDeleteTarget? Target, MemoryDeleteResult? Stopped);

/// <summary>The delete half of <see cref="MemorySyncService"/>.</summary>
/// <remarks>
/// Finding the file and deleting it are two calls, so the command can ask in between with what the question needs: the
/// project, how many versions go, and this machine's copies, which stay. Neither touches a local file or the ledger: a
/// copy here stays backed up as far as this machine knows, and the registry decides what a later push of it means.
/// </remarks>
internal sealed partial class MemorySyncService
{
    /// <inheritdoc />
    public async Task<MemoryDeleteStart> FindDeleteAsync(MemoryDeleteRequest request, CancellationToken cancellationToken)
    {
        var path = request.Path;
        if (!TryResolveRegistry(request.Registry, out var registry, out var detail))
            return Stop(new MemoryDeleteResult(MemoryDeleteOutcome.Failed, SessionSyncFailure.InvalidRegistry, detail, null) { Path = path });

        var connected = await ConnectAsync(
            registry, push: true, cancellationToken,
            request.Id is null ? [RegistryCapability.MemoryDelete] : [RegistryCapability.MemoryDelete, RegistryCapability.MemoryFileIds]);
        if (connected.Failure != SessionSyncFailure.None)
            return Stop(new MemoryDeleteResult(MemoryDeleteOutcome.Failed, connected.Failure, connected.Detail, registry) { Path = path });
        var session = connected.Session!;

        (Guid Id, string Name) project;
        MemoryReadResult? stopped = null;
        if (request.Id is { } id)
        {
            // Named by id: the question and the delete name the project and path the registry has it under now.
            var (located, missing) = await MemoryProjects.LocateAsync(_api, registry, session.AccessToken, id, cancellationToken);
            stopped = missing;
            project = located is null ? default : (located.ProjectId, located.ProjectName);
            if (located is not null)
                (request, path) = (request with { Project = located.ProjectId.ToString(), Path = located.Path }, located.Path);
        }
        else
        {
            (project, stopped) = await MemoryProjects.FindAsync(
                _api, _projectApi, _projects, session.MachineId, registry, session.AccessToken, request.Project, request.Directory,
                ProjectLookup.Applies(await _capabilities.RequireAsync(registry, cancellationToken), request.Project), cancellationToken);
        }

        if (stopped is not null)
        {
            var outcome = stopped.Outcome switch
            {
                MemoryReadOutcome.NotFound => MemoryDeleteOutcome.NotFound,
                MemoryReadOutcome.Ambiguous => MemoryDeleteOutcome.Ambiguous,
                _ => MemoryDeleteOutcome.Failed,
            };
            return Stop(new MemoryDeleteResult(outcome, stopped.Failure, stopped.Detail, registry) { Path = path, Candidates = stopped.Candidates });
        }

        var listed = await _api.ListMemoryFilesAsync(registry, session.AccessToken, project.Id, cancellationToken);
        if (!listed.Ok)
            return Stop(new MemoryDeleteResult(MemoryDeleteOutcome.Failed, SessionSyncFailure.RegistryUnreachable, listed.Error, registry) { Path = path });
        var result = new MemoryDeleteResult(MemoryDeleteOutcome.NotFound, SessionSyncFailure.None, null, registry) { Path = path, ProjectName = project.Name };
        if (listed.Value!.Files.SingleOrDefault(f => f.Path == path) is not { } file)
            return Stop(result with { Detail = $"{project.Name} has no memory file {path}." });
        if (file.Erased || (file.DeletedAt is not null && !request.AllVersions))
            return Stop(result with { Outcome = MemoryDeleteOutcome.AlreadyDone, Erased = file.Erased, Versions = file.Versions.Count });

        var change = new MemoryChangeRequest(request.Registry, request.HarnessHome, request.Project, path, Create: false, request.Directory);
        var copies = await CopiesHereAsync(registry, session, project.Id, change, cancellationToken);
        if (copies.Error is { } error)
            return Stop(result with { Outcome = MemoryDeleteOutcome.Failed, Failure = SessionSyncFailure.RegistryUnreachable, Detail = error });

        return new MemoryDeleteStart(
            new MemoryDeleteTarget(
                request, registry, session.AccessToken, project.Id, project.Name, file.Versions.Count, file.DeletedAt is not null,
                [.. copies.Targets.Where(c => File.Exists(c.File)).Select(c => c.File)]),
            null);

        static MemoryDeleteStart Stop(MemoryDeleteResult result) => new(null, result);
    }

    /// <inheritdoc />
    public async Task<MemoryDeleteResult> DeleteAsync(MemoryDeleteTarget target, CancellationToken cancellationToken)
    {
        var request = target.Request;
        var result = new MemoryDeleteResult(MemoryDeleteOutcome.Deleted, SessionSyncFailure.None, null, target.Registry)
        {
            Path = request.Path, Project = request.Project, ProjectName = target.ProjectName, CopiesHere = target.CopiesHere,
        };
        var answer = await _api.DeleteMemoryFileAsync(target.Registry, target.AccessToken, target.ProjectId, request.Path, request.AllVersions, cancellationToken);
        if (!answer.Ok)
        {
            return answer.MemoryUnknown
                ? result with { Outcome = MemoryDeleteOutcome.NotFound, Detail = answer.Error }
                : result with { Outcome = MemoryDeleteOutcome.Failed, Failure = answer.Refused ? SessionSyncFailure.None : SessionSyncFailure.RegistryUnreachable, Detail = answer.Error };
        }

        var deleted = answer.Value!;
        return deleted.Change switch
        {
            "erased" => result with { Outcome = MemoryDeleteOutcome.Erased, Versions = deleted.Versions },
            "deleted" => result with { Versions = deleted.Versions },
            // Another machine deleted it between the question and now.
            _ => result with { Outcome = MemoryDeleteOutcome.AlreadyDone, Versions = deleted.Versions, Erased = request.AllVersions },
        };
    }
}
