using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Sync;

namespace Protostar.Cli.Agents;

/// <summary>Backs up local custom agents to the registry: <c>protostar agents push</c> and the capture hook's background push.</summary>
/// <remarks>
/// The agents' copy of <see cref="Skills.ISkillPushService"/> (ADR 0003). Returns data only; <see cref="AgentPushPresenter"/> renders it.
/// </remarks>
internal interface IAgentPushService
{
    /// <summary>Discovers the requested agents and uploads each changed one as a new version.</summary>
    /// <remarks>
    /// <para>
    /// One request per agent, so one refusal never fails the others. A project agent is sent with its folder's facts. A
    /// file without a <c>name</c> (or <c>description</c>) in its front matter is refused here without being sent, since
    /// Claude Code would not load it. Two files of one scope with the same name: the first is pushed, an identical later
    /// one skipped, a different one reported as a conflict.
    /// </para>
    /// <para>
    /// Each push names the version its copy last synced (from <see cref="IAgentLedger"/>), so an edit made from an older
    /// version is refused as <see cref="AgentPushStatus.Stale"/> and the refusal is remembered. Except from the hook, a run
    /// with agents the ledger says are synced lists the registry's agents once and asks how every copy left to settle stands
    /// (one sync-state request, registry ADR 0007), so a copy of an agent deleted or renamed elsewhere is reported
    /// (<see cref="AgentPushStatus.Removed"/>) instead of uploaded, unless <see cref="AgentPushRequest.Force"/>. A failed
    /// sync-state request stops the run before anything is uploaded or recorded (<see cref="AgentPushRunFailure.SyncStateFailed"/>).
    /// </para>
    /// <para>
    /// A file whose <c>name</c> line no longer says the agent it synced as is refused (<see cref="AgentPushStatus.Refused"/>),
    /// naming <c>agents rename</c>: uploading it would fork the agent into two at one path (cli#143). That refusal, and a
    /// same-name duplicate's, are remembered in the ledger like the registry's, so the hook does not offer the file again
    /// until it changes (a duplicate's until it is the only file with its name).
    /// </para>
    /// </remarks>
    Task<AgentPushRunResult> PushAsync(AgentPushRequest request, CancellationToken cancellationToken);

    /// <summary>What the registry is asked about this machine's agents, so a whole sync asks once: one question per copy.</summary>
    /// <remarks>
    /// Discovers and hashes the agents <paramref name="request"/> names, as <see cref="PushAsync"/> would, and resolves each
    /// project folder once. Sync passes the result to <see cref="ISyncStateAnswers.AskAsync"/> with the skills' before
    /// pushing or pulling either; the push and the pull then find their answers there. Empty for a fake that has none.
    /// </remarks>
    Task<IReadOnlyList<SyncStateQuestion>> SyncStateQuestionsAsync(AgentPushRequest request, string accessToken, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SyncStateQuestion>>([]);

    /// <summary>The agents the push would upload: those whose bytes differ from their ledger record. Local only: no network.</summary>
    /// <remarks>
    /// What the capture hook asks at <c>SessionEnd</c> before starting a background push, so a session that changed no agent
    /// costs a hash of each agent file and nothing else. A file already refused with these exact bytes (by the registry, or as a
    /// rename by edit or a same-name duplicate that still is one), and a
    /// file without a name, do not count: pushing them again would only be refused again.
    /// </remarks>
    IReadOnlyList<DiscoveredAgent> Changed(string? harnessHome, string? projectStart, string? registry);

    /// <summary>How each of <paramref name="agents"/> stands against what this machine last backed up to <paramref name="registry"/>, by file.</summary>
    /// <remarks>
    /// Local only, as <see cref="Changed"/>. A file that cannot be read or has no name, and every agent when
    /// <paramref name="registry"/> is not a registry address, is left out. Empty for a fake that has none.
    /// </remarks>
    IReadOnlyDictionary<string, LocalBackup> Backups(IReadOnlyList<DiscoveredAgent> agents, string? registry) => new Dictionary<string, LocalBackup>();
}

/// <summary>What to push and where.</summary>
/// <param name="Names">Agent names to push (case-insensitive); empty pushes every discovered agent.</param>
/// <param name="HarnessId">Limit discovery to this harness; <c>null</c> for every harness.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="ProjectStart">Where the project-scope walk-up starts; <c>null</c> skips project agents.</param>
/// <param name="Registry">The <c>--registry</c> option; <c>null</c> falls back to the environment, the saved default, then the built-in one.</param>
/// <param name="Force">
/// Upload even when the ledger says the registry has this content, replace the registry's version when it changed elsewhere
/// since this copy synced (keep mine; the replaced version stays in history), and restore a deleted or renamed agent as new.
/// </param>
/// <param name="FromHook">
/// The capture hook's background push: the ledger is trusted without listing the registry, content the registry already
/// refused is reported from the ledger without asking again, and a file without a name or description is left out (the
/// command reports it).
/// </param>
/// <param name="As">
/// Push the one selected agent as a new registry agent of this name (keep both): its <c>name</c> line is set to it, and the
/// file is moved to <c>&lt;As&gt;.md</c> beside it, here and as the path the registry keeps, so the original agent can be
/// pulled back to the path it had.
/// </param>
internal sealed record AgentPushRequest(
    IReadOnlyList<string> Names, string? HarnessId, string? HarnessHome, string? ProjectStart, string? Registry, bool Force = false, bool FromHook = false,
    string? As = null)
{
    /// <summary>The cluster this machine keeps to, which then decides what is pushed; <c>null</c> for a command, which takes what it is told.</summary>
    public ClusterFilter? Cluster { get; init; }
}

/// <summary>Why a push run stopped before uploading anything.</summary>
internal enum AgentPushRunFailure
{
    /// <summary>The run went ahead; see the entries.</summary>
    None,

