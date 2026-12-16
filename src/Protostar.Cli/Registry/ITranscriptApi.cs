using System.Text.Json;
using System.Text.Json.Serialization;
using Protostar.Cli.Harness;
using Protostar.Cli.Projects;

namespace Protostar.Cli.Registry;

/// <summary>The registry's machine and transcript endpoints, as the CLI uses them.</summary>
/// <remarks>Never throws for an unreachable registry or a refused request; those come back as typed results.</remarks>
internal interface ITranscriptApi
{
    /// <summary><c>PUT /v1/machines/{id}</c>.</summary>
    Task<ApiResult<bool>> RegisterMachineAsync(Uri registry, string accessToken, Guid id, string name, string operatingSystem, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/machines</c>: the signed-in user's machines, most recently seen first.</summary>
    Task<ApiResult<IReadOnlyList<RemoteMachine>>> ListMachinesAsync(Uri registry, string accessToken, CancellationToken cancellationToken);

    /// <summary><c>PUT /v1/transcripts/{harness}/{key}</c>: registers the transcript and returns where its stored content ends.</summary>
    /// <remarks>
    /// <paramref name="project"/> files it under the project of its working directory; <c>null</c> when that is not known yet.
    /// A registry that does not know <paramref name="machineId"/> answers with <see cref="ApiResult{T}.MachineUnknown"/> set.
    /// </remarks>
    Task<ApiResult<TranscriptPosition>> RegisterTranscriptAsync(
        Uri registry, string accessToken, LocalTranscript transcript, Guid machineId, ProjectFacts? project, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/transcripts/{harness}/{key}/content</c>: appends one chunk of whole lines, compressed on the wire as <paramref name="encoding"/> says.</summary>
    /// <param name="encoding">How the chunk is compressed on the wire; <see cref="ChunkEncoding.Zstd"/> only for a registry that lists <c>zstd-chunk-upload</c>.</param>
    /// <param name="sessionEnded">
    /// Sends <c>Protostar-Session-Ended: true</c>, which says the session ended with this chunk so the registry compacts it
    /// now; only for a registry that lists <c>session-ended-signal</c>. <c>false</c> sends no header at all.
    /// </param>
    /// <remarks>
    /// A registry that does not know <paramref name="machineId"/> answers <see cref="AppendStatus.UnknownMachine"/>, and one
    /// that does not know the transcript answers <see cref="AppendStatus.UnknownTranscript"/>.
    /// </remarks>
    Task<AppendResult> AppendAsync(
        Uri registry, string accessToken, string harness, string key, int revision, long offset, Guid machineId,
        ReadOnlyMemory<byte> chunk, ChunkEncoding encoding, bool sessionEnded, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/transcripts/{harness}/{key}/ended</c>: says the transcript's session ended, when no chunk is left to carry it.</summary>
    /// <remarks>
    /// Callers check the <c>session-ended-endpoint</c> capability first. The registry then compacts the transcript's storage,
    /// off the request; a repeat is harmless. A transcript it does not hold comes back with
    /// <see cref="ApiResult{T}.TranscriptUnknown"/> set.
    /// </remarks>
    Task<ApiResult<bool>> EndedAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken);

    /// <summary><c>DELETE /v1/transcripts/{harness}/{key}</c>: deletes a session for good, with its subagents and their content.</summary>
    /// <remarks>
    /// Callers check the <c>session-delete</c> capability first. A session the registry does not hold comes back with
    /// <see cref="ApiResult{T}.TranscriptUnknown"/> set, and a subagent's key as <see cref="ApiResult{T}.Refused"/>.
    /// </remarks>
    Task<ApiResult<bool>> DeleteAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/transcripts/lookup</c>: where each transcript ends in the registry, or that it holds none of it.</summary>
    /// <remarks>
    /// One request per call; the caller batches, at most <see cref="MaxLookup"/> per call. The answers come back in
    /// request order. A registry from before the endpoint existed fails with a message saying to update it. A subagent
    /// is sent with its session's key, so a registry with <c>session-delete</c> answers whether that session was deleted.
    /// </remarks>
    Task<ApiResult<IReadOnlyList<TranscriptLookup>>> LookupAsync(
        Uri registry, string accessToken, IReadOnlyList<LocalTranscript> transcripts, CancellationToken cancellationToken);

    /// <summary>The most transcripts the registry answers in one lookup (its <c>TranscriptService.MaxLookup</c>).</summary>
    const int MaxLookup = 500;

    /// <summary><c>GET /v1/transcripts</c>.</summary>
    Task<ApiResult<IReadOnlyList<RemoteTranscript>>> ListAsync(Uri registry, string accessToken, TranscriptListQuery query, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/transcripts/{harness}/{key}</c>: one transcript's record and, for a session, its subagents'.</summary>
    /// <remarks>A transcript the registry does not hold comes back with <see cref="ApiResult{T}.TranscriptUnknown"/> set.</remarks>
    Task<ApiResult<TranscriptDetail>> GetAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/transcripts/{id}</c>: as <see cref="GetAsync"/>, for the transcript with the id the registry gave it (registry ADR 0009).</summary>
    /// <remarks>Needs <c>transcript-ids</c>. An id the caller has no transcript by comes back with <see cref="ApiResult{T}.TranscriptUnknown"/> set.</remarks>
    Task<ApiResult<TranscriptDetail>> GetByIdAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/transcripts/{harness}/{key}/content?redacted=true</c>: the transcript's lines with secrets redacted, as a stream.</summary>
    /// <remarks>
    /// <para>
    /// The stream reads straight from the response as it arrives, so a transcript of any size is never held in memory;
    /// disposing it ends the response. Reading it can still fail part way with an <see cref="IOException"/> or
    /// <see cref="HttpRequestException"/> if the connection drops.
    /// </para>
    /// <para>
    /// Always redacted (registry#72): this is for reading a transcript as a person or an agent should. Backups and
    /// verification compare the stored bytes and never use it. A registry from before redaction ignores the parameter
    /// and sends the stored lines.
    /// </para>
    /// </remarks>
    Task<ApiResult<Stream>> OpenRedactedContentAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/transcripts/{harness}/{key}/skills</c>: the skills the transcript (and, for a session, its subagents) used.</summary>
    /// <remarks>
    /// Callers check the <c>session-skills</c> capability first (registry#14). A transcript the registry does not hold
    /// comes back with <see cref="ApiResult{T}.TranscriptUnknown"/> set.
    /// </remarks>
    Task<ApiResult<IReadOnlyList<SessionSkill>>> GetSkillsAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/transcripts/{harness}/{key}/agents</c>: the caller's custom agents the transcript (and, for a session, its subagents) delegated to.</summary>
    /// <remarks>
    /// Callers check the <c>session-agents</c> capability first. Only the caller's own agents come back: the registry
    /// leaves out built-in and plugin agent types. A transcript the registry does not hold comes back with
    /// <see cref="ApiResult{T}.TranscriptUnknown"/> set.
    /// </remarks>
    Task<ApiResult<IReadOnlyList<SessionAgent>>> GetAgentsAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken);
}

/// <summary>One of the caller's custom agents a session delegated to, as the registry reports it.</summary>
/// <remarks>A transcript records only the agent type, so the registry infers the version from push times; the prompt is never kept.</remarks>
internal sealed record SessionAgent
{
    /// <summary>The agent type as the session named it.</summary>
    [JsonPropertyName("name")] public string Name { get; init; } = "";

    /// <summary>How many times the session delegated to it.</summary>
    [JsonPropertyName("uses")] public int Uses { get; init; }

    [JsonPropertyName("firstUsedAt")] public DateTimeOffset? FirstUsedAt { get; init; }
    [JsonPropertyName("lastUsedAt")] public DateTimeOffset? LastUsedAt { get; init; }

    /// <summary>The registry agent it matched; <c>null</c> when it was deleted.</summary>
    [JsonPropertyName("agentId")] public Guid? AgentId { get; init; }

    /// <summary>The project of the agent it matched; <c>null</c> for a personal agent.</summary>
    [JsonPropertyName("projectId")] public Guid? ProjectId { get; init; }

    /// <summary>The version inferred to have been used; <c>null</c> when none had been pushed by the end of the session.</summary>
    [JsonPropertyName("version")] public int? Version { get; init; }

    /// <summary>True when <see cref="Version"/> is set: inferred from push times, never read from the transcript.</summary>
    [JsonPropertyName("versionInferred")] public bool VersionInferred { get; init; }

    /// <summary>True when the agent has since been deleted from the registry, or another agent took its name over after the session.</summary>
    [JsonPropertyName("deleted")] public bool Deleted { get; init; }

    /// <summary>The matched agent's name now; differs from <see cref="Name"/> once it was renamed. <c>null</c> when deleted, or from a registry that does not say.</summary>
    [JsonPropertyName("currentName")] public string? CurrentName { get; init; }

    /// <summary>The name the agent goes by now, the one <c>get_agent</c> and <c>agents pull</c> find: <see cref="CurrentName"/> when the registry gives one, otherwise <see cref="Name"/>.</summary>
    [JsonIgnore] public string LookupName => CurrentName ?? Name;
}

/// <summary>One skill a session used, as the registry reports it.</summary>
/// <remarks>A transcript records only the name, so the registry infers the version from push times; only names, counts and times are kept.</remarks>
internal sealed record SessionSkill
{
    /// <summary>The name as invoked; a plugin skill keeps its <c>plugin:skill</c> form.</summary>
    [JsonPropertyName("name")] public string Name { get; init; } = "";

    /// <summary>How many times it was invoked.</summary>
    [JsonPropertyName("uses")] public int Uses { get; init; }

    [JsonPropertyName("firstUsedAt")] public DateTimeOffset? FirstUsedAt { get; init; }
    [JsonPropertyName("lastUsedAt")] public DateTimeOffset? LastUsedAt { get; init; }

    /// <summary>The registry skill it matched; <c>null</c> when it matched none or was deleted.</summary>
    [JsonPropertyName("skillId")] public Guid? SkillId { get; init; }

    /// <summary>The version inferred to have been used; <c>null</c> when none had been pushed by then.</summary>
    [JsonPropertyName("version")] public int? Version { get; init; }

    /// <summary>True when <see cref="Version"/> is set: inferred from push times, never read from the transcript.</summary>
    [JsonPropertyName("versionInferred")] public bool VersionInferred { get; init; }

    /// <summary>True when the skill has since been deleted from the registry, or another skill took its name over after the use.</summary>
    [JsonPropertyName("deleted")] public bool Deleted { get; init; }

    /// <summary>The matched skill's name now; differs from <see cref="Name"/> once it was renamed. <c>null</c> when it matched none, or from a registry that does not say.</summary>
    [JsonPropertyName("currentName")] public string? CurrentName { get; init; }

    /// <summary>The name the skill goes by now: <see cref="CurrentName"/> when the registry gives one, otherwise <see cref="Name"/>.</summary>
    [JsonIgnore] public string LookupName => CurrentName ?? Name;
}

/// <summary>A value, or why the registry did not return one.</summary>
/// <param name="MachineUnknown">The registry refused because it has no record of the machine the request named.</param>
/// <param name="TranscriptUnknown">The registry answered that it holds no transcript with that harness and key.</param>
/// <param name="MemoryUnknown">The registry answered that the caller has no such project, or no memory file at that path.</param>
/// <param name="Refused">The registry refused the request as invalid (400), so asking again unchanged would get the same answer.</param>
/// <param name="AgentUnknown">The registry answered that the caller has no such agent, or no such version of it.</param>
/// <param name="TranscriptDeleted">The registry refused because the transcript's session was deleted, so it must not be sent again.</param>
internal sealed record ApiResult<T>(
    T? Value, string? Error, bool MachineUnknown = false, bool TranscriptUnknown = false, bool MemoryUnknown = false, bool Refused = false,
    bool AgentUnknown = false, bool TranscriptDeleted = false)
{
    public static ApiResult<T> DeletedTranscript(string error) => new(default, error, TranscriptDeleted: true);

    public bool Ok => Error is null;

    public static ApiResult<T> Success(T value) => new(value, null);

    public static ApiResult<T> Fail(string error) => new(default, error);

    public static ApiResult<T> UnknownMachine(string error) => new(default, error, MachineUnknown: true);

    public static ApiResult<T> UnknownTranscript(string error) => new(default, error, TranscriptUnknown: true);

    public static ApiResult<T> UnknownMemory(string error) => new(default, error, MemoryUnknown: true);

    public static ApiResult<T> RefusedRequest(string error) => new(default, error, Refused: true);

    public static ApiResult<T> UnknownAgent(string error) => new(default, error, AgentUnknown: true);
}

/// <summary>A machine as the registry lists it.</summary>
/// <param name="LastSeenAt">When it first registered, or last sent a backup (a session or its settings) since.</param>
internal sealed record RemoteMachine(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("operatingSystem")] string OperatingSystem,
    [property: JsonPropertyName("registeredAt")] DateTimeOffset RegisteredAt,
    [property: JsonPropertyName("lastSeenAt")] DateTimeOffset LastSeenAt)
{
    /// <summary>The operating system the registry records for an MCP client that signed in to <c>/mcp</c> with write access.</summary>
    public const string ConnectedAppSystem = "mcp-client";

    /// <summary>Whether it is an MCP client (a connected app) rather than a computer.</summary>
    /// <remarks>
    /// Since registry#150 an MCP client that may write is registered as a machine named after the client, so its writes are
    /// attributed. The registry has no kind field: the kind is its operating system, <see cref="ConnectedAppSystem"/>.
    /// </remarks>
    public bool ConnectedApp => string.Equals(OperatingSystem, ConnectedAppSystem, StringComparison.Ordinal);
}

/// <summary>Where a transcript's stored content ends in the registry.</summary>
internal sealed record TranscriptPosition(int Revision, long Length);

/// <summary>What the registry holds of one transcript, as a lookup answers it.</summary>
/// <param name="Known">Whether the registry holds it at all; when false, <paramref name="Revision"/> and <paramref name="Length"/> are <c>null</c>.</param>
/// <param name="Deleted">Whether its session was deleted from the registry, so it must not be sent again; false from a registry without <c>session-delete</c>.</param>
internal sealed record TranscriptLookup(string Harness, string Key, bool Known, int? Revision, long? Length, bool Deleted = false);

/// <summary>What happened to an appended chunk.</summary>
internal enum AppendStatus
{
    /// <summary>Stored; <see cref="AppendResult.Position"/> is the new end.</summary>
    Appended,

