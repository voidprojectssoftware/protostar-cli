using System.Security.Cryptography;
using System.Text;
using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Versions;

/// <summary>Production <see cref="IVersionHistoryService"/>.</summary>
internal sealed class VersionHistoryService : IVersionHistoryService
{
    private const string SkillManifest = "SKILL.md";

    private readonly ISkillChangeService _skills;
    private readonly IAgentChangeService _agents;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryApi _registry;
    private readonly IAgentApi _agentApi;
    private readonly ISkillReadApi _skillReads;
    private readonly IVersionHistoryApi _versions;
    private readonly ISkillEditService _skillCopies;
    private readonly IAgentEditService _agentCopies;

    public VersionHistoryService(
        ISkillChangeService skills, IAgentChangeService agents, IRegistryCapabilities capabilities, IAccessTokenProvider tokens,
        IRegistryApi registry, IAgentApi agentApi, ISkillReadApi skillReads, IVersionHistoryApi versions, ISkillEditService skillCopies,
        IAgentEditService agentCopies)
    {
        _skillCopies = skillCopies;
        _agentCopies = agentCopies;
        _skills = skills;
        _agents = agents;
        _capabilities = capabilities;
        _tokens = tokens;
        _registry = registry;
        _agentApi = agentApi;
        _skillReads = skillReads;
        _versions = versions;
    }

    /// <inheritdoc />
    public async Task<HistoryResult> HistoryAsync(HistoryRequest request, CancellationToken cancellationToken)
    {
        var needs = request.Kind == HistoryKind.Skill ? RegistryCapability.SkillVersions : RegistryCapability.AgentVersions;
        var find = await FindAsync(request, needs, includeDeleted: true, cancellationToken);
        if (find.Target is not { } target)
            return new HistoryResult(find, null, null);

        var listed = await _versions.GetVersionsAsync(target.Registry, target.AccessToken, target.Kind, target.Name, target.ProjectId, cancellationToken);
        return new HistoryResult(find, listed.Value?.PerVersion(), listed.Error);
    }

    /// <inheritdoc />
    public async Task<DiffResult> DiffAsync(HistoryRequest request, int? from, int? to, CancellationToken cancellationToken)
    {
        // A diff downloads two versions, which needs only the reads `show` uses, so it works on a registry without version lists.
        var needs = request.Kind == HistoryKind.Skill ? RegistryCapability.SkillRedactedRead : RegistryCapability.AgentContent;
        var find = await FindAsync(request, needs, includeDeleted: false, cancellationToken);
        if (find.Target is not { } target)
            return new DiffResult(find, 0, 0, [], null);

        var (current, first) = Range(find);
        var newer = to ?? current;
        var older = from ?? newer - 1;
        if (from is null && older < first)
            return new DiffResult(find, older, newer, [], $"{target.Name} has only one version (v{newer}), so there is nothing to compare it with.");
        if (older >= newer)
            return new DiffResult(find, older, newer, [], $"v{older} is not older than v{newer}, the version it would be compared with.");

        if (target.Kind == HistoryKind.Skill)
        {
            var a = await _skillReads.GetRedactedSkillFilesAsync(target.Registry, target.AccessToken, target.Name, target.ProjectId, older, cancellationToken);
            if (a.Content is null)
                return new DiffResult(find, older, newer, [], $"Could not read v{older}: {a.Error}");
            var b = await _skillReads.GetRedactedSkillFilesAsync(target.Registry, target.AccessToken, target.Name, target.ProjectId, newer, cancellationToken);
            if (b.Content is null)
                return new DiffResult(find, older, newer, [], $"Could not read v{newer}: {b.Error}");
            return new DiffResult(find, older, newer, CompareSkill(a.Content.Files, b.Content.Files), null);
        }

        var x = await _agentApi.GetRedactedAgentContentAsync(target.Registry, target.AccessToken, target.Name, target.ProjectId, older, cancellationToken);
        if (x.Value is not { } oldAgent)
            return new DiffResult(find, older, newer, [], $"Could not read v{older}: {x.Error}");
        var y = await _agentApi.GetRedactedAgentContentAsync(target.Registry, target.AccessToken, target.Name, target.ProjectId, newer, cancellationToken);
        if (y.Value is not { } newAgent)
            return new DiffResult(find, older, newer, [], $"Could not read v{newer}: {y.Error}");
        return new DiffResult(find, older, newer, CompareAgent(oldAgent, newAgent), null);
    }