    /// <summary>The registry URL is not an absolute http(s) URL.</summary>
    InvalidRegistry,

    /// <summary>A <c>--harness</c> id matched no registered harness.</summary>
    UnknownHarness,

    /// <summary>The named harness has no custom agents.</summary>
    Unsupported,

    /// <summary>A requested agent name was not found on this machine.</summary>
    AgentNotFound,

    /// <summary>There is no stored session for the registry.</summary>
    NotLoggedIn,

    /// <summary>The stored session expired and could not be refreshed.</summary>
    SessionExpired,

    /// <summary>The registry did not answer.</summary>
    RegistryUnreachable,

    /// <summary>The registry speaks another API major or does not support agents; the detail says which.</summary>
    Incompatible,

    /// <summary>
    /// <c>--as</c> needs exactly one local agent to push under a new name that nothing in its scope, here or in the registry,
    /// already answers to, and a free file name for it; see the detail.
    /// </summary>
    InvalidAs,

    /// <summary>The registry would not list the agents needed to confirm what the ledger says; see the detail.</summary>
    ListFailed,

    /// <summary>The registry did not answer how this machine's copies of its agents stand (<c>POST /v1/sync-state</c>), so nothing was changed; see the detail.</summary>
    SyncStateFailed,

    /// <summary>The access token in use is read-only, so there is no push.</summary>
    ReadOnlyToken,

    /// <summary>The cluster this machine keeps to cannot be used; the detail says why and what to do.</summary>
    NoCluster,
}

/// <summary>One agent file and what happened to it.</summary>
internal sealed record AgentPushEntry(DiscoveredAgent Agent, AgentPushOutcome Outcome);

/// <summary>The result of a push run.</summary>
/// <param name="Failure">Why the run stopped early, or <see cref="AgentPushRunFailure.None"/>.</param>
/// <param name="Detail">The offending value or explanation for a failure.</param>
/// <param name="Registry">The registry the run targeted; <c>null</c> when its URL was invalid.</param>
/// <param name="Entries">One entry per discovered agent file, in discovery order; empty on an early failure.</param>
internal sealed record AgentPushRunResult(AgentPushRunFailure Failure, string? Detail, Uri? Registry, IReadOnlyList<AgentPushEntry> Entries)
{
    /// <summary>True when the run went ahead and every agent reached the registry (or was an identical duplicate).</summary>
    public bool Succeeded => Failure == AgentPushRunFailure.None && Entries.All(e => e.Outcome.Succeeded || e.Outcome.Status is AgentPushStatus.Skipped or AgentPushStatus.OffDefaultBranch);

    /// <summary>Something said once about the run: a project agent was pushed from a checkout whose default branch could not be told (cli#78).</summary>
    public string? Warning { get; init; }

    /// <summary>
    /// For a run of named agents, the other agents here whose current content was refused earlier and not sent since; empty
    /// for a run of every agent, whose entries already say so.
    /// </summary>
    /// <remarks>Lets the record of a run that settled the named agents say what is still not backed up (cli#143).</remarks>
    public IReadOnlyList<DiscoveredAgent> StillRefused { get; init; } = [];

    public static AgentPushRunResult Fail(AgentPushRunFailure failure, string? detail, Uri? registry = null) => new(failure, detail, registry, []);
}
