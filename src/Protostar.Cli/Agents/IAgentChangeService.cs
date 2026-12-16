using Protostar.Cli.Projects;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Agents;

/// <summary>Renames or deletes a custom agent in the registry: <c>protostar agents rename</c> and <c>agents delete</c>.</summary>
/// <remarks>
/// <para>
/// The agents' copy of <see cref="Skills.ISkillChangeService"/> (ADR 0003). Finding the agent is a separate step from
/// changing it, so the command can show what it found (and ask before a delete) before anything happens. An agent is
/// found in the scopes the other agent commands use: personal, and the project of the folder it runs in. A name that is
/// both a personal agent and this folder's project agent is refused with both, rather than guessed.
/// </para>
/// <para>
/// This machine's copies of the agent are the files the ledger records as synced with it, in any checkout. A delete never
/// touches them. A rename rewrites their <c>name</c> line and nothing else: the file stays where it is, because an agent is
/// named by that field (ADR 0003), the registry keeps the path the agent was pushed from, and a pull on another machine
/// follows the rename in place too, so every machine keeps the file at the same path. Returns data only; rendering belongs to
/// <see cref="AgentChangePresenter"/>.
/// </para>
/// </remarks>
internal interface IAgentChangeService
{
    /// <summary>Finds the registry agent <see cref="AgentTargetRequest.Name"/> names, and this machine's copies of it.</summary>
    Task<AgentTargetResult> FindAsync(AgentTargetRequest request, CancellationToken cancellationToken);

    /// <summary>Deletes <paramref name="target"/>'s registry agent, with every version. Local files are never touched.</summary>
    /// <remarks>
    /// The ledger records of the local copies are kept, so the capture hook still sees an unchanged copy as already backed up
    /// and does not push it back; an edited copy's push is refused by the registry's memory of the delete.
    /// </remarks>
    Task<AgentDeleteResult> DeleteAsync(AgentTarget target, CancellationToken cancellationToken);

    /// <summary>Removes this machine's copies <paramref name="copies"/> of an agent just deleted from the registry, and forgets their ledger records.</summary>
    /// <remarks>Asked for after a delete (default no); the delete itself never touches a local file.</remarks>
    /// <returns>Each copy's file, with why it could not be removed (<c>null</c> when it was).</returns>
    IReadOnlyList<(string Path, string? Error)> RemoveCopies(Uri registry, IReadOnlyList<LocalAgentCopy> copies);

    /// <summary>Renames <paramref name="target"/>'s registry agent to <paramref name="newName"/>, then rewrites this machine's copies to match.</summary>
    /// <remarks>
    /// <para>
    /// Refused before the registry is asked when a local copy has changes not yet pushed: renaming under unpushed work would
    /// leave a copy whose content is neither the old agent nor the new one, so the way out (push, or pull with
    /// <c>--force</c>) comes first. The exception is a copy whose <c>name</c> line already says <paramref name="newName"/>:
    /// renamed by editing the file, which the push refuses and names this command for (cli#143). It is recorded under the new
    /// name at the version it synced, and any other edits in it stay local changes, pushed afterwards on that base.
    /// </para>
    /// <para>
    /// The registry renames the agent, not its stored file, which keeps the old <c>name</c> line; a pull rewrites that line
    /// as it installs (see <see cref="AgentInstaller"/>), so no new version is pushed. Each unedited copy has its
    /// <c>name</c> line set to the new name and its ledger record moved to the new name with the rewritten content's hash and
    /// the same version, which the pull classifies as up to date (or an update available, when it was behind).
    /// </para>
    /// </remarks>
    Task<AgentRenameResult> RenameAsync(AgentTarget target, string newName, CancellationToken cancellationToken);
}

/// <summary>Which agent to find.</summary>
/// <param name="Name">The registry agent's exact name.</param>
/// <param name="Registry">The <c>--registry</c> option; <c>null</c> falls back to the environment, the saved default, then the built-in one.</param>
/// <param name="ProjectStart">The folder whose project's agent may be meant; <c>null</c> (<c>--personal-only</c>) means the personal agent only.</param>
/// <param name="ProjectOnly">True when <c>--project</c> was given: only that folder's project agent is meant, never the personal one.</param>
/// <param name="Needs">A capability the command will use besides <c>agents</c>, such as <c>agent-content</c> for show and edit; checked before the lookup.</param>
/// <param name="Id">
/// The agent's id (<c>--id</c>, registry ADR 0009), which names it on its own, wherever it is filed; <c>Name</c> is then empty.
/// Needs <c>agent-ids</c>.
/// </param>
internal sealed record AgentTargetRequest(string Name, string? Registry, string? ProjectStart, bool ProjectOnly = false, string? Needs = null, Guid? Id = null)
{
    /// <summary>The command changes the agent in the registry, so a read-only access token is refused before anything is looked up.</summary>
    public bool Changes { get; init; }
}

