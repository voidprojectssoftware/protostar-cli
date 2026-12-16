using System.Text;
using System.Text.RegularExpressions;
using Protostar.Cli.Agents;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Unit;

/// <summary>
/// An in-memory registry with the registry's agent rules: unchanged by bytes, stale by base, tombstones by last version, and
/// rename that keeps the stored files (and so their old <c>name</c> line), as <c>POST /v1/agents/{name}/rename</c> does.
/// </summary>
internal sealed class FakeAgentApi : IAgentApi
{
    private readonly Dictionary<(Guid?, string), Stored> _agents = [];
    private readonly Dictionary<(Guid?, string), (int Last, string? RenamedTo, IReadOnlyList<RegistryRemovedAgentVersion>? Versions)> _removed = [];

    public List<(string Path, SkillProject? Project)> Pushed { get; } = [];

    public List<int> Bases { get; } = [];

    public int ListCalls { get; private set; }

    public List<(string Name, int? Version)> Downloads { get; } = [];

    /// <summary>The text of an agent file named <paramref name="name"/>.</summary>
    public static string File(string name, string body) => $"---\nname: {name}\ndescription: A test agent.\n---\n{body}\n";

    /// <summary>Another machine pushes a new version of an existing agent with <paramref name="body"/>.</summary>
    public void PushFromElsewhere(Guid? projectId, string name, string body)
    {
        var agent = _agents[(projectId, name)];
        agent.Add(Encoding.UTF8.GetBytes(File(name, body)), agent.Path);
    }

    /// <summary>Puts a new personal or project agent (or a new version of one) in the registry, as a push from elsewhere would.</summary>
    public void Publish(Guid? projectId, string path, string name, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(File(name, body));
        if (_agents.TryGetValue((projectId, name), out var agent))
        {
            agent.Add(bytes, path);
            return;
        }

        var first = _removed.TryGetValue((projectId, name), out var removed) ? removed.Last + 1 : 1;
        _removed.Remove((projectId, name));
        var created = new Stored(name, first);
        created.Add(bytes, path);
        _agents[(projectId, name)] = created;
    }

    public void Delete(Guid? projectId, string name)
    {
        _removed[(projectId, name)] = (_agents[(projectId, name)].Version, null, _agents[(projectId, name)].RemovedVersions);
        _agents.Remove((projectId, name));
    }

    public void Rename(Guid? projectId, string name, string newName)
    {
        var agent = _agents[(projectId, name)];
        _agents.Remove((projectId, name));
        agent.Name = newName;
        _agents[(projectId, newName)] = agent;
        _removed[(projectId, name)] = (agent.Version, newName, agent.RemovedVersions);
        _removed.Remove((projectId, newName));
    }

    public void MoveProject(Guid? from, Guid to, string name)
    {
        _agents[(to, name)] = _agents[(from, name)];
        _agents.Remove((from, name));
    }

    public Task<AgentPushOutcome> PushAgentAsync(
        Uri registry, string accessToken, string relativePath, byte[] content, SkillProject? project, int baseVersion, Guid machineId, CancellationToken cancellationToken)
    {
        Pushed.Add((relativePath, project));
        Bases.Add(baseVersion);
        var name = Regex.Match(Encoding.UTF8.GetString(content), "^name: (.+)$", RegexOptions.Multiline).Groups[1].Value;
        Guid? projectId = project is null ? null : SkillPushServiceTests.FakeRegistryApi.ProjectIdOf(project.Facts);
        var key = (projectId, name);

        if (!_agents.TryGetValue(key, out var agent))
        {
            var last = _removed.GetValueOrDefault(key).Last;
            if (baseVersion >= 1 && baseVersion <= last)
                return Task.FromResult(new AgentPushOutcome(AgentPushStatus.Removed, last, "removed", projectId, RenamedTo: _removed[key].RenamedTo));
            _removed.Remove(key);
            agent = new Stored(name, last + 1);
            agent.Add(content, relativePath);
            _agents[key] = agent;
            return Task.FromResult(new AgentPushOutcome(AgentPushStatus.Created, agent.Version, null, projectId));
        }

        if (agent.Hash == Hash(content))
            return Task.FromResult(new AgentPushOutcome(AgentPushStatus.Unchanged, agent.Version, null, projectId));
        if (baseVersion != agent.Version)
            return Task.FromResult(new AgentPushOutcome(AgentPushStatus.Stale, agent.Version, "stale", projectId));
        agent.Add(content, agent.Path);
        return Task.FromResult(new AgentPushOutcome(AgentPushStatus.Created, agent.Version, null, projectId));
    }