    /// <inheritdoc />
    public async Task<DiffResult> DiffLocalAsync(HistoryRequest request, string? harnessHome, CancellationToken cancellationToken)
    {
        var needs = request.Kind == HistoryKind.Skill ? RegistryCapability.SkillRedactedRead : RegistryCapability.AgentContent;
        var find = await FindAsync(request, needs, includeDeleted: false, cancellationToken);
        if (find.Target is not { } target)
            return new DiffResult(find, 0, 0, [], null);

        var (current, _) = Range(find);
        if (target.Kind == HistoryKind.Skill)
        {
            var local = _skillCopies.ShowLocal(target.Name, harnessHome, request.ProjectStart);
            if (local is not { Skill: { } skill, Files: { } files })
                return new DiffResult(find, current, current, [], local.Problem);
            var stored = await _registry.GetSkillFilesAsync(target.Registry, target.AccessToken, target.Name, target.ProjectId, null, cancellationToken);
            if (stored.Content is null)
                return new DiffResult(find, current, current, [], $"Could not read v{current}: {stored.Error}");
            var here = files.Select(f => new RegistrySkillFile(f.RelativePath, Convert.ToHexString(SHA256.HashData(f.Content)), f.Content)).ToList();
            return new DiffResult(find, stored.Content.Version, stored.Content.Version, CompareSkill(stored.Content.Files, here), null) { LocalPath = skill.Path, LocalUnedited = find.SkillFind?.Target?.Copies.Any(c => SamePath(c.Path, skill.Path) && !c.HasLocalChanges) == true };
        }

        var copy = _agentCopies.ShowLocal(target.Name, harnessHome, request.ProjectStart);
        if (copy is not { Agent: { } agent, Content: { } content })
            return new DiffResult(find, current, current, [], copy.Problem);
        var read = await _agentApi.GetAgentContentAsync(target.Registry, target.AccessToken, target.Name, target.ProjectId, null, cancellationToken);
        if (read.Value is not { } registryAgent)
            return new DiffResult(find, current, current, [], $"Could not read v{current}: {read.Error}");
        var same = registryAgent.Content.AsSpan().SequenceEqual(content);
        IReadOnlyList<FileDiff> diff = same ? [] : [new FileDiff(Path.GetFileName(agent.Path), "changed", LineDiff.Unified(Text(registryAgent.Content), Text(content)))];
        return new DiffResult(find, registryAgent.Version, registryAgent.Version, diff, null) { LocalPath = agent.Path, LocalUnedited = find.AgentFind?.Target?.Copies.Any(c => SamePath(c.Path, agent.Path) && !c.HasLocalChanges) == true };
    }

    private static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The files that differ between two versions of a skill, <c>SKILL.md</c> first with its unified diff, then the rest by path.</summary>
    /// <remarks>Files are compared by the hash the registry sends with each, which stays the stored file's for a file left out as binary.</remarks>
    internal static IReadOnlyList<FileDiff> CompareSkill(IReadOnlyList<RegistrySkillFile> older, IReadOnlyList<RegistrySkillFile> newer)
    {
        var before = older.ToDictionary(f => f.RelativePath, StringComparer.Ordinal);
        var after = newer.ToDictionary(f => f.RelativePath, StringComparer.Ordinal);
        var diffs = new List<FileDiff>();
        foreach (var path in before.Keys.Union(after.Keys).OrderBy(p => p == SkillManifest ? 0 : 1).ThenBy(p => p, StringComparer.Ordinal))
        {
            before.TryGetValue(path, out var a);
            after.TryGetValue(path, out var b);
            if (a is not null && b is not null && string.Equals(a.Sha256, b.Sha256, StringComparison.OrdinalIgnoreCase))
                continue;

            var change = a is null ? "added" : b is null ? "removed" : "changed";
            var lines = path == SkillManifest && a?.Binary != true && b?.Binary != true
                ? LineDiff.Unified(Text(a?.Content), Text(b?.Content))
                : null;
            diffs.Add(new FileDiff(path, change, lines));
        }

        return diffs;
    }

    /// <summary>How two versions of an agent's file differ: none, or the one file with its unified diff and, when it moved, where it was.</summary>
    internal static IReadOnlyList<FileDiff> CompareAgent(RemoteAgentContent older, RemoteAgentContent newer)
    {
        var moved = older.Path != newer.Path ? older.Path : null;
        if (moved is null && older.ContentHash == newer.ContentHash)
            return [];
        return [new FileDiff(newer.Path, "changed", LineDiff.Unified(Text(older.Content), Text(newer.Content)), moved)];
    }