    /// <summary>Not at the registry's position, which <see cref="AppendResult.Position"/> carries.</summary>
    Mismatch,

    /// <summary>The registry refused the chunk itself (malformed, too large); retrying the same bytes will not help.</summary>
    Rejected,

    /// <summary>The request did not complete (network, auth, server error); retrying later may.</summary>
    Failed,

    /// <summary>The registry has no record of the machine that sent the chunk, typically after its database was rebuilt.</summary>
    UnknownMachine,

    /// <summary>The registry has no record of the transcript itself, typically after its rows were lost or the database reset.</summary>
    /// <remarks>Only the registry's <c>unknown-transcript</c> problem type means this; any other 404 is <see cref="Rejected"/>.</remarks>
    UnknownTranscript,

    /// <summary>The transcript's session was deleted from the registry, so it must not be sent again.</summary>
    Deleted,
}

/// <summary>How a transcript chunk is compressed on its way to the registry.</summary>
/// <remarks>The registry stores every chunk as zstd whichever it receives (registry ADR 0014); this is the wire only.</remarks>
internal enum ChunkEncoding
{
    /// <summary>gzip, which every registry takes.</summary>
    Gzip,

    /// <summary>zstd at level 3 with a 16 MiB window, as the registry stores it; needs <c>zstd-chunk-upload</c>.</summary>
    Zstd,
}

/// <summary>The result of appending a chunk.</summary>
internal sealed record AppendResult(AppendStatus Status, TranscriptPosition? Position, string? Message);

/// <summary>Filters for listing transcripts.</summary>
/// <param name="Before">Only transcripts last active before this time, to page: the previous page's last <c>lastActivityAt</c>.</param>
/// <param name="KeyPrefix">
/// Only sessions whose key starts with this, ignoring case; needs the <c>transcript-prefix-lookup</c> capability, and at
/// least 4 characters a key may hold, or the registry answers 400.
/// </param>
internal sealed record TranscriptListQuery(
    string? Project, Guid? Machine, string? Harness, DateTimeOffset? Since, int Limit, DateTimeOffset? Before = null, string? KeyPrefix = null);

/// <summary>A transcript as the registry describes it on its own: its record and, for a session, its subagents'.</summary>
/// <param name="Subagents">The session's subagents, earliest first; empty for a subagent.</param>
internal sealed record TranscriptDetail(
    [property: JsonPropertyName("transcript")] RemoteTranscript Transcript,
    [property: JsonPropertyName("subagents")] IReadOnlyList<RemoteTranscript> Subagents);

/// <summary>A transcript as the registry lists it.</summary>
internal sealed record RemoteTranscript
{
    /// <summary>The id the registry gave the transcript (registry ADR 0009), apart from its <see cref="Key"/>; <c>null</c> from a registry older than <c>transcript-ids</c>.</summary>
    [JsonPropertyName("id")] public Guid? Id { get; init; }
    [JsonPropertyName("harness")] public string Harness { get; init; } = "";
    [JsonPropertyName("key")] public string Key { get; init; } = "";
    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    [JsonPropertyName("parentKey")] public string? ParentKey { get; init; }
    [JsonPropertyName("title")] public string? Title { get; init; }
    [JsonPropertyName("firstPrompt")] public string? FirstPrompt { get; init; }
    [JsonPropertyName("projectId")] public Guid? ProjectId { get; init; }
    [JsonPropertyName("project")] public string? Project { get; init; }
    [JsonPropertyName("projectSubpath")] public string? ProjectSubpath { get; init; }
    [JsonPropertyName("workingDirectory")] public string? WorkingDirectory { get; init; }
    [JsonPropertyName("gitBranch")] public string? GitBranch { get; init; }
    [JsonPropertyName("machineId")] public Guid MachineId { get; init; }
    [JsonPropertyName("machineName")] public string? MachineName { get; init; }
    [JsonPropertyName("sourcePath")] public string? SourcePath { get; init; }
    [JsonPropertyName("startedAt")] public DateTimeOffset? StartedAt { get; init; }
    [JsonPropertyName("lastActivityAt")] public DateTimeOffset? LastActivityAt { get; init; }
    [JsonPropertyName("userMessages")] public int UserMessages { get; init; }
    [JsonPropertyName("assistantMessages")] public int AssistantMessages { get; init; }
    [JsonPropertyName("length")] public long Length { get; init; }

    /// <summary>What its current revision takes in the registry's store, compressed, beside <see cref="Length"/>, its raw size; <c>null</c> from a registry older than <c>transcript-stored-bytes</c>.</summary>
    [JsonPropertyName("storedBytes")] public long? StoredBytes { get; init; }
    [JsonPropertyName("subagentCount")] public int SubagentCount { get; init; }

    /// <summary>Where it came from as its latest registration recorded it (registry ADR 0012): machine and system then, CLI and harness versions; <c>null</c> from a registry older than <c>version-provenance</c>.</summary>
    [JsonPropertyName("provenance")] public RegistryProvenance? Provenance { get; init; }
}

internal static class TranscriptJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
