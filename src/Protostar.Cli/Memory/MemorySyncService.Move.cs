using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Memory;

/// <summary>Which memory file to move, and where to.</summary>
/// <param name="Registry">The <c>--registry</c> option, or <c>null</c> for the environment or default.</param>
/// <param name="Id">The file's id (registry ADR 0009), as <c>memories list</c> shows it.</param>
/// <param name="Project">The project to move it to: its name or id (registry ADR 0010), as the registry resolves it.</param>
/// <param name="Path">A new path in that project's memory folder; <c>null</c> to keep the file's.</param>
/// <param name="Merge">Merge into a file the project already has at the path, instead of stopping.</param>
internal sealed record MemoryMoveRequest(string? Registry, Guid Id, string Project, string? Path, bool Merge);

/// <summary>How a memories move ended.</summary>
internal enum MemoryMoveOutcome
{
    /// <summary>Moved, with its id.</summary>
    Moved,

    /// <summary>Merged into the file the project already had at the path, which keeps both histories.</summary>
    Merged,

    /// <summary>The project already has a file at the path, and no merge was asked for; nothing moved.</summary>
    PathTaken,

    /// <summary>The file or the project is not in the registry, or the registry refused the request; <see cref="MemoryMoveResult.Detail"/> says why.</summary>
    Refused,

    /// <summary>The registry could not be asked; <see cref="MemoryMoveResult.Failure"/> and <see cref="MemoryMoveResult.Detail"/> say why.</summary>
    Failed,
}

/// <summary>The result of a memories move.</summary>
/// <param name="Answer">What the registry answered to a move or merge; for <see cref="MemoryMoveOutcome.PathTaken"/>, the file in the way.</param>
internal sealed record MemoryMoveResult(
    MemoryMoveOutcome Outcome, SessionSyncFailure Failure, string? Detail, Uri? Registry, MemoryMoveRequest Request, MemoryMoveAnswer? Answer = null);

/// <summary>The move half of <see cref="MemorySyncService"/>.</summary>
/// <remarks>
/// One call: the registry moves the file and its versions in one transaction. Nothing local changes here. Each machine's
/// next pull removes an old project's copy that was not changed since it was synced, and keeps one that was
/// (<see cref="MemoryLedgerEntry.MovedTo"/>), while the new project's checkouts get the file.
/// </remarks>
internal sealed partial class MemorySyncService
{
    /// <inheritdoc />
    public async Task<MemoryMoveResult> MoveAsync(MemoryMoveRequest request, CancellationToken cancellationToken)
    {
        if (!TryResolveRegistry(request.Registry, out var registry, out var detail))
            return new MemoryMoveResult(MemoryMoveOutcome.Failed, SessionSyncFailure.InvalidRegistry, detail, null, request);

        var connected = await ConnectAsync(registry, push: true, cancellationToken, RegistryCapability.MemoryMove);
        if (connected.Failure != SessionSyncFailure.None)
            return new MemoryMoveResult(MemoryMoveOutcome.Failed, connected.Failure, connected.Detail, registry, request);

        var moved = await _api.MoveMemoryFileAsync(
            registry, connected.Session!.AccessToken, request.Id, request.Project, request.Path, request.Merge, cancellationToken);
        if (!moved.Ok)
        {
            var refused = moved.MemoryUnknown || moved.Refused;
            return new MemoryMoveResult(
                refused ? MemoryMoveOutcome.Refused : MemoryMoveOutcome.Failed,
                refused ? SessionSyncFailure.None : SessionSyncFailure.RegistryUnreachable, moved.Error, registry, request);
        }

        var answer = moved.Value!;
        var outcome = answer.TakenBy is not null ? MemoryMoveOutcome.PathTaken : answer.Merged ? MemoryMoveOutcome.Merged : MemoryMoveOutcome.Moved;
        return new MemoryMoveResult(outcome, SessionSyncFailure.None, answer.Reason, registry, request, answer);
    }
}
