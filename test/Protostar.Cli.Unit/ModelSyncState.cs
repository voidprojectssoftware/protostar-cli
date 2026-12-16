using System.Collections.Concurrent;
using Protostar.Cli.Agents;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Unit;

/// <summary>A registry's <c>POST /v1/sync-state</c> in memory, answered by the registry's own rule over a fake registry's lists.</summary>
/// <remarks>
/// <para>
/// The CLI keeps no sync-state rules of its own (registry ADR 0007), so a test that drives a push or pull needs a registry that
/// answers them. This is a port of the registry's <c>SyncState.Decide</c> (registry <c>Common/Versioning/SyncState.cs</c>), with
/// its facts gathered from the fakes' skill and agent lists: the live item of the copy's name in its scope, the tombstone of
/// that name there, the items of the name in other projects, and whether the folder's project has its own.
/// </para>
/// <para>
/// The registry tells an unedited copy by the content hash of each stored version. The fakes keep only some of those, so a
/// version "holds" a copy's hash when the fake says so (<see cref="VersionHash"/>), when it is the current version's, or when
/// this machine's ledger records a copy synced at that version whose files still hash to what was recorded and to the asked
/// hash: what the registry would find, since that copy is that version unedited.
/// </para>
/// </remarks>
internal sealed class ModelSyncState : ISyncStateAnswers
{
    private readonly Func<RegistrySkillList?> _skills;
    private readonly Func<RegistryAgentList?> _agents;
    private readonly ISkillLedger? _skillLedger;
    private readonly IAgentLedger? _agentLedger;
    private readonly ConcurrentDictionary<SyncStateQuestion, SyncStateAnswer> _known = new();

    public ModelSyncState(
        Func<RegistrySkillList?>? skills = null, Func<RegistryAgentList?>? agents = null, ISkillLedger? skillLedger = null, IAgentLedger? agentLedger = null)
    {
        _skills = skills ?? (() => null);
        _agents = agents ?? (() => null);
        _skillLedger = skillLedger;
        _agentLedger = agentLedger;
    }

    /// <summary>A model over both fakes, for a run that asks about skills and agents together.</summary>
    public static ModelSyncState Of(
        SkillPushServiceTests.FakeRegistryApi skills, FakeAgentApi agents, ISkillLedger? skillLedger = null, IAgentLedger? agentLedger = null)
    {
        var skillModel = Of(skills, skillLedger);
        var agentModel = Of(agents, agentLedger);
        return new(() => new RegistrySkillList(skills.Skills.ToList(), null, skills.Removed.ToList()), agents.UncountedList, skillLedger, agentLedger)
        {
            VersionHash = (kind, name, project, version) => kind == SyncItemKind.Skill
                ? skillModel.VersionHash!(kind, name, project, version)
                : agentModel.VersionHash!(kind, name, project, version),
        };
    }

    /// <summary>A model over <paramref name="api"/>'s skills, as its list holds them now.</summary>
    public static ModelSyncState Of(SkillPushServiceTests.FakeRegistryApi api, ISkillLedger? ledger = null) =>
        new(() => new RegistrySkillList(api.Skills.ToList(), null, api.Removed.ToList()), skillLedger: ledger)
        {
            VersionHash = (kind, name, project, version) =>
                kind == SyncItemKind.Skill && api.History.TryGetValue($"{SkillPushServiceTests.FakeRegistryApi.Key(name, project)}@{version}", out var earlier)
                    ? [earlier.ContentHash]
                    : [],
        };

    /// <summary>A model over <paramref name="api"/>'s agents, every version of which it knows.</summary>
    public static ModelSyncState Of(FakeAgentApi api, IAgentLedger? ledger = null) =>
        new(agents: api.UncountedList, agentLedger: ledger)
        {
            VersionHash = (kind, name, project, version) => kind == SyncItemKind.Agent ? api.VersionHashes(name, project, version) : [],
        };

    /// <summary>The content hashes the registry stores for a version of an item: <c>(kind, name, project, version)</c>.</summary>
    public Func<SyncItemKind, string, Guid?, int, IReadOnlyList<string>>? VersionHash { get; init; }

    /// <summary>Every request, in order: the copies it asked about.</summary>
    public List<IReadOnlyList<SyncStateQuestion>> Requests { get; } = [];

    /// <summary>When true, the registry does not answer (as a 500 would).</summary>
    public bool Fail { get; set; }

