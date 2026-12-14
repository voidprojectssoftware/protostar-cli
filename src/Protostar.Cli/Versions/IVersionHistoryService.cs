using Protostar.Cli.Agents;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Versions;

/// <summary>Lists and compares the versions of a skill or an agent: <c>protostar skills history</c>, <c>skills diff</c> and their agent twins.</summary>
/// <remarks>
/// <para>
/// The skill or agent is found as <c>show</c> finds it (<see cref="ISkillChangeService.FindAsync"/>,
/// <see cref="IAgentChangeService.FindAsync"/>): this folder's project's, otherwise the global or personal one. A name that
/// is no longer live but was deleted is looked up among the registry's removed names, so its history is still listed: the
/// registry keeps each version's number and content hash, not its content.
/// </para>
/// <para>
/// A diff downloads both versions with secrets redacted, as <c>show</c> reads them, and compares them here: the registry
/// serves every version by number, so it has nothing to add. Returns data only; <see cref="VersionHistoryPresenter"/> renders it.
/// </para>
/// </remarks>
internal interface IVersionHistoryService
{
    /// <summary>The versions of the skill or agent <paramref name="request"/> names, newest first.</summary>
    Task<HistoryResult> HistoryAsync(HistoryRequest request, CancellationToken cancellationToken);

    /// <summary>Compares version <paramref name="from"/> with version <paramref name="to"/> of the skill or agent <paramref name="request"/> names.</summary>
    /// <param name="request">Which skill or agent.</param>
    /// <param name="from">The older side; <c>null</c> for the version before <paramref name="to"/>.</param>
    /// <param name="to">The newer side; <c>null</c> for the current version.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    Task<DiffResult> DiffAsync(HistoryRequest request, int? from, int? to, CancellationToken cancellationToken);

    /// <summary>Compares the registry's current version of the skill or agent <paramref name="request"/> names with this machine's copy.</summary>
    /// <remarks>
    /// Sends nothing: it downloads the current version as <c>pull</c> does, reads the copy as <c>show --local</c> does, and
    /// compares the two here. Neither side is redacted, since the copy on this machine is shown as it is by <c>show --local</c>.
    /// </remarks>
    /// <param name="request">Which skill or agent.</param>
    /// <param name="harnessHome">The <c>--harness-home</c> option, where this machine's copy is looked for.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    Task<DiffResult> DiffLocalAsync(HistoryRequest request, string? harnessHome, CancellationToken cancellationToken);
}

/// <summary>Which skill or agent's versions to read.</summary>
/// <param name="Kind">A skill or an agent.</param>
/// <param name="Name">Its exact name.</param>
/// <param name="Registry">The <c>--registry</c> option; <c>null</c> falls back to the environment, the saved default, then the built-in one.</param>
/// <param name="ProjectStart">The folder whose project's skill or agent is meant; <c>null</c> means the global skill or personal agent only.</param>
/// <param name="ProjectOnly">For an agent, only the project's (<c>--project</c> given).</param>
/// <param name="Id">The skill's or agent's own id, from <c>--id</c>, instead of <paramref name="Name"/>; <c>null</c> to go by the name.</param>
internal sealed record HistoryRequest(HistoryKind Kind, string Name, string? Registry, string? ProjectStart, bool ProjectOnly = false, Guid? Id = null);

/// <summary>The skill or agent whose versions were read.</summary>
/// <param name="Name">Its name, or the name it was deleted under.</param>
/// <param name="ProjectId">Its project; <c>null</c> for a global skill or personal agent.</param>
/// <param name="ProjectName">That project's name, when the registry said.</param>
internal sealed record HistoryTarget(Uri Registry, string AccessToken, HistoryKind Kind, string Name, Guid? ProjectId, string? ProjectName);

/// <summary>How finding the skill or agent went: the target, or why there is none.</summary>
/// <param name="Target">The skill or agent; <c>null</c> when it was not found or could not be looked up.</param>
/// <param name="SkillFind">For a skill that was not found, the lookup, which says why.</param>
/// <param name="AgentFind">For an agent that was not found, the lookup, which says why.</param>
/// <param name="TooOld">True when the registry does not list versions (before registry#167).</param>
/// <param name="Registry">The registry, when it could be resolved.</param>
internal sealed record HistoryFind(HistoryTarget? Target, SkillTargetResult? SkillFind, AgentTargetResult? AgentFind, bool TooOld, Uri? Registry);

/// <summary>A history, or why there is none.</summary>
/// <param name="History">The registry's entries; <c>null</c> on failure.</param>
/// <param name="Error">Why the registry could not list them; <c>null</c> otherwise.</param>
internal sealed record HistoryResult(HistoryFind Find, RegistryHistory? History, string? Error);

/// <summary>A comparison of two versions.</summary>
/// <param name="From">The older version compared.</param>
/// <param name="To">The newer version compared.</param>
/// <param name="Files">Every file added, removed or changed, the main file (<c>SKILL.md</c>, or the agent's file) first.</param>
/// <param name="Error">Why there is no comparison; <c>null</c> otherwise.</param>
internal sealed record DiffResult(HistoryFind Find, int From, int To, IReadOnlyList<FileDiff> Files, string? Error)
{
    /// <summary>For <c>diff --local</c>, this machine's copy, the newer side: <see cref="To"/> is then the registry's version too.</summary>
    public string? LocalPath { get; init; }

    /// <summary>For <c>diff --local</c>, whether the copy is as this machine last synced it, so the registry's is simply newer.</summary>
    public bool LocalUnedited { get; init; }
}

/// <summary>One file that differs between two versions.</summary>
/// <param name="Path">Its path in the newer version (in the older one for a removed file).</param>
/// <param name="Change"><c>added</c>, <c>removed</c> or <c>changed</c>.</param>
/// <param name="Lines">
/// For the main file, its unified diff (hunk headers and lines starting with a space, <c>-</c> or <c>+</c>); <c>null</c> for
/// the other files, a file that is not text, or one too long to compare.
/// </param>
/// <param name="OldPath">For an agent whose file moved between the versions, where it was.</param>
internal sealed record FileDiff(string Path, string Change, IReadOnlyList<string>? Lines, string? OldPath = null);
