using Protostar.Cli.Auth;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Mcp;

/// <summary>Reads the user's backed-up sessions, memory and custom agents from the registry for <c>protostar mcp</c>, never changing anything.</summary>
internal interface IAgentHistoryService
{
    /// <summary>The registry's sessions matching <paramref name="query"/>, newest activity first.</summary>
    /// <remarks>Only what the registry holds: unlike <c>sessions list</c>, nothing on this machine is read.</remarks>
    Task<SessionListResult> ListSessionsAsync(string? registry, TranscriptListQuery query, CancellationToken cancellationToken);

    /// <summary>Finds a session by id or id prefix, as <c>sessions show</c> does (<see cref="ISessionReader.OpenAsync"/>).</summary>
    Task<SessionOpenResult> OpenSessionAsync(string? registry, string id, CancellationToken cancellationToken);

    /// <summary>Finds a session by id or id prefix and lists the skills it and its subagents used, with the versions the registry infers.</summary>
    Task<SessionSkillsResult> GetSessionSkillsAsync(string? registry, string id, CancellationToken cancellationToken);

    /// <summary>Finds a session by id or id prefix and lists the user's custom agents it and its subagents delegated to, as the registry matches them.</summary>
    /// <remarks>The agents are the registry's answer as it is: names are not matched again here.</remarks>
    Task<SessionAgentsResult> GetSessionAgentsAsync(string? registry, string id, CancellationToken cancellationToken);

    /// <summary>A project's memory files, or the one at <paramref name="path"/>, with secrets redacted by the registry.</summary>
    /// <param name="project">The project's id, or text in its name, matched against the projects that have memory.</param>
    /// <param name="id">One file by its id (registry ADR 0009), wherever it is filed now, instead of <paramref name="project"/> and <paramref name="path"/>.</param>
    Task<MemoryReadResult> GetMemoryAsync(string? registry, string project, string? path, Guid? id, CancellationToken cancellationToken);

    /// <summary>One of the user's custom agents, its file with secrets redacted by the registry.</summary>
    /// <param name="name">The agent's exact name, as search shows it.</param>
    /// <param name="project">
    /// The agent's project: its name or id, or text in its name. <c>null</c> picks the one agent of that name, which must be
    /// unambiguous; when the name is both a personal and a project agent, or in several projects, the candidates come back.
    /// </param>
    /// <param name="personal">Only the personal agent of that name (in <c>~/.claude/agents</c>), never a project one; not given with <paramref name="project"/>.</param>
    /// <param name="version">The version to read; <c>null</c> for the current one.</param>
    Task<AgentReadResult> GetAgentAsync(string? registry, string name, string? project, bool personal, int? version, CancellationToken cancellationToken);
}

/// <summary>Whether <see cref="IAgentHistoryService.GetAgentAsync"/> found the agent it was asked for.</summary>
internal enum AgentReadOutcome
{
    Found,

    /// <summary>The user has no agent of that name (in that project), or no such version.</summary>
    NotFound,

    /// <summary>The name matches agents in more than one scope; <see cref="AgentReadResult.Candidates"/> lists them.</summary>
    Ambiguous,

    /// <summary>The registry could not be asked; <see cref="AgentReadResult.Failure"/> says why.</summary>
    Failed,
}

/// <summary>The result of reading one custom agent.</summary>
/// <param name="Detail">For <see cref="AgentReadOutcome.Failed"/> or <see cref="AgentReadOutcome.NotFound"/>, the reason in words.</param>
/// <param name="ProjectName">The project of the agent found, for a project agent.</param>
/// <param name="Candidates">For <see cref="AgentReadOutcome.Ambiguous"/>, the agents of that name to choose from.</param>
internal sealed record AgentReadResult(
    AgentReadOutcome Outcome, SessionSyncFailure Failure, string? Detail, Uri? Registry, RemoteAgentContent? Content, string? ProjectName,
    IReadOnlyList<RegistryAgent> Candidates)
{
    public static AgentReadResult Fail(SessionSyncFailure failure, string? detail, Uri? registry) =>
        new(AgentReadOutcome.Failed, failure, detail, registry, null, null, []);

    public static AgentReadResult NotFound(string detail, Uri registry) =>
        new(AgentReadOutcome.NotFound, SessionSyncFailure.None, detail, registry, null, null, []);
}