    /// <summary>The request, counted from 1, from which the registry stops answering; <c>null</c> for never.</summary>
    public int? FailFrom { get; set; }

    public Task<SyncStateAsked> AskAsync(Uri registry, string accessToken, IEnumerable<SyncStateQuestion> questions, CancellationToken cancellationToken)
    {
        var asked = questions.Distinct().ToList();
        if (asked.Count > 0)
            Requests.Add(asked);
        if (Fail || (FailFrom is { } from && Requests.Count >= from))
            return Task.FromResult(SyncStateAsked.Failed("The registry answered 500 Internal Server Error."));

        var skills = asked.Any(q => q.Kind == SyncItemKind.Skill) ? _skills() : null;
        var agents = asked.Any(q => q.Kind == SyncItemKind.Agent) ? _agents() : null;
        foreach (var question in asked)
            _known[question] = Decide(registry, question, skills, agents);
        return Task.FromResult(SyncStateAsked.Answered(new SyncStateBook(_known)));
    }

    public void Learned(Uri registry, SyncStateQuestion question, SyncStateAnswer answer) => _known[question] = answer;

    // The facts the registry gathers for one copy, then its rule.
    private SyncStateAnswer Decide(Uri registry, SyncStateQuestion q, RegistrySkillList? skills, RegistryAgentList? agents)
    {
        List<Line> lines;
        Removal? removal;
        if (q.Kind == SyncItemKind.Skill)
        {
            lines = [.. (skills?.Skills ?? []).Select(s => new Line(s.Name, s.ProjectId, s.ProjectName, s.FirstVersion, s.Version, s.ContentHash))];
            removal = (skills?.Removed ?? []).FirstOrDefault(r => r.ProjectId == q.ProjectId && r.Name == q.Name) is { } r
                ? new Removal(r.LastVersion, r.RenamedTo, r.Versions.ToDictionary(v => v.Version, v => v.ContentHash))
                : null;
        }
        else
        {
            lines = [.. (agents?.Agents ?? []).Select(a => new Line(a.Name, a.ProjectId, a.ProjectName, a.FirstVersion, a.Version, a.ContentHash))];
            removal = (agents?.Removed ?? []).FirstOrDefault(r => r.ProjectId == q.ProjectId && r.Name == q.Name) is { } r
                ? new Removal(r.LastVersion, r.RenamedTo, r.Versions.ToDictionary(v => v.Version, v => v.ContentHash))
                : null;
        }

        var live = lines.FirstOrDefault(l => l.ProjectId == q.ProjectId && l.Name == q.Name);
        var elsewhere = lines.Where(l => l.ProjectId != q.ProjectId && l.Name == q.Name).ToList();
        var folderHasOwn = q.FolderProjectId is { } folder && lines.Any(l => l.ProjectId == folder && string.Equals(l.Name, q.Name, StringComparison.OrdinalIgnoreCase));
        bool Holds(Line line, int version, string hash) => HoldsVersion(registry, q.Kind, line, version, hash);

        var answer = Relation(q, live, removal, elsewhere, Holds);
        return q.FolderProjectId is { } asked && asked != q.ProjectId && q.ProjectId is not null &&
               !(answer.State == RegistrySyncState.MovedToProject && answer.Current?.ProjectId == asked)
            ? answer with { LeftBehind = FateOf(answer, folderHasOwn) }
            : answer;
    }