    private static string Text(byte[]? content) => content is null ? "" : Encoding.UTF8.GetString(content);

    // The live item's current and first version, from the lookup that found it.
    private static (int Current, int First) Range(HistoryFind find) =>
        find.SkillFind?.Target is { } skill ? (skill.Skill.Version, skill.Skill.FirstVersion)
        : find.AgentFind?.Target is { } agent ? (agent.Agent.Version, agent.Agent.FirstVersion)
        : (0, 0);

    private async Task<HistoryFind> FindAsync(HistoryRequest request, string needs, bool includeDeleted, CancellationToken cancellationToken)
    {
        // Checked first, so an old registry is named as such instead of failing on a missing route.
        Uri? registry = null;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException)
        {
            // The lookup below reports it.
        }

        if (registry is not null)
        {
            var check = await _capabilities.RequireAsync(registry, cancellationToken, needs);
            if (check.Missing == needs)
                return new HistoryFind(null, null, null, TooOld: true, registry);
        }

        if (request.Kind == HistoryKind.Skill)
        {
            var found = await _skills.FindAsync(new SkillTargetRequest(request.Name, request.Registry, request.ProjectStart, needs, request.Id), cancellationToken);
            if (found.Target is { } target)
            {
                return new HistoryFind(
                    new HistoryTarget(target.Registry, target.AccessToken, HistoryKind.Skill, target.Skill.Name, target.Skill.ProjectId, target.Skill.ProjectName),
                    found, null, false, found.Registry);
            }

            // A deleted item is found by its name alone: the registry keeps its name, and no route reads it by id.
            return includeDeleted && request.Id is null && found.Failure == SkillPullRunFailure.SkillNotFound && found.Registry is { } at
                ? new HistoryFind(await DeletedAsync(at, request, cancellationToken), found, null, false, at)
                : new HistoryFind(null, found, null, false, found.Registry);
        }

        var agentFound = await _agents.FindAsync(new AgentTargetRequest(request.Name, request.Registry, request.ProjectStart, request.ProjectOnly, needs, request.Id), cancellationToken);
        if (agentFound.Target is { } agent)
        {
            return new HistoryFind(
                new HistoryTarget(agent.Registry, agent.AccessToken, HistoryKind.Agent, agent.Agent.Name, agent.Agent.ProjectId, agent.Agent.ProjectName),
                null, agentFound, false, agentFound.Registry);
        }

        return includeDeleted && request.Id is null && agentFound.Failure == AgentPullRunFailure.AgentNotFound && agentFound.Registry is { } agentRegistry
            ? new HistoryFind(await DeletedAsync(agentRegistry, request, cancellationToken), null, agentFound, false, agentRegistry)
            : new HistoryFind(null, null, agentFound, false, agentFound.Registry);
    }

    // A name deleted from the registry and not taken since, from its list of removed names: the global skill or personal agent
    // of that name, otherwise (given a folder) the only project one deleted under it; null when there is none or several.
    private async Task<HistoryTarget?> DeletedAsync(Uri registry, HistoryRequest request, CancellationToken cancellationToken)
    {
        if ((await _tokens.GetSessionAsync(registry, cancellationToken)).Session is not { } session)
            return null;

        IEnumerable<Guid?> deleted = request.Kind == HistoryKind.Skill
            ? ((await _registry.ListSkillsAsync(registry, session.AccessToken, cancellationToken)).Removed ?? [])
                .Where(r => r.Name == request.Name && r.RenamedTo is null && !r.Replaced).Select(r => r.ProjectId)
            : (await _agentApi.ListAgentsAsync(registry, session.AccessToken, cancellationToken)).Removed
                .Where(r => r.Name == request.Name && r.RenamedTo is null && !r.Replaced).Select(r => r.ProjectId);
        var scopes = deleted.ToList();
        if (!request.ProjectOnly && scopes.Contains(null))
            return new HistoryTarget(registry, session.AccessToken, request.Kind, request.Name, null, null);
        var projects = request.ProjectStart is null ? [] : scopes.Where(p => p is not null).Distinct().ToList();
        return projects.Count == 1 ? new HistoryTarget(registry, session.AccessToken, request.Kind, request.Name, projects[0], null) : null;
    }
}