    public Task<ApiResult<RemoteAgentContent>> GetRedactedAgentContentAsync(
        Uri registry, string accessToken, string name, Guid? projectId, int? version, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ApiResult<RemoteAgentContent>> GetAgentContentAsync(
        Uri registry, string accessToken, string name, Guid? projectId, int? version, CancellationToken cancellationToken)
    {
        Downloads.Add((name, version));
        if (!_agents.TryGetValue((projectId, name), out var agent) || !agent.Versions.TryGetValue(version ?? agent.Version, out var stored))
            return Task.FromResult(ApiResult<RemoteAgentContent>.UnknownAgent($"You have no version {version} of agent '{name}'."));
        return Task.FromResult(ApiResult<RemoteAgentContent>.Success(new RemoteAgentContent
        {
            Name = agent.Name, ProjectId = projectId, Version = version ?? agent.Version, Path = stored.Path, ContentHash = Hash(stored.Bytes), Content = stored.Bytes,
        }));
    }

    public List<(string Name, Guid? ProjectId, string? NewName)> Changes { get; } = [];

    public Task<ApiResult<string>> RenameAgentAsync(Uri registry, string accessToken, string name, Guid? projectId, string newName, CancellationToken cancellationToken)
    {
        Changes.Add((name, projectId, newName));
        if (!_agents.ContainsKey((projectId, name)))
            return Task.FromResult(ApiResult<string>.Fail($"You have no agent '{name}'."));
        if (_agents.ContainsKey((projectId, newName)))
            return Task.FromResult(newName == name ? ApiResult<string>.Success(name) : ApiResult<string>.Fail($"You already have an agent named '{newName}'."));
        Rename(projectId, name, newName);
        return Task.FromResult(ApiResult<string>.Success(newName));
    }

    /// <summary>Each name lookup asked for (name-lookup): (name, personal, project).</summary>
    public List<(string Name, bool Personal, Guid? Project)> Lookups { get; } = [];

    /// <summary>Each rename that asked the registry to set the name line (rename-rewrites-name): (name, project, new name).</summary>
    public List<(string Name, Guid? ProjectId, string NewName)> RenamedSettingName { get; } = [];

    /// <summary>When set, a rename that sets the name line answers that a push landed during it.</summary>
    public bool RenameRaces { get; set; }

    /// <summary>Each create template asked for, by name.</summary>
    public List<string> Templates { get; } = [];

    // The registry's lookup rule (registry#181): exact name, only the scopes asked, never picking.
    public Task<NameLookupResult<RegistryAgent>> LookupAgentAsync(
        Uri registry, string accessToken, string name, bool personal, Guid? projectId, CancellationToken cancellationToken)
    {
        Lookups.Add((name, personal, projectId));
        var named = _agents.Where(a => a.Value.Name == name).ToList();
        var asked = named.Where(a => a.Key.Item1 is null ? personal : a.Key.Item1 == projectId).ToList();
        static NameCandidate Candidate(KeyValuePair<(Guid?, string), Stored> a) =>
            new(a.Value.Id, a.Value.Name, a.Key.Item1, a.Key.Item1 is null ? null : "app", a.Value.Version);
        return Task.FromResult(asked.Count switch
        {
            1 => new NameLookupResult<RegistryAgent>(NameLookupOutcome.Found, Listed(asked[0]), [], null),
            0 => new NameLookupResult<RegistryAgent>(NameLookupOutcome.NotFound, null, [.. named.Select(Candidate)], "not found"),
            _ => new NameLookupResult<RegistryAgent>(NameLookupOutcome.Ambiguous, null, [.. asked.Select(Candidate)], "ambiguous"),
        });
    }

    // Like the registry with rewriteName: the rename, then the current file with its name line set, as the next version.
    public Task<RegistryRename> RenameAgentSettingNameAsync(
        Uri registry, string accessToken, string name, Guid? projectId, string newName, CancellationToken cancellationToken, Guid machineId = default)
    {
        RenamedSettingName.Add((name, projectId, newName));
        if (RenameRaces)
            return Task.FromResult(new RegistryRename(null, null, false, "stale", Stale: true));
        if (!_agents.TryGetValue((projectId, name), out var agent))
            return Task.FromResult(new RegistryRename(null, null, false, $"You have no agent '{name}'."));
        if (newName != name && _agents.ContainsKey((projectId, newName)))
            return Task.FromResult(new RegistryRename(null, null, false, $"You already have an agent named '{newName}'."));
        if (newName != name)
            Rename(projectId, name, newName);

        var current = agent.Versions[agent.Version].Bytes;
        var named = AgentInstaller.Named(current, newName);
        var rewritten = !named.AsSpan().SequenceEqual(current);
        if (rewritten)
            agent.Add(named, agent.Path);
        return Task.FromResult(new RegistryRename(newName, agent.Version, rewritten, null));
    }

    public Task<ApiResult<string>> GetAgentTemplateAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken)
    {
        Templates.Add(name);
        return Task.FromResult(name.Contains("refused", StringComparison.Ordinal)
            ? ApiResult<string>.RefusedRequest($"The registry refuses '{name}'.")
            : ApiResult<string>.Success($"---\nname: {(name.Contains('#') ? $"\"{name}\"" : name)}\ndescription: \n---\n\n"));
    }

