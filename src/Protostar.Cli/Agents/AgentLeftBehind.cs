using Protostar.Cli.Registry;

namespace Protostar.Cli.Agents;

/// <summary>What the agent commands say about a project agent copy whose ledger record names a project other than its folder's.</summary>
/// <remarks>
/// The agents' twin of <see cref="Skills.SkillLeftBehindNotes"/>: whose agent such a copy is now is the registry's to say
/// (its sync-state answer's <see cref="SyncStateAnswer.LeftBehind"/>, registry ADR 0007); this class only words that answer.
/// </remarks>
internal static class AgentLeftBehindNotes
{
    /// <summary>Whether <paramref name="recorded"/> names a project, and not <paramref name="folderProject"/> (<c>null</c>: the folder has no project yet).</summary>
    /// <remarks>Ledger bookkeeping only: a record with no content hash only remembers a refusal, so it names no project a copy synced in.</remarks>
    public static bool NamesOtherProject(AgentLedgerEntry? recorded, Guid? folderProject) =>
        recorded is { ProjectId: { } synced, ContentHash.Length: > 0 } && synced != folderProject;

    /// <summary>What remote and push both say about a copy the registry says is still project <paramref name="projectName"/>'s agent.</summary>
    public static string StillNote(string? projectName) =>
        $"Still project {projectName}'s agent: pulled while this folder was linked to it, and unchanged here since. " +
        "If you change it here, `protostar agents push` backs it up as this folder's project's agent instead.";

    /// <summary>Why a copy whose record names another project now belongs to its folder's project, as remote says it.</summary>
    /// <param name="recorded">The copy's ledger record.</param>
    /// <param name="fromProject">The display name of the project the record names; <c>null</c> when the registry no longer has the agent there.</param>
    /// <param name="fate">What the registry says becomes of the copy.</param>
    public static string WhyNotStill(AgentLedgerEntry recorded, string? fromProject, LeftBehindFate? fate)
    {
        var from = fromProject is { } project ? $"project {project}" : "another project";
        var reason = fate switch
        {
            LeftBehindFate.FolderHasOwn => $"this folder's project has its own '{recorded.Name}'",
            LeftBehindFate.GoneFromProject => "that project no longer has it",
            _ => "it has changed here since",
        };
        return $"Last synced as {from}'s agent, which this folder is no longer in (it was in that project when this copy last synced), but {reason}, so it now belongs to this folder's project";
    }
}

/// <summary>What becomes of a project agent copy a link or unlink leaves in its folder, as the registry decides it.</summary>
internal enum LeftAgentFate
{
    /// <summary>Unedited, so still the other project's agent: pull keeps updating it from there; an edit would make it the folder's project's.</summary>
    StillLinked,

    /// <summary>Changed here since it synced, so the folder's project's: the next backup files it there as a new agent.</summary>
    ChangedHere,

    /// <summary>The folder's project has its own agent of that name, so the copy counts as that one's.</summary>
    FolderHasOwn,

    /// <summary>The other project no longer has it (and the registry has no memory of removing it), so the next backup files it in the folder's project.</summary>
    GoneFromProject,

    /// <summary>Deleted or renamed in the registry since it synced: push refuses it and remote says what to do.</summary>
    Removed,

    /// <summary>The registry did not answer for it, so it was not worked out.</summary>
    Unknown,
}

/// <summary>A project agent copy a link or unlink left in its folder, and what becomes of it.</summary>
/// <param name="Name">The agent's name.</param>
/// <param name="Fate">What becomes of it.</param>
internal sealed record AgentLeftBehind(string Name, LeftAgentFate Fate);
