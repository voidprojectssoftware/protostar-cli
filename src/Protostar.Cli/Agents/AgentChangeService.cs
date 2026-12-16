using Protostar.Cli.Auth;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Agents;

/// <summary>Production <see cref="IAgentChangeService"/>.</summary>
internal sealed class AgentChangeService : IAgentChangeService
{
    private readonly IAccessTokenProvider _tokens;
    private readonly IAgentApi _api;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IAgentLedger _ledger;
    private readonly IProjectFactsResolver _facts;
    private readonly IProjectApi _projects;
    private readonly IMachineIdentity _machine;
    private readonly ISyncStateAnswers _answers;

    public AgentChangeService(
        IAccessTokenProvider tokens, IAgentApi api, IRegistryCapabilities capabilities, IAgentLedger ledger, IProjectFactsResolver facts,
        IProjectApi projects, IMachineIdentity machine, ISyncStateAnswers answers)
    {
        _answers = answers;
        _tokens = tokens;
        _api = api;
        _capabilities = capabilities;
        _ledger = ledger;
        _facts = facts;
        _projects = projects;
        _machine = machine;
    }

    /// <inheritdoc />
    public async Task<AgentTargetResult> FindAsync(AgentTargetRequest request, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException ex)
        {
            return AgentTargetResult.Fail(AgentPullRunFailure.InvalidRegistry, ex.Message);
        }

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
        {
            var failure = lookup.State switch
            {
                SessionState.None => AgentPullRunFailure.NotLoggedIn,
                SessionState.RegistryUnreachable => AgentPullRunFailure.RegistryUnreachable,
                _ => AgentPullRunFailure.SessionExpired,
            };
            return AgentTargetResult.Fail(failure, lookup.Problem, registry);
        }

        if (request.Changes && lookup.ReadOnly)
            return AgentTargetResult.Fail(AgentPullRunFailure.ReadOnlyToken, null, registry);

        // Rename and delete are part of the `agents` capability; a project agent needs the registry's projects too, and show and edit read the content.
        var needs = new List<string> { RegistryCapability.Agents };
        if (request.ProjectStart is not null)
            needs.Add(RegistryCapability.Projects);
        if (request.Needs is { } more)
            needs.Add(more);
        if (request.Id is not null)
            needs.Add(RegistryCapability.AgentIds);
        var check = await _capabilities.RequireAsync(registry, cancellationToken, [.. needs]);
        if (!check.Ok)
        {
            var failure = check.Failure == RegistryCheckFailure.Unreachable ? AgentPullRunFailure.RegistryUnreachable
                : check.Missing is not null ? AgentPullRunFailure.RegistryTooOld
                : AgentPullRunFailure.Incompatible;
            return AgentTargetResult.Fail(failure, check.Detail, registry);
        }

        var lookUp = request.Id is null && check.Supports(RegistryCapability.NameLookup) == CapabilitySupport.Listed;
        RegistryAgentList? list = null;
        if (!lookUp)
        {
            list = await _api.ListAgentsAsync(registry, session.AccessToken, cancellationToken);
            if (list.Agents is null)
                return AgentTargetResult.Fail(AgentPullRunFailure.ListFailed, list.Error, registry);
        }

        Guid? hereProject = null;
        string? hereProblem = null;
        ProjectFacts? hereFacts = null;
        if (request.ProjectStart is { } start)
        {
            hereFacts = _facts.Resolve(Path.GetFullPath(start));
            var resolved = await _projects.ResolveProjectAsync(registry, session.AccessToken, _machine.Get().Id, hereFacts, cancellationToken);
            if (resolved.Ok)
                hereProject = resolved.Value!.ProjectId;
            else
                hereProblem = resolved.Error;
        }

        // With name-lookup (registry#181) the registry decides what the name means, by the same rule as here. Asking it for no
        // scope would mean every scope, so --project in a folder whose project is unknown is answered from the list, as before.
        if (lookUp && (!request.ProjectOnly || hereProject is not null))
            return await LookUpAsync(request, registry, session.AccessToken, hereProject, hereFacts, hereProblem, cancellationToken);
        list ??= await _api.ListAgentsAsync(registry, session.AccessToken, cancellationToken);
        if (list.Agents is not { } agents)
            return AgentTargetResult.Fail(AgentPullRunFailure.ListFailed, list.Error, registry);

