using Protostar.Cli.Registry;

namespace Protostar.Cli.Skills;

/// <summary>How a skill copy on this machine is asked about (<see cref="ISyncStateAnswers"/>), and how the answers read in the skill commands' terms.</summary>
/// <remarks>
/// <para>
/// A copy is described by what this machine knows of it: the name and project its ledger record says it last synced as, that
/// version, its content hash as the registry computes it (<see cref="SkillFileReader.RegistryHash"/>), and, for a project skill
/// whose record names a project its folder is no longer in, the folder's project. The registry decides the rest.
/// </para>
/// <para>
/// Every command builds its questions here, so the same copy is the same question everywhere and a run's one request (made
/// by <see cref="AllFor"/>'s questions up front) answers each later lookup. Nothing here decides a state: the translations
/// map the registry's answer onto the values the skill commands already report.
/// </para>
/// </remarks>
internal static class SkillSyncQuestions
{
    /// <summary>The question for a copy described as having synced <paramref name="version"/> of <paramref name="name"/> in <paramref name="projectId"/>.</summary>
    /// <param name="name">The name it last synced as (or carries).</param>
    /// <param name="projectId">The project it last synced in (or belongs to); <c>null</c> for a global skill.</param>
    /// <param name="version">The version it last synced; <c>null</c> or 0 when none.</param>
    /// <param name="registryHash">The copy's <see cref="SkillFileReader.RegistryHash"/>.</param>
    /// <param name="inProject">The copy is a project skill (it lives in a checkout).</param>
    /// <param name="folderProject">The project the copy's folder is in now; <c>null</c> when it has none yet. Read only for a project skill.</param>
    public static SyncStateQuestion For(string name, Guid? projectId, int? version, string registryHash, bool inProject, Guid? folderProject) =>
        SyncStateQuestion.Of(SyncItemKind.Skill, name, projectId, version, registryHash, FolderAsked(inProject, projectId, folderProject));

    /// <summary>The question for a copy as its ledger record says it last synced.</summary>
    public static SyncStateQuestion Recorded(SkillLedgerEntry recorded, string localName, string registryHash, bool inProject, Guid? folderProject) =>
        For(recorded.Name ?? localName, recorded.ProjectId, recorded.Version, registryHash, inProject, folderProject);

    /// <summary>The question for a copy no sync record vouches for, in its own scope; <c>null</c> for a project skill whose folder has no project yet.</summary>
    public static SyncStateQuestion? Unsynced(string name, string registryHash, bool inProject, Guid? folderProject) =>
        inProject && folderProject is null ? null : For(name, inProject ? folderProject : null, 0, registryHash, inProject, folderProject);

    /// <summary>
    /// Every question the skill commands may look up for one copy: as its record says it synced; as never synced in its own scope,
    /// when no record vouches for it; for a project skill recorded under another project, as the same version in its
    /// folder's project, where a link would have moved it; and, for a copy whose name no longer says the name it synced as,
    /// as the same version under the name it has here.
    /// </summary>
    /// <param name="recorded">The copy's ledger record; <c>null</c> when it has none.</param>
    /// <param name="localName">The copy's name here.</param>
    /// <param name="registryHash">The copy's <see cref="SkillFileReader.RegistryHash"/>.</param>
    /// <param name="inProject">The copy is a project skill.</param>
    /// <param name="folderProject">The project its folder is in now; <c>null</c> when it has none yet.</param>
    public static IEnumerable<SyncStateQuestion> AllFor(SkillLedgerEntry? recorded, string localName, string registryHash, bool inProject, Guid? folderProject)
    {
        if (recorded is not null)
        {
            yield return Recorded(recorded, localName, registryHash, inProject, folderProject);
            if (inProject && folderProject is { } folder && recorded.ProjectId is { } synced && synced != folder)
                yield return For(recorded.Name ?? localName, folder, recorded.Version, registryHash, inProject, folderProject);

            // A name line changed here to the name the skill now has in the registry: the pull compares it as that skill.
            if (recorded.Name is { } name && !string.Equals(name, localName, StringComparison.Ordinal))
                yield return For(localName, recorded.ProjectId, recorded.Version, registryHash, inProject, folderProject);
        }

        // Also asked for a project skill recorded under another project, since a skill of its name in the folder's project is
        // compared with it as a copy that never synced there.
        var elsewhere = inProject && recorded?.ProjectId is { } other && other != folderProject;
        if ((elsewhere || !Vouches(recorded, localName, inProject)) && Unsynced(localName, registryHash, inProject, folderProject) is { } unsynced)
            yield return unsynced;
    }

    /// <summary>
    /// How a copy compares with the live registry skill it matched, as the skill commands report it, from the registry's
    /// answer about that skill. A copy whose record speaks for another item is asked about as never synced.
    /// </summary>
    public static SkillSyncState State(SyncStateAnswer answer) => answer.State switch
    {
        RegistrySyncState.UpToDate => SkillSyncState.UpToDate,
        RegistrySyncState.UpdateAvailable => SkillSyncState.UpdateAvailable,
        RegistrySyncState.Stale => SkillSyncState.ChangedBoth,
        RegistrySyncState.Replaced => SkillSyncState.RemovedInRegistry,

        // Edited, and anything that cannot be said of a live skill: never shown safe to overwrite.
        _ => SkillSyncState.LocalChanges,
    };

    /// <summary>The removal behind a copy the registry answered is of a deleted, renamed or replaced skill; <c>null</c> for any other answer.</summary>
    /// <param name="answer">The registry's answer about the copy, asked as <paramref name="name"/> in <paramref name="projectId"/>.</param>
    /// <param name="name">The name the copy was asked about as.</param>
    /// <param name="projectId">The project it was asked about in.</param>
    public static RegistryRemovedSkill? Removal(SyncStateAnswer answer, string name, Guid? projectId) => answer switch
    {
        { State: RegistrySyncState.Removed } => new RegistryRemovedSkill(name, projectId, answer.LastVersion ?? 0, answer.RenamedTo),
        { State: RegistrySyncState.Replaced, Current: { } current } =>
            new RegistryRemovedSkill(current.Name, projectId, answer.LastVersion ?? current.FirstVersion - 1, null, Replaced: true),
        _ => null,
    };

    /// <summary>Whether the registry still has the skill the copy synced from, in its project or where a link moved it.</summary>
    public static bool StillThere(SyncStateAnswer answer) =>
        answer.State is RegistrySyncState.UpToDate or RegistrySyncState.UpdateAvailable or RegistrySyncState.Edited or RegistrySyncState.Stale
            or RegistrySyncState.MovedToProject;

    // The folder's project is asked about only for a project skill recorded under another project (a link or unlink since);
    // a folder with no project yet is asked as the empty id, which no project has.
    private static Guid? FolderAsked(bool inProject, Guid? projectId, Guid? folderProject) =>
        inProject && projectId is { } synced && synced != folderProject ? folderProject ?? Guid.Empty : null;

    // A record vouches for a copy's base only when it was synced in the copy's scope, as the copy's name (push's rule).
    private static bool Vouches(SkillLedgerEntry? recorded, string localName, bool inProject) =>
        recorded is not null && recorded.ProjectId is not null == inProject &&
        (recorded.Name is null || string.Equals(recorded.Name, localName, StringComparison.Ordinal));
}