/// <summary>A registry agent to rename or delete, with what is needed to change it.</summary>
/// <param name="Registry">The registry it is in.</param>
/// <param name="AccessToken">The session's bearer token.</param>
/// <param name="Agent">The registry agent.</param>
/// <param name="Copies">This machine's copies of it, from the ledger; empty when none.</param>
/// <param name="ProjectFacts">The folder's facts when <paramref name="Agent"/> is a project agent, for a push edit makes; <c>null</c> for a personal agent.</param>
internal sealed record AgentTarget(Uri Registry, string AccessToken, RegistryAgent Agent, IReadOnlyList<LocalAgentCopy> Copies, ProjectFacts? ProjectFacts = null)
{
    /// <summary>This target with only the copies under <paramref name="harnessHome"/>, for a personal agent; itself when there is no folder or the agent is a project's.</summary>
    /// <remarks>
    /// <c>delete --harness-home</c>: the ledger records every copy on this machine, under any config folder, so the folder
    /// given narrows the personal copies shown, and removed with <c>--local</c>, to its own. A project's copies are in its
    /// checkouts, not in a config folder, so they stay.
    /// </remarks>
    public AgentTarget Within(string? harnessHome) =>
        harnessHome is null || Agent.ProjectId is not null ? this : this with { Copies = [.. Copies.Where(c => Infrastructure.LocalPaths.IsUnder(harnessHome, c.Path))] };
}

/// <summary>One of this machine's copies of a registry agent.</summary>
/// <param name="Path">The agent file.</param>
/// <param name="Recorded">What the ledger says was last synced there.</param>
/// <param name="HasLocalChanges">True when the file no longer matches that record (edited here and not pushed), or cannot be read.</param>
internal sealed record LocalAgentCopy(string Path, AgentLedgerEntry Recorded, bool HasLocalChanges);

/// <summary>The agent found, or why not.</summary>
/// <param name="Failure">Why the lookup stopped; <see cref="AgentPullRunFailure.AgentNotFound"/> or <see cref="AgentPullRunFailure.Ambiguous"/> carry the full explanation in <paramref name="Detail"/>.</param>
/// <param name="Detail">The failure's detail.</param>
/// <param name="Registry">The registry asked, when it could be resolved.</param>
/// <param name="Target">The agent; <c>null</c> on failure.</param>
internal sealed record AgentTargetResult(AgentPullRunFailure Failure, string? Detail, Uri? Registry, AgentTarget? Target)
{
    public static AgentTargetResult Fail(AgentPullRunFailure failure, string? detail, Uri? registry = null) => new(failure, detail, registry, null);
}

/// <summary>A delete's result.</summary>
/// <param name="Target">What was deleted (or not).</param>
/// <param name="Error">Why the registry refused; <c>null</c> when it is gone.</param>
internal sealed record AgentDeleteResult(AgentTarget Target, string? Error);

/// <summary>A rename's result.</summary>
/// <param name="Target">What was renamed, as it was before.</param>
/// <param name="NewName">The name it has now; <c>null</c> when not renamed.</param>
/// <param name="Error">Why the registry refused (for example, the name is taken); <c>null</c> otherwise.</param>
/// <param name="Edited">The local copies with unpushed changes that stopped the rename before the registry was asked; empty otherwise.</param>
/// <param name="Copies">What happened to each local copy; empty when not renamed.</param>
internal sealed record AgentRenameResult(
    AgentTarget Target, string? NewName, string? Error, IReadOnlyList<LocalAgentCopy> Edited, IReadOnlyList<LocalAgentRename> Copies);

/// <summary>What a rename did to one local copy.</summary>
/// <param name="Path">The agent file, where it was.</param>
/// <param name="Renamed">True when its <c>name</c> line now says the new name.</param>
/// <param name="Note">Why it was left as it was; <c>null</c> when renamed.</param>
/// <param name="AlreadyNamed">Its <c>name</c> line already said the new name (renamed by editing the file), so only its record changed.</param>
/// <param name="Edited">For <paramref name="AlreadyNamed"/>, it has other changes too, still to be pushed.</param>
/// <param name="MovedTo">Where the file is now, when it was named after the old name and moved to the new one; <c>null</c> when it stayed.</param>
/// <param name="StayedBecause">Why a file named after the old name stayed where it is; <c>null</c> otherwise.</param>
internal sealed record LocalAgentRename(
    string Path, bool Renamed, string? Note, bool AlreadyNamed = false, bool Edited = false, string? MovedTo = null, string? StayedBecause = null);