        if (request.Id is { } wanted)
        {
            if (agents.FirstOrDefault(a => a.Id == wanted) is not { } byId)
                return AgentTargetResult.Fail(AgentPullRunFailure.AgentNotFound,
                    $"There is no agent with id {wanted} in {registry.GetLeftPart(UriPartial.Authority)}. Run `protostar agents list --json` to see their ids.", registry);

            // Only a project agent of this folder's project gets its facts, which an edit's push needs; elsewhere an edit is refused.
            return new AgentTargetResult(AgentPullRunFailure.None, null, registry,
                new AgentTarget(registry, session.AccessToken, byId, await CopiesOfAsync(registry, session.AccessToken, byId, Listed(agents), cancellationToken),
                    byId.ProjectId is { } owner && owner == hereProject ? hereFacts : null));
        }

        var named = agents.Where(a => string.Equals(a.Name, request.Name, StringComparison.Ordinal)).ToList();
        var project = hereProject is { } id ? named.FirstOrDefault(a => a.ProjectId == id) : null;
        var personal = request.ProjectOnly ? null : named.FirstOrDefault(a => a.ProjectId is null);
        if (project is not null && personal is not null)
            return AgentTargetResult.Fail(AgentPullRunFailure.Ambiguous, Ambiguous(request.Name, project), registry);
        if ((project ?? personal) is not { } agent)
        {
            return AgentTargetResult.Fail(AgentPullRunFailure.AgentNotFound,
                NotFound(request, registry, named.Where(a => a.ProjectId != hereProject || a.ProjectId is null).Select(a => (a.ProjectId, a.ProjectName)).ToList(), hereProblem),
                registry);
        }