/// <summary>The skills a session used, or why they could not be listed.</summary>
/// <param name="Session">The lookup of the session; its outcome says whether it was found, and why not.</param>
/// <param name="Skills">The skills, earliest first used first; empty unless the session was found and listed.</param>
internal sealed record SessionSkillsResult(SessionOpenResult Session, IReadOnlyList<SessionSkill> Skills);

/// <summary>The custom agents a session delegated to, or why they could not be listed.</summary>
/// <param name="Session">The lookup of the session; its outcome says whether it was found, and why not.</param>
/// <param name="Agents">The agents as the registry matched them, earliest first used first; empty unless the session was found and listed.</param>
internal sealed record SessionAgentsResult(SessionOpenResult Session, IReadOnlyList<SessionAgent> Agents);

/// <summary>Production <see cref="IAgentHistoryService"/>.</summary>
/// <remarks>
/// Every call resolves the registry and the stored sign-in afresh, so signing in while the server runs takes effect on
/// the next call, and checks through <see cref="IRegistryCapabilities"/> that the registry speaks this CLI's API
/// (<c>/v1/meta</c> is read once per server process).
/// Nothing here registers the machine or writes to the registry.
/// </remarks>
internal sealed class AgentHistoryService : IAgentHistoryService
{
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly ITranscriptApi _transcripts;
    private readonly IMemoryReader _memory;
    private readonly IAgentApi _agents;
    private readonly ISessionReader _reader;

    public AgentHistoryService(
        IAccessTokenProvider tokens, IRegistryCapabilities capabilities, ITranscriptApi transcripts, IMemoryReader memory, IAgentApi agents, ISessionReader reader)
    {
        _tokens = tokens;
        _capabilities = capabilities;
        _transcripts = transcripts;
        _memory = memory;
        _agents = agents;
        _reader = reader;
    }

    /// <inheritdoc />
    public async Task<SessionListResult> ListSessionsAsync(string? registry, TranscriptListQuery query, CancellationToken cancellationToken)
    {
        var connection = await ConnectAsync(registry, cancellationToken);
        if (connection.Failure != SessionSyncFailure.None)
            return new SessionListResult(connection.Failure, connection.Detail, connection.Registry, []);

        var listed = await _transcripts.ListAsync(connection.Registry!, connection.Token!, query, cancellationToken);
        return listed.Ok
            ? new SessionListResult(SessionSyncFailure.None, null, connection.Registry, [.. listed.Value!.Select(t => new ListedSession(t, null))])
            : new SessionListResult(SessionSyncFailure.RegistryUnreachable, listed.Error, connection.Registry, []);
    }

    /// <inheritdoc />
    public Task<SessionOpenResult> OpenSessionAsync(string? registry, string id, CancellationToken cancellationToken) =>
        _reader.OpenAsync(registry, null, id, cancellationToken);

    /// <inheritdoc />
    public async Task<SessionSkillsResult> GetSessionSkillsAsync(string? registry, string id, CancellationToken cancellationToken)
    {
        var connection = await ConnectAsync(registry, cancellationToken);
        if (connection.Failure != SessionSyncFailure.None)
            return new SessionSkillsResult(SessionOpenResult.Fail(connection.Failure, connection.Detail, connection.Registry), []);

        var opened = await _reader.OpenAsync(registry, null, id, cancellationToken);
        if (opened.Outcome != SessionOpenOutcome.Found)
            return new SessionSkillsResult(opened, []);

        var transcript = opened.Session!.Detail.Transcript;
        var skills = await _transcripts.GetSkillsAsync(connection.Registry!, connection.Token!, transcript.Harness, transcript.Key, cancellationToken);
        return skills.Ok
            ? new SessionSkillsResult(opened, skills.Value!)
            : new SessionSkillsResult(SessionOpenResult.Fail(SessionSyncFailure.RegistryUnreachable, skills.Error, connection.Registry), []);
    }

