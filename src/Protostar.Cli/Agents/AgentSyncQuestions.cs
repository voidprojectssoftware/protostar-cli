using Protostar.Cli.Registry;

namespace Protostar.Cli.Agents;

/// <summary>How an agent copy on this machine is asked about (<see cref="ISyncStateAnswers"/>), and how the answers read in the agent commands' terms.</summary>
/// <remarks>
/// The agents' twin of <see cref="Skills.SkillSyncQuestions"/>: a copy is the name and project its ledger record says it last
/// synced as, that version, the SHA-256 of its file, and, for a project agent recorded under a project its folder is no
/// longer in, the folder's project. Every command builds its questions here, so the same copy is the same question
/// everywhere. Nothing here decides a state.
/// </remarks>
internal static class AgentSyncQuestions
{
    /// <summary>The question for a copy described as having synced <paramref name="version"/> of <paramref name="name"/> in <paramref name="projectId"/>.</summary>
    /// <param name="name">The name it last synced as (or carries).</param>
    /// <param name="projectId">The project it last synced in (or belongs to); <c>null</c> for a personal agent.</param>
    /// <param name="version">The version it last synced; 0 when none.</param>
    /// <param name="hash">The SHA-256 of the copy's file (<see cref="AgentPushService.Hash"/>).</param>
    /// <param name="inProject">The copy is a project agent (it lives in a checkout).</param>
    /// <param name="folderProject">The project the copy's folder is in now; <c>null</c> when it has none yet. Read only for a project agent.</param>
    public static SyncStateQuestion For(string name, Guid? projectId, int version, string hash, bool inProject, Guid? folderProject) =>
        SyncStateQuestion.Of(SyncItemKind.Agent, name, projectId, version, hash, FolderAsked(inProject, projectId, folderProject));

    /// <summary>The question for a copy as its ledger record says it last synced.</summary>
    public static SyncStateQuestion Recorded(AgentLedgerEntry recorded, string hash, bool inProject, Guid? folderProject) =>
        For(recorded.Name, recorded.ProjectId, recorded.Version, hash, inProject, folderProject);

    /// <summary>The question for a copy no sync record vouches for, in its own scope; <c>null</c> for a project agent whose folder has no project yet.</summary>
    public static SyncStateQuestion? Unsynced(string name, string hash, bool inProject, Guid? folderProject) =>
        inProject && folderProject is null ? null : For(name, inProject ? folderProject : null, 0, hash, inProject, folderProject);

    /// <summary>
    /// Every question the agent commands may look up for one copy: as its record says it synced; as never synced in its own
    /// scope, when no record vouches for it or it is recorded under another project; for a project agent recorded under
    /// another project, as the same version in its folder's project, where a link would have moved it; and, for a copy whose
    /// name line no longer says the name it synced as, as the same version under the name it has here.
    /// </summary>
    /// <param name="recorded">The copy's ledger record; <c>null</c> when it has none.</param>
    /// <param name="localName">The copy's name here (its <c>name:</c> line).</param>
    /// <param name="hash">The SHA-256 of the copy's file.</param>
    /// <param name="inProject">The copy is a project agent.</param>
    /// <param name="folderProject">The project its folder is in now; <c>null</c> when it has none yet.</param>
    public static IEnumerable<SyncStateQuestion> AllFor(AgentLedgerEntry? recorded, string localName, string hash, bool inProject, Guid? folderProject)
    {
        // A record with no content hash only remembers a refusal; it says nothing about what the copy synced.
        var synced = recorded is { ContentHash.Length: > 0 } ? recorded : null;
        if (synced is not null)
        {
            yield return Recorded(synced, hash, inProject, folderProject);
            if (inProject && folderProject is { } folder && synced.ProjectId is { } other && other != folder)
                yield return For(synced.Name, folder, synced.Version, hash, inProject, folderProject);

            // A name line changed here to the name the agent now has in the registry: the pull compares it as that agent.
            if (!string.Equals(synced.Name, localName, StringComparison.Ordinal))
                yield return For(localName, synced.ProjectId, synced.Version, hash, inProject, folderProject);
        }

        var elsewhere = inProject && synced?.ProjectId is { } project && project != folderProject;
        if ((elsewhere || !Vouches(synced, localName, inProject)) && Unsynced(localName, hash, inProject, folderProject) is { } unsynced)
            yield return unsynced;
    }

    /// <summary>How a copy compares with the live registry agent it matched, as the agent commands report it, from the registry's answer about that agent.</summary>
    public static AgentSyncState State(SyncStateAnswer answer) => answer.State switch
    {
        RegistrySyncState.UpToDate => AgentSyncState.UpToDate,
        RegistrySyncState.UpdateAvailable => AgentSyncState.UpdateAvailable,
        RegistrySyncState.Stale => AgentSyncState.ChangedBoth,
        RegistrySyncState.Replaced => AgentSyncState.RemovedInRegistry,

        // Edited, and anything that cannot be said of a live agent: never shown safe to overwrite.
        _ => AgentSyncState.LocalChanges,
    };

    /// <summary>The removal behind a copy the registry answered is of a deleted, renamed or replaced agent; <c>null</c> for any other answer.</summary>
    /// <param name="answer">The registry's answer about the copy, asked as <paramref name="name"/> in <paramref name="projectId"/>.</param>
    /// <param name="name">The name the copy was asked about as.</param>
    /// <param name="projectId">The project it was asked about in.</param>
    public static RegistryRemovedAgent? Removal(SyncStateAnswer answer, string name, Guid? projectId) => answer switch
    {
        { State: RegistrySyncState.Removed } => new RegistryRemovedAgent(name, projectId, answer.LastVersion ?? 0, answer.RenamedTo),
        { State: RegistrySyncState.Replaced, Current: { } current } =>
            new RegistryRemovedAgent(current.Name, projectId, answer.LastVersion ?? current.FirstVersion - 1, null, Replaced: true),
        _ => null,
    };

    /// <summary>Whether the registry still has the agent the copy synced from, in its project or where a link moved it.</summary>
    public static bool StillThere(SyncStateAnswer answer) =>
        answer.State is RegistrySyncState.UpToDate or RegistrySyncState.UpdateAvailable or RegistrySyncState.Edited or RegistrySyncState.Stale
            or RegistrySyncState.MovedToProject;

    // As SkillSyncQuestions: the folder's project is asked about only for a project agent recorded under another project; a
    // folder with no project yet is asked as the empty id, which no project has.
    private static Guid? FolderAsked(bool inProject, Guid? projectId, Guid? folderProject) =>
        inProject && projectId is { } synced && synced != folderProject ? folderProject ?? Guid.Empty : null;

    // A record vouches for a copy's base only when it was synced in the copy's scope, as the copy's name (push's rule).
    private static bool Vouches(AgentLedgerEntry? recorded, string localName, bool inProject) =>
        recorded is not null && recorded.ProjectId is not null == inProject && string.Equals(recorded.Name, localName, StringComparison.Ordinal);
}