    private static SyncStateAnswer Relation(SyncStateQuestion q, Line? live, Removal? removal, List<Line> elsewhere, Func<Line, int, string, bool> holds)
    {
        var synced = q.BaseVersion >= 1 ? q.BaseVersion : (int?)null;
        if (live is not null)
        {
            if (Same(q.ContentHash, live.Hash))
                return new SyncStateAnswer(RegistrySyncState.UpToDate, synced is { } at ? !holds(live, at, q.ContentHash) : null, live.Current);
            if (synced is not { } version)
                return new SyncStateAnswer(RegistrySyncState.Edited, null, live.Current);
            if (version < live.First)
                return new SyncStateAnswer(RegistrySyncState.Replaced, null, live.Current, LastVersion: live.First - 1);
            if (version > live.Version)
                return new SyncStateAnswer(RegistrySyncState.Edited, null, live.Current);

            return holds(live, version, q.ContentHash)
                ? new SyncStateAnswer(version < live.Version ? RegistrySyncState.UpdateAvailable : RegistrySyncState.UpToDate, false, live.Current)
                : new SyncStateAnswer(version < live.Version ? RegistrySyncState.Stale : RegistrySyncState.Edited, true, live.Current);
        }

        if (removal is not null)
        {
            if (synced is { } version && version <= removal.LastVersion)
            {
                bool? edited = removal.Hashes.TryGetValue(version, out var hash) ? !Same(hash, q.ContentHash) : null;
                return new SyncStateAnswer(RegistrySyncState.Removed, edited, LastVersion: removal.LastVersion, RenamedTo: removal.RenamedTo);
            }

            if (synced is null && removal.Hashes.Where(v => v.Key >= 1 && v.Key <= removal.LastVersion && Same(v.Value, q.ContentHash)).Select(v => (int?)v.Key).Max() is { } of)
                return new SyncStateAnswer(RegistrySyncState.CopyOfRemoved, false, LastVersion: removal.LastVersion, RenamedTo: removal.RenamedTo, CopyOfVersion: of);
        }

        if (synced is { } based && q.ProjectId is not null)
        {
            var covering = elsewhere.Where(l => l.ProjectId is not null && based >= l.First && based <= l.Version).ToList();
            var proven = covering.Where(l => holds(l, based, q.ContentHash)).ToList();
            var moved = proven.Count == 1 ? (proven[0], false) : proven.Count == 0 && covering.Count == 1 ? (covering[0], true) : default((Line Line, bool Edited)?);
            if (moved is { } to)
                return new SyncStateAnswer(RegistrySyncState.MovedToProject, to.Edited, to.Line.Current, new SyncStateProject(to.Line.ProjectId!.Value, to.Line.ProjectName));
        }

        return new SyncStateAnswer(RegistrySyncState.NotInRegistry, null);
    }

    // The registry's left-behind order: a removal first, then still linked, then the folder's own item, then an edit.
    private static LeftBehindFate FateOf(SyncStateAnswer answer, bool folderHasOwn)
    {
        if (answer.State is RegistrySyncState.Removed or RegistrySyncState.Replaced)
            return LeftBehindFate.Removed;
        if (answer.Current is not null && answer.Edited == false && !folderHasOwn)
            return LeftBehindFate.StillLinked;
        if (folderHasOwn)
            return LeftBehindFate.FolderHasOwn;
        return answer.Edited == true || (answer.Current is not null && answer.Edited is null) ? LeftBehindFate.ChangedHere : LeftBehindFate.GoneFromProject;
    }

    private bool HoldsVersion(Uri registry, SyncItemKind kind, Line line, int version, string hash)
    {
        if (version == line.Version && Same(line.Hash, hash))
            return true;
        if (VersionHash?.Invoke(kind, line.Name, line.ProjectId, version).Any(h => Same(h, hash)) == true)
            return true;
        if (kind == SyncItemKind.Agent)
            return _agentLedger?.Entries(registry).Any(e => Of(line, e.Value.Name, e.Value.ProjectId, e.Value.Version, version) && Same(e.Value.ContentHash, hash)) == true;

        return _skillLedger?.Entries(registry).Any(e => Of(line, e.Value.Name, e.Value.ProjectId, e.Value.Version, version) && UneditedAs(e.Key, e.Value.ContentHash, hash)) == true;
    }

    // A record of a copy synced at `version` of the item `line` is.
    private static bool Of(Line line, string? name, Guid? projectId, int? recorded, int version) =>
        recorded == version && projectId == line.ProjectId && (name is null || name == line.Name);

    // A skill copy whose files still hash to what its record says it synced, and to the asked registry hash.
    private static bool UneditedAs(string path, string recorded, string registryHash)
    {
        try
        {
            if (!Directory.Exists(path))
                return false;
            var files = SkillFileReader.Read(path);
            return SkillFileReader.Hash(files) == recorded && Same(SkillFileReader.RegistryHash(files), registryHash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private sealed record Line(string Name, Guid? ProjectId, string? ProjectName, int First, int Version, string Hash)
    {
        public SyncStateCurrent Current => new(Name, ProjectId, Version, Hash, First);
    }

    private sealed record Removal(int LastVersion, string? RenamedTo, IReadOnlyDictionary<int, string> Hashes);
}