    /// <inheritdoc />
    public async Task<SessionAgentsResult> GetSessionAgentsAsync(string? registry, string id, CancellationToken cancellationToken)
    {
        var connection = await ConnectAsync(registry, cancellationToken);
        if (connection.Failure != SessionSyncFailure.None)
            return new SessionAgentsResult(SessionOpenResult.Fail(connection.Failure, connection.Detail, connection.Registry), []);

        var opened = await _reader.OpenAsync(registry, null, id, cancellationToken);
        if (opened.Outcome != SessionOpenOutcome.Found)
            return new SessionAgentsResult(opened, []);

        var transcript = opened.Session!.Detail.Transcript;
        var agents = await _transcripts.GetAgentsAsync(connection.Registry!, connection.Token!, transcript.Harness, transcript.Key, cancellationToken);
        return agents.Ok
            ? new SessionAgentsResult(opened, agents.Value!)
            : new SessionAgentsResult(SessionOpenResult.Fail(SessionSyncFailure.RegistryUnreachable, agents.Error, connection.Registry), []);
    }

    /// <inheritdoc />
    public Task<MemoryReadResult> GetMemoryAsync(string? registry, string project, string? path, Guid? id, CancellationToken cancellationToken) =>
        _memory.ReadAsync(new MemoryReadRequest(registry, project, path, Id: id), cancellationToken);

    /// <inheritdoc />
    public async Task<AgentReadResult> GetAgentAsync(string? registry, string name, string? project, bool personal, int? version, CancellationToken cancellationToken)
    {
        var connection = await ConnectAsync(registry, cancellationToken);
        if (connection.Failure != SessionSyncFailure.None)
            return AgentReadResult.Fail(connection.Failure, connection.Detail, connection.Registry);
        var (url, token) = (connection.Registry!, connection.Token!);

        // The list says which scopes have an agent of that name, so a project can be given by name and left out when only one has it.
        var listed = await _agents.ListAgentsAsync(url, token, cancellationToken);
        if (listed.Agents is not { } agents)
            return AgentReadResult.Fail(SessionSyncFailure.RegistryUnreachable, listed.Error, url);

        var named = agents.Where(a => string.Equals(a.Name, name, StringComparison.Ordinal)).ToList();
        var matches = personal ? named.Where(a => a.ProjectId is null).ToList()
            : project is null ? named
            : Guid.TryParse(project, out var id) ? named.Where(a => a.ProjectId == id).ToList()
            : named.Where(a => a.ProjectName?.Contains(project, StringComparison.OrdinalIgnoreCase) == true).ToList();
        if (matches.Count == 0)
        {
            var where = personal ? " among your personal agents" : project is null ? "" : $" in a project matching '{project}'";
            return AgentReadResult.NotFound($"You have no agent named '{name}'{where}. Use search with kind agent to find one.", url);
        }
        if (matches.Count > 1)
            return new AgentReadResult(AgentReadOutcome.Ambiguous, SessionSyncFailure.None, null, url, null, null, matches);

        var agent = matches[0];
        var content = await _agents.GetRedactedAgentContentAsync(url, token, agent.Name, agent.ProjectId, version, cancellationToken);
        if (content.Ok)
            return new AgentReadResult(AgentReadOutcome.Found, SessionSyncFailure.None, null, url, content.Value, agent.ProjectName, []);
        return content.AgentUnknown
            ? AgentReadResult.NotFound(content.Error!, url)
            : AgentReadResult.Fail(SessionSyncFailure.RegistryUnreachable, content.Error, url);
    }

    private sealed record Connection(SessionSyncFailure Failure, string? Detail, Uri? Registry, string? Token);

    // The registry, a current access token, and a registry that speaks this CLI's API.
    private async Task<Connection> ConnectAsync(string? registryOption, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException ex)
        {
            return new Connection(SessionSyncFailure.InvalidRegistry, ex.Message, null, null);
        }

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } stored })
            return new Connection(SessionSyncService.SessionFailure(lookup.State), lookup.Problem, registry, null);

        var check = await _capabilities.RequireAsync(registry, cancellationToken);
        if (!check.Ok)
            return new Connection(SessionSyncService.CheckFailure(check), check.Detail, registry, null);

        return new Connection(SessionSyncFailure.None, null, registry, stored.AccessToken);
    }
}
