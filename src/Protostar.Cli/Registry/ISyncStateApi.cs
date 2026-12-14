namespace Protostar.Cli.Registry;

/// <summary>Asks the registry how this machine's copies of skills and agents stand against it: <c>POST /v1/sync-state</c>.</summary>
/// <remarks>
/// The registry owns the sync state rules (registry ADR 0007, registry#132); a registry that lists the <c>sync-state</c>
/// capability answers them. Callers go through <see cref="ISyncStateAnswers"/>, which asks once per run and keeps the answers.
/// </remarks>
internal interface ISyncStateApi
{
    /// <summary>Asks about every copy in <paramref name="questions"/> at once.</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry; a read-only one may ask.</param>
    /// <param name="questions">The copies, at most <see cref="MaxQuestions"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>One answer per question, in the order asked, or why the registry did not answer.</returns>
    Task<ApiResult<IReadOnlyList<SyncStateAnswer>>> GetSyncStateAsync(
        Uri registry, string accessToken, IReadOnlyList<SyncStateQuestion> questions, CancellationToken cancellationToken);

    /// <summary>The most copies the registry answers in one request.</summary>
    const int MaxQuestions = 1000;
}

/// <summary>Which kind of item a copy is.</summary>
internal enum SyncItemKind
{
    Skill,
    Agent,
}

/// <summary>One local copy, described as the registry asks: what it last synced as, and its content now.</summary>
/// <param name="Kind">A skill or an agent.</param>
/// <param name="Name">The exact name the copy last synced as, or carries when it never synced.</param>
/// <param name="ProjectId">The project it last synced in (or belongs to); <c>null</c> for a global skill or personal agent.</param>
/// <param name="BaseVersion">The version it last synced; 0 when it never synced one.</param>
/// <param name="ContentHash">
/// The copy's content hash as the registry computes it, in uppercase hex: <c>SkillFileReader.RegistryHash</c> for a skill,
/// SHA-256 of the file for an agent. Build questions with <see cref="Of"/>, which normalises it, so equal copies are equal questions.
/// </param>
/// <param name="FolderProjectId">
/// The project the copy's folder is in now, when that differs from <paramref name="ProjectId"/> (a link or unlink since it
/// synced); <see cref="Guid.Empty"/> for a folder that has no project yet, which no project has; <c>null</c> when not asked.
/// </param>
internal sealed record SyncStateQuestion(SyncItemKind Kind, string Name, Guid? ProjectId, int BaseVersion, string ContentHash, Guid? FolderProjectId = null)
{
    /// <summary>A question with its hash in the one case the cache compares.</summary>
    public static SyncStateQuestion Of(SyncItemKind kind, string name, Guid? projectId, int? baseVersion, string contentHash, Guid? folderProjectId = null) =>
        new(kind, name, projectId, baseVersion is { } b && b > 0 ? b : 0, contentHash.ToUpperInvariant(), folderProjectId);
}

/// <summary>How a copy stands against the registry, as the registry decides it.</summary>
internal enum RegistrySyncState
{
    /// <summary>The copy is the item's current version.</summary>
    UpToDate,

    /// <summary>The copy is an earlier version, unedited since it synced; the registry has a newer one.</summary>
    UpdateAvailable,

    /// <summary>Changed since a version that is still current, or never synced, so it may be work of this machine's.</summary>
    Edited,

    /// <summary>Changed here and in the registry since the version it synced: a push would be refused.</summary>
    Stale,

    /// <summary>The item it synced from was deleted, or renamed (<see cref="SyncStateAnswer.RenamedTo"/>), since.</summary>
    Removed,

    /// <summary>The item it synced from was removed and a new, unrelated item has taken its name (<see cref="SyncStateAnswer.Current"/>).</summary>
    Replaced,

    /// <summary>A link took the item it synced from to another project (<see cref="SyncStateAnswer.Current"/>).</summary>
    MovedToProject,

    /// <summary>Never synced, but its content is <see cref="SyncStateAnswer.CopyOfVersion"/> of an item removed from its scope.</summary>
    CopyOfRemoved,

    /// <summary>Nothing of that name in the copy's scope, and no memory of removing one.</summary>
    NotInRegistry,
}

/// <summary>What becomes of a project copy a link or unlink left in a folder whose project is now another.</summary>
internal enum LeftBehindFate
{
    /// <summary>Unedited and still in the project it synced from: it stays that project's.</summary>
    StillLinked,

    /// <summary>Changed since it synced, so it is the folder's project's now, never synced there.</summary>
    ChangedHere,

    /// <summary>The folder's project has its own item of that name, so the copy counts as that one's.</summary>
    FolderHasOwn,

    /// <summary>The project it synced from no longer has it, and the registry has no memory of removing it.</summary>
    GoneFromProject,

    /// <summary>Deleted, renamed or replaced since it synced.</summary>
    Removed,
}

/// <summary>The item an answer is about: the live item in the copy's scope, or the one a link moved it to.</summary>
/// <param name="Name">Its exact name.</param>
/// <param name="ProjectId">Its project; <c>null</c> for a global skill or personal agent.</param>
/// <param name="Version">Its current version.</param>
/// <param name="ContentHash">The current version's content hash.</param>
/// <param name="FirstVersion">Its first version: above 1 when it reused a removed item's name.</param>
internal sealed record SyncStateCurrent(string Name, Guid? ProjectId, int Version, string ContentHash, int FirstVersion);

/// <summary>A project a link moved an item to.</summary>
internal sealed record SyncStateProject(Guid Id, string? Name);

/// <summary>The registry's answer for one copy.</summary>
/// <param name="State">How the copy stands.</param>
/// <param name="Edited">Whether the copy differs from the version it synced; <c>null</c> when that cannot be told.</param>
/// <param name="Current">The item the answer is about; <c>null</c> when there is none.</param>
/// <param name="MovedTo">For <see cref="RegistrySyncState.MovedToProject"/>, the project it moved to.</param>
/// <param name="LastVersion">For a removed item, its last version under the name.</param>
/// <param name="RenamedTo">For a removed item, its name now when it was renamed.</param>
/// <param name="CopyOfVersion">For <see cref="RegistrySyncState.CopyOfRemoved"/>, the removed version the copy is.</param>
/// <param name="LeftBehind">When a folder project was asked about, what becomes of the copy there.</param>
internal sealed record SyncStateAnswer(
    RegistrySyncState State,
    bool? Edited,
    SyncStateCurrent? Current = null,
    SyncStateProject? MovedTo = null,
    int? LastVersion = null,
    string? RenamedTo = null,
    int? CopyOfVersion = null,
    LeftBehindFate? LeftBehind = null);