        return new AgentTargetResult(AgentPullRunFailure.None, null, registry,
            new AgentTarget(registry, session.AccessToken, agent, await CopiesOfAsync(registry, session.AccessToken, agent, Listed(agents), cancellationToken),
                agent.ProjectId is null ? null : hereFacts));
    }

    private static Func<Task<IReadOnlyList<RegistryAgent>?>> Listed(IReadOnlyList<RegistryAgent> agents) =>
        () => Task.FromResult<IReadOnlyList<RegistryAgent>?>(agents);

    // The registry's answer for the name, in the scopes the request names: the personal agent unless --project, and this folder's
    // project's agent when it is known. The agents list is read only when a ledger record may follow a moved agent.
    private async Task<AgentTargetResult> LookUpAsync(
        AgentTargetRequest request, Uri registry, string accessToken, Guid? hereProject, ProjectFacts? hereFacts, string? hereProblem,
        CancellationToken cancellationToken)
    {
        var found = await _api.LookupAgentAsync(registry, accessToken, request.Name, personal: !request.ProjectOnly, hereProject, cancellationToken);
        switch (found.Outcome)
        {
            case NameLookupOutcome.Ambiguous:
                return AgentTargetResult.Fail(AgentPullRunFailure.Ambiguous, NameCandidates.Ambiguous(
                    "agent", "personal agent", request.Name, found.Candidates,
                    "Pick one with --id <id>, pass --personal-only for the personal agent, or --project <DIR> for a project's."), registry);
            case NameLookupOutcome.NotFound:
                return AgentTargetResult.Fail(AgentPullRunFailure.AgentNotFound,
                    NotFound(request, registry, found.Candidates.Select(c => (c.ProjectId, c.Project)).ToList(), hereProblem), registry);
            case NameLookupOutcome.Failed:
                return AgentTargetResult.Fail(AgentPullRunFailure.ListFailed, found.Error, registry);
        }

        var agent = found.Item!;
        IReadOnlyList<RegistryAgent>? agents = null;
        async Task<IReadOnlyList<RegistryAgent>?> ListAsync() =>
            agents ??= (await _api.ListAgentsAsync(registry, accessToken, cancellationToken)).Agents;
        return new AgentTargetResult(AgentPullRunFailure.None, null, registry,
            new AgentTarget(registry, accessToken, agent, await CopiesOfAsync(registry, accessToken, agent, ListAsync, cancellationToken),
                agent.ProjectId is null ? null : hereFacts));
    }

    /// <inheritdoc />
    public async Task<AgentDeleteResult> DeleteAsync(AgentTarget target, CancellationToken cancellationToken)
    {
        var deleted = await _api.DeleteAgentAsync(target.Registry, target.AccessToken, target.Agent.Route, target.Agent.RouteProjectId, cancellationToken);
        return new AgentDeleteResult(target, deleted.Error);
    }

    /// <inheritdoc />
    public IReadOnlyList<(string Path, string? Error)> RemoveCopies(Uri registry, IReadOnlyList<LocalAgentCopy> copies)
    {
        var removed = new List<(string, string?)>();
        foreach (var copy in copies)
        {
            try
            {
                File.SetAttributes(copy.Path, File.GetAttributes(copy.Path) & ~FileAttributes.ReadOnly);
                File.Delete(copy.Path);
                _ledger.Forget(registry, copy.Path);
                removed.Add((copy.Path, null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                removed.Add((copy.Path, ex.Message));
            }
        }

        return removed;
    }

    /// <inheritdoc />
    public async Task<AgentRenameResult> RenameAsync(AgentTarget target, string newName, CancellationToken cancellationToken)
    {
        var agent = target.Agent;
        var named = target.Copies.Where(c => c.HasLocalChanges && Says(c.Path, newName)).ToList();
        var edited = target.Copies.Where(c => c.HasLocalChanges).Except(named).ToList();
        if (edited.Count > 0)
            return new AgentRenameResult(target, null, null, edited, []);

        // The version each copy is recorded at afterwards: the one it synced, unless the registry set the stored file's name line
        // (rename-rewrites-name, registry#181), which moves a copy of the version that was current to the version that says the new name.
        Func<LocalAgentCopy, int> versionAfter = copy => copy.Recorded.Version;
        var check = await _capabilities.RequireAsync(target.Registry, cancellationToken);
        if (check.Supports(RegistryCapability.RenameRewritesName) == CapabilitySupport.Listed)
        {
            var rewritten = await _api.RenameAgentSettingNameAsync(
                target.Registry, target.AccessToken, agent.Route, agent.RouteProjectId, newName, cancellationToken, _machine.Get().Id);
            if (!rewritten.Ok)
            {
                return new AgentRenameResult(target, null, rewritten.Stale
                    ? "a push of this agent reached the registry while it was being renamed, so nothing changed. Run the rename again."
                    : rewritten.Error, [], []);
            }
            newName = rewritten.Name!;
            if (rewritten.Version is { } now)
                versionAfter = copy => copy.Recorded.Version == agent.Version ? now : copy.Recorded.Version;
        }
        else
        {
            var renamed = await _api.RenameAgentAsync(target.Registry, target.AccessToken, agent.Route, agent.RouteProjectId, newName, cancellationToken);
            if (!renamed.Ok)
                return new AgentRenameResult(target, null, renamed.Error, [], []);
            newName = renamed.Value!;
        }

        if (newName == agent.Name)
            return new AgentRenameResult(target, newName, null, [], []);

        return new AgentRenameResult(target, newName, null, [],
            target.Copies.Select(c => named.Contains(c)
                ? AdoptCopy(target.Registry, c, newName, versionAfter(c))
                : RenameCopy(target.Registry, c, newName, versionAfter(c))).ToList());
    }

    // Whether the copy's name line already says newName: the file was renamed by editing it, which this rename carries out.
    private static bool Says(string path, string newName)
    {
        try
        {
            return AgentInstaller.NameOf(File.ReadAllBytes(path)) == newName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // A copy whose name line already says the new name (cli#143) is recorded under it at the version it synced, so the file
    // is not touched. Unedited apart from that line, its own bytes are the record, so it is up to date. With other edits the
    // record keeps the synced content's hash, so those edits stay local changes that the next push (or the hook) sends on
    // that same base, where the stale check applies as to any edit.
    private LocalAgentRename AdoptCopy(Uri registry, LocalAgentCopy copy, string newName, int version)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(copy.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LocalAgentRename(copy.Path, false, $"it could not be read again ({ex.Message}); `protostar agents pull` sorts it out");
        }

        var unedited = AgentPushService.OnlyNameChanged(bytes, copy.Recorded);
        var (path, stayed) = MoveFile(registry, copy.Path, copy.Recorded.Name, newName);
        _ledger.Record(registry, path, new AgentLedgerEntry(
            unedited ? AgentPushService.Hash(bytes) : copy.Recorded.ContentHash, version, newName, copy.Recorded.ProjectId));
        return new LocalAgentRename(copy.Path, true, null, AlreadyNamed: true, Edited: !unedited, Moved(copy.Path, path), stayed);
    }

    // Sets an unedited copy's name line and records it under the new name, still at the version it synced. A copy that
    // cannot be rewritten keeps its old record, so the next pull here follows the rename as it would on any other machine.
    private LocalAgentRename RenameCopy(Uri registry, LocalAgentCopy copy, string newName, int version)
    {
        byte[] bytes;
        try
        {
            var current = File.ReadAllBytes(copy.Path);
            bytes = AgentInstaller.Named(current, newName);
            if (bytes.AsSpan().SequenceEqual(current))
                return new LocalAgentRename(copy.Path, false, "its front matter has no `name:` line protostar can rewrite; set it by hand");
            AgentInstaller.Write(copy.Path, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LocalAgentRename(copy.Path, false, $"its `name:` line could not be updated ({ex.Message}); `protostar agents pull` renames it to match");
        }

        var (path, stayed) = MoveFile(registry, copy.Path, copy.Recorded.Name, newName);
        _ledger.Record(registry, path, copy.Recorded with { Name = newName, ContentHash = AgentPushService.Hash(bytes), Version = version });
        return new LocalAgentRename(copy.Path, true, null, MovedTo: Moved(copy.Path, path), StayedBecause: stayed);
    }

    private static string? Moved(string from, string to) => from == to ? null : to;

    // A file named after the old name (`reviewer.md`) moves to the new one beside it, so its name and file agree (cli#258).
    // It stays, saying why, when something is already at the new path or git tracks it (moving would leave a delete and an
    // add to commit, which is the user's call: `git mv`). A file named otherwise was named by the user and stays silently.
    // The old path's ledger record is forgotten here; the caller records the new one.
    internal (string Path, string? StayedBecause) MoveFile(Uri registry, string path, string oldName, string newName)
    {
        if (!string.Equals(Path.GetFileName(path), $"{oldName}.md", StringComparison.Ordinal))
            return (path, null);
        if (!SkillInstaller.IsSafeDirectoryName(newName))
            return (path, $"'{newName}.md' cannot be a file name here");

        var destination = Path.Combine(Path.GetDirectoryName(path)!, $"{newName}.md");
        try
        {
            if (Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!)
                .Any(e => string.Equals(Path.GetFileName(e), $"{newName}.md", StringComparison.OrdinalIgnoreCase)))
                return (path, $"{newName}.md is already beside it");
            if (ProjectFactsResolver.Tracked(path))
                return (path, $"git tracks it. `git mv` renames it with its history");
            File.Move(path, destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (path, $"it could not be moved ({ex.Message})");
        }

        _ledger.Forget(registry, path);
        return (destination, null);
    }

    // The files the ledger records as synced with exactly this registry agent (name and project) that still exist,
    // including those recorded under the project a link moved the agent out of, once their record follows it. A registry
    // that lists sync-state says where such a copy's agent went, asked once for all of them (registry#132); for an older
    // one, or a copy it was not asked about, the CLI's rule decides (MovedAgentLedger.FollowAsync), which needs the whole
    // list, asked for only when a record names another project than the agent's. When it cannot be read, the record stays.
    private async Task<List<LocalAgentCopy>> CopiesOfAsync(
        Uri registry, string accessToken, RegistryAgent agent, Func<Task<IReadOnlyList<RegistryAgent>?>> agents, CancellationToken cancellationToken)
    {
        var entries = _ledger.Entries(registry).OrderBy(e => e.Key, StringComparer.Ordinal)
            .Where(e => string.Equals(e.Value.Name, agent.Name, StringComparison.Ordinal) && e.Value.ContentHash.Length > 0 && File.Exists(e.Key))
            .ToList();
        bool Elsewhere(AgentLedgerEntry entry) => entry.ProjectId is { } from && agent.ProjectId is { } to && from != to;
        var book = entries.Any(e => Elsewhere(e.Value))
            ? await _answers.AskAsync(registry, accessToken, entries.Where(e => Elsewhere(e.Value)).Select(e => MoveQuestion(e.Key, e.Value)).OfType<SyncStateQuestion>(), cancellationToken)
            : null;

        var copies = new List<LocalAgentCopy>();
        foreach (var (path, entry) in entries)
        {
            AgentLedgerEntry? recorded = entry;
            if (Elsewhere(entry))
            {
                if (book?.Of(MoveQuestion(path, entry)) is { } answer)
                    recorded = FollowMove(registry, path, entry, answer, agent);
                else if (await agents() is { } all)
                    recorded = await MovedAgentLedger.FollowAsync(_api, _ledger, registry, accessToken, path, entry, agent, all, cancellationToken);
            }

            if (recorded!.ProjectId != agent.ProjectId)
                continue;

            try
            {
                copies.Add(new LocalAgentCopy(path, recorded, AgentPushService.Hash(File.ReadAllBytes(path)) != recorded.ContentHash));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable: it cannot be shown to be free of local work.
                copies.Add(new LocalAgentCopy(path, recorded, true));
            }
        }

        return copies;
    }

    // A copy whose record names another project than the agent's, asked about as its record says it synced; null for a
    // copy that cannot be read, which the CLI's rule settles.
    private static SyncStateQuestion? MoveQuestion(string path, AgentLedgerEntry entry)
    {
        try
        {
            return AgentSyncQuestions.For(entry.Name, entry.ProjectId, entry.Version, AgentPushService.Hash(File.ReadAllBytes(path)), inProject: false, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The record pointed at the agent's project and saved, when the registry says a link moved the item the copy synced
    // from to exactly that agent; otherwise the record unchanged, as the pull follows a move (AgentPullService.FollowMove).
    private AgentLedgerEntry FollowMove(Uri registry, string path, AgentLedgerEntry recorded, SyncStateAnswer answer, RegistryAgent agent)
    {
        if (answer is not { State: RegistrySyncState.MovedToProject, Current: { } moved } || moved.ProjectId != agent.ProjectId ||
            !string.Equals(moved.Name, agent.Name, StringComparison.Ordinal))
        {
            return recorded;
        }

        var followed = recorded with { ProjectId = moved.ProjectId };
        _ledger.Record(registry, path, followed);
        return followed;
    }

    private static string Ambiguous(string name, RegistryAgent project) =>
        $"'{name}' is both a personal agent and an agent of project {project.ProjectName ?? project.ProjectId.ToString()}. " +
        "Pass --personal-only for the personal one, or --project <DIR> for the project's.";

    private static string NotFound(AgentTargetRequest request, Uri registry, IReadOnlyList<(Guid? ProjectId, string? ProjectName)> named, string? hereProblem)
    {
        var authority = registry.GetLeftPart(UriPartial.Authority);
        var message = request.ProjectStart is null ? $"There is no personal agent named '{request.Name}' in {authority}."
            : request.ProjectOnly ? $"There is no agent named '{request.Name}' in this folder's project in {authority}."
            : $"There is no agent named '{request.Name}' among your personal agents or this folder's project agents in {authority}.";
        if (request.ProjectOnly && named.Any(a => a.ProjectId is null))
            message += " There is a personal agent of that name: pass --personal-only instead of --project.";
        var elsewhere = named.Where(a => a.ProjectId is not null).Select(a => a.ProjectName ?? a.ProjectId.ToString()).ToList();
        if (elsewhere.Count > 0)
            message += $" It is an agent of project {string.Join(", ", elsewhere)}: run this from a checkout of that project, or pass --project <DIR>.";
        if (hereProblem is not null)
            message += $" (Could not tell which project this folder is in: {hereProblem})";
        return message + " Run `protostar agents list` to see what is there.";
    }
}