    public Task<ApiResult<bool>> DeleteAgentAsync(Uri registry, string accessToken, string name, Guid? projectId, CancellationToken cancellationToken)
    {
        Changes.Add((name, projectId, null));
        if (!_agents.ContainsKey((projectId, name)))
            return Task.FromResult(ApiResult<bool>.Fail($"You have no agent '{name}'."));
        Delete(projectId, name);
        return Task.FromResult(ApiResult<bool>.Success(true));
    }

    public Task<RegistryAgentList> ListAgentsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        ListCalls++;
        return Task.FromResult(UncountedList());
    }

    /// <summary>The list as <see cref="ListAgentsAsync"/> answers it, without counting a request (for <see cref="ModelSyncState"/>).</summary>
    public RegistryAgentList UncountedList() => new(
        _agents.Select(Listed).ToList(),
        _removed.Select(r => new RegistryRemovedAgent(r.Key.Item2, r.Key.Item1, r.Value.Last, r.Value.RenamedTo) { Versions = r.Value.Versions ?? [] }).ToList(),
        null);

    /// <summary>The content hashes the registry holds for a version of an agent: its bytes, and its bytes named as the agent is now.</summary>
    public IReadOnlyList<string> VersionHashes(string name, Guid? projectId, int version) =>
        _agents.TryGetValue((projectId, name), out var agent) && agent.Versions.TryGetValue(version, out var stored)
            ? [Hash(stored.Bytes), Hash(AgentInstaller.Named(stored.Bytes, agent.Name))]
            : [];

    private static RegistryAgent Listed(KeyValuePair<(Guid?, string), Stored> a) =>
        new(a.Value.Name, a.Value.Version, a.Value.Hash, a.Key.Item1, a.Key.Item1 is null ? null : "app", a.Value.First, "A test agent.", a.Value.Path);

    private static string Hash(byte[] content) => AgentPushService.Hash(content).ToUpperInvariant();

    private sealed class Stored(string name, int first)
    {
        public string Name { get; set; } = name;

        public Guid Id { get; } = Guid.NewGuid();

        public int First { get; } = first;

        public int Version { get; private set; } = first - 1;

        public Dictionary<int, (byte[] Bytes, string Path)> Versions { get; } = [];

        public string Path => Versions[Version].Path;

        public string Hash => FakeAgentApi.Hash(Versions[Version].Bytes);

        public void Add(byte[] bytes, string path) => Versions[++Version] = (bytes, path);

        // What the registry's tombstone keeps of each version (agent-tombstone-hashes).
        public IReadOnlyList<RegistryRemovedAgentVersion> RemovedVersions =>
            Versions.OrderBy(v => v.Key).Select(v => new RegistryRemovedAgentVersion(v.Key, FakeAgentApi.Hash(v.Value.Bytes))).ToList();
    }
}
