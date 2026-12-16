using System.Text;
using System.Text.RegularExpressions;
using Protostar.Cli.Auth;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Skills;

/// <summary>Production <see cref="ISkillChangeService"/>.</summary>
internal sealed partial class SkillChangeService : ISkillChangeService
{
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryApi _registry;
    private readonly IRegistryCapabilities _capabilities;
    private readonly ISkillLedger _ledger;
    private readonly IProjectFactsResolver _facts;
    private readonly IProjectApi _projects;
    private readonly IMachineIdentity _machine;
    private readonly IMachineRegistration _registration;
    private readonly ISyncStateAnswers _answers;

    public SkillChangeService(
        IAccessTokenProvider tokens, IRegistryApi registry, IRegistryCapabilities capabilities, ISkillLedger ledger, IProjectFactsResolver facts,
        IProjectApi projects, IMachineIdentity machine, IMachineRegistration registration, ISyncStateAnswers answers)
    {
        _answers = answers;
        _registration = registration;
        _tokens = tokens;
        _registry = registry;
        _capabilities = capabilities;
        _ledger = ledger;
        _facts = facts;
        _projects = projects;
        _machine = machine;
    }

    /// <inheritdoc />
    public async Task<SkillTargetResult> FindAsync(SkillTargetRequest request, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException ex)
        {
            return SkillTargetResult.Fail(SkillPullRunFailure.InvalidRegistry, ex.Message);
        }

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return SkillTargetResult.Fail(SkillPullService.Failure(lookup.State), lookup.Problem, registry);
        if (request.Changes && lookup.ReadOnly)
            return SkillTargetResult.Fail(SkillPullRunFailure.ReadOnlyToken, null, registry);

        // A project skill needs the registry's projects too; the global skill does not.
        string[] needs = request.ProjectStart is null
            ? [RegistryCapability.Skills, request.Needs]
            : [RegistryCapability.Skills, request.Needs, RegistryCapability.ProjectSkills, RegistryCapability.Projects];
        var check = await _capabilities.RequireAsync(registry, cancellationToken, request.Id is null ? needs : [.. needs, RegistryCapability.SkillIds]);
        if (!check.Ok)
            return SkillTargetResult.Fail(SkillPullService.Failure(check), check.Detail, registry);

        if (request.Id is null && check.Supports(RegistryCapability.NameLookup) == CapabilitySupport.Listed)
            return await LookUpAsync(request, registry, session.AccessToken, cancellationToken);

        var list = await _registry.ListSkillsAsync(registry, session.AccessToken, cancellationToken);
        if (list.Skills is not { } skills)
            return SkillTargetResult.Fail(SkillPullRunFailure.ListFailed, list.Error, registry);

        ProjectFacts? facts = null;
        Guid? hereProject = null;
        string? hereProblem = null;
        if (request.ProjectStart is { } start)
        {
            facts = _facts.Resolve(Path.GetFullPath(start));
            var resolved = await _projects.ResolveProjectAsync(registry, session.AccessToken, _machine.Get().Id, facts, cancellationToken);
            if (resolved.Ok)
                hereProject = resolved.Value!.ProjectId;
            else
                hereProblem = resolved.Error;
        }

        RegistrySkill? skill;
        if (request.Id is { } wanted)
        {
            skill = skills.FirstOrDefault(s => s.Id == wanted);
            if (skill is null)
                return SkillTargetResult.Fail(SkillPullRunFailure.SkillNotFound,
                    $"There is no skill with id {wanted} in {registry.GetLeftPart(UriPartial.Authority)}. Run `protostar skills list --json` to see their ids.", registry);

            // A rename or an edit pushes the skill again, which a project skill needs its folder's facts for.
            if (skill.ProjectId is { } owner && owner != hereProject && request.Needs is RegistryCapability.SkillRename or RegistryCapability.StaleSkillPush)
                return SkillTargetResult.Fail(SkillPullRunFailure.SkillNotFound,
                    $"Skill {wanted} is '{skill.Name}' of the project {skill.ProjectName ?? owner.ToString()}, and this folder is not in it: run this from a " +
                    "checkout of that project, or pass --project <DIR>." + (hereProblem is null ? "" : $" (Could not tell which project this folder is in: {hereProblem})"),
                    registry);
        }
        else
        {
            var named = skills.Where(s => string.Equals(s.Name, request.Name, StringComparison.Ordinal)).ToList();
            skill = (hereProject is { } id ? named.FirstOrDefault(s => s.ProjectId == id) : null)
                ?? named.FirstOrDefault(s => s.ProjectId is null);
            if (skill is null)
            {
                var elsewhere = named.Where(s => s.ProjectId is not null).Select(s => s.ProjectName ?? s.ProjectId.ToString()!).ToList();
                return SkillTargetResult.Fail(SkillPullRunFailure.SkillNotFound, NotFound(request, registry, elsewhere, hereProblem), registry);
            }
        }

        return new SkillTargetResult(SkillPullRunFailure.None, null, registry,
            new SkillTarget(registry, session.AccessToken, skill,
                await CopiesOfAsync(registry, session.AccessToken, skill, () => Task.FromResult<IReadOnlyList<RegistrySkill>?>(skills), cancellationToken),
                skill.ProjectId is null ? null : facts));
    }

    // With name-lookup (registry#181) the registry decides what the name means: the global skill and this folder's project
    // skill are both asked for, and a name that is both is refused with its candidates instead of taking the project one.
    // The skills list is read only when a ledger record may have to follow a moved skill and the registry does not say where
    // it went (MovedSkillLedger).
    private async Task<SkillTargetResult> LookUpAsync(SkillTargetRequest request, Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        ProjectFacts? facts = null;
        Guid? hereProject = null;
        string? hereProblem = null;
        if (request.ProjectStart is { } start)
        {
            facts = _facts.Resolve(Path.GetFullPath(start));
            var resolved = await _projects.ResolveProjectAsync(registry, accessToken, _machine.Get().Id, facts, cancellationToken);
            if (resolved.Ok)
                hereProject = resolved.Value!.ProjectId;
            else
                hereProblem = resolved.Error;
        }

        var found = await _registry.LookupSkillAsync(registry, accessToken, request.Name, global: true, hereProject, cancellationToken);
        switch (found.Outcome)
        {
            case NameLookupOutcome.Ambiguous:
                return SkillTargetResult.Fail(SkillPullRunFailure.Ambiguous, NameCandidates.Ambiguous(
                    "skill", "personal skill", request.Name, found.Candidates,
                    "Pick one with --id <id>, or pass --personal-only for the personal skill."), registry);
            case NameLookupOutcome.NotFound:
                return SkillTargetResult.Fail(SkillPullRunFailure.SkillNotFound,
                    NotFound(request, registry, NameCandidates.Projects(found.Candidates), hereProblem), registry);
            case NameLookupOutcome.Failed:
                return SkillTargetResult.Fail(SkillPullRunFailure.ListFailed, found.Error, registry);
        }

        var skill = found.Item!;
        IReadOnlyList<RegistrySkill>? skills = null;
        async Task<IReadOnlyList<RegistrySkill>?> ListAsync() =>
            skills ??= (await _registry.ListSkillsAsync(registry, accessToken, cancellationToken)).Skills;
        return new SkillTargetResult(SkillPullRunFailure.None, null, registry,
            new SkillTarget(registry, accessToken, skill, await CopiesOfAsync(registry, accessToken, skill, ListAsync, cancellationToken),
                skill.ProjectId is null ? null : facts));
    }

    /// <inheritdoc />
    public async Task<SkillDeleteResult> DeleteAsync(SkillTarget target, CancellationToken cancellationToken)
    {
        var deleted = await _registry.DeleteSkillAsync(target.Registry, target.AccessToken, target.Skill.Route, target.Skill.RouteProjectId, cancellationToken);
        return new SkillDeleteResult(target, deleted.Error);
    }

    /// <inheritdoc />
    public IReadOnlyList<(string Path, string? Error)> RemoveCopies(Uri registry, IReadOnlyList<LocalSkillCopy> copies)
    {
        var removed = new List<(string, string?)>();
        foreach (var copy in copies)
        {
            try
            {
                // A read-only file (git writes its objects so, should the folder hold a checkout) stops a delete on Windows
                // halfway; cleared first, the whole folder goes.
                foreach (var file in Directory.EnumerateFiles(copy.Path, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
                Directory.Delete(copy.Path, recursive: true);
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
    public async Task<SkillRenameResult> RenameAsync(SkillTarget target, string newName, CancellationToken cancellationToken)
    {
        var skill = target.Skill;
        (SkillPushOutcome Outcome, string? Hash)? push;
        var check = await _capabilities.RequireAsync(target.Registry, cancellationToken);
        if (check.Supports(RegistryCapability.RenameRewritesName) == CapabilitySupport.Listed)
        {
            // The registry sets the SKILL.md name line itself, in the rename's transaction (registry#181).
            var rewritten = await _registry.RenameSkillSettingNameAsync(
                target.Registry, target.AccessToken, skill.Route, skill.RouteProjectId, newName, cancellationToken, _machine.Get().Id);
            if (!rewritten.Ok)
            {
                return new SkillRenameResult(target, null, rewritten.Stale
                    ? "a push of this skill reached the registry while it was being renamed, so nothing changed. Run the rename again."
                    : rewritten.Error, []);
            }
            newName = rewritten.Name!;
            if (newName == skill.Name)
                return new SkillRenameResult(target, newName, null, []);

            // An unedited copy of the version that was current matches the stored one once its own name line is set the same way.
            push = rewritten.NameRewritten ? (new SkillPushOutcome(SkillPushStatus.Created, rewritten.Version, null, skill.ProjectId), null) : null;
        }
        else
        {
            var renamed = await _registry.RenameSkillAsync(target.Registry, target.AccessToken, skill.Route, skill.RouteProjectId, newName, cancellationToken);
            if (!renamed.Ok)
                return new SkillRenameResult(target, null, renamed.Error, []);
            newName = renamed.Value!;
            if (newName == skill.Name)
                return new SkillRenameResult(target, newName, null, []);

            push = await PushRenamedManifestAsync(target, newName, cancellationToken);
        }

        var copies = new List<LocalCopyRename>();
        foreach (var copy in target.Copies)
        {
            var (path, manifestRenamed, note) = RenameCopy(copy.Path, skill.Name, newName);
            if (path != copy.Path)
                _ledger.Forget(target.Registry, copy.Path);
            _ledger.Record(target.Registry, path, RecordAfterRename(copy, path, newName, skill.Version, push));
            if (copy.HasLocalChanges)
                note = Join(note, "it has changes not yet pushed; `protostar skills push` sends them under the new name");
            copies.Add(new LocalCopyRename(copy.Path, path, manifestRenamed, note));
        }

        return new SkillRenameResult(target, newName, null, copies, push?.Outcome);
    }

    // Pushes the registry's current version with its SKILL.md name set to the new name, as the next version, so the
    // skill's own content agrees with its name; null when its SKILL.md declares no name, so nothing needs to change.
    private async Task<(SkillPushOutcome Outcome, string Hash)?> PushRenamedManifestAsync(SkillTarget target, string newName, CancellationToken cancellationToken)
    {
        var skill = target.Skill;
        var download = await _registry.GetSkillFilesAsync(target.Registry, target.AccessToken, newName, skill.ProjectId, null, cancellationToken);
        if (download.Content is not { } content)
            return (new SkillPushOutcome(SkillPushStatus.Failed, null, download.Error), "");

        var (files, changed) = RenameInManifest(content.Files.Select(f => new SkillUploadFile(f.RelativePath, f.Content)), newName);
        if (!changed)
            return null;

        // Based on the version just downloaded, so a push from another machine in between is refused, not overwritten.
        var project = target.ProjectFacts is { } facts ? new SkillProject(_machine.Get().Id, facts) : null;
        await _registration.EnsureAsync(target.Registry, target.AccessToken, cancellationToken);
        var pushed = await _registry.PushSkillAsync(target.Registry, target.AccessToken, newName, files, project, content.Version, _machine.Get().Id, cancellationToken);
        if (pushed.Succeeded && pushed.ProjectId != skill.ProjectId)
            pushed = new SkillPushOutcome(SkillPushStatus.Failed, null, "The registry filed the renamed SKILL.md under another project.");
        return (pushed, SkillFileReader.Hash(files));
    }

    // A copy's ledger record under its new name. An unedited copy is recorded with its rewritten content, so it stays
    // unedited in the ledger's eyes: up to date when it now equals the version just pushed, otherwise still the version
    // it last synced (an update is available). An edited copy keeps its old record, so its changes stay protected.
    // A null Hash is the registry's own rewrite (rename-rewrites-name): it set the name line of the version that was current
    // (`current`) the way RenameCopy sets this copy's, so a copy unedited at that version now equals the stored one.
    private static SkillLedgerEntry RecordAfterRename(
        LocalSkillCopy copy, string path, string newName, int current, (SkillPushOutcome Outcome, string? Hash)? push)
    {
        if (copy.HasLocalChanges)
            return copy.Recorded with { Name = newName };

        string hash;
        try
        {
            hash = SkillFileReader.Hash(SkillFileReader.Read(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return copy.Recorded with { Name = newName };
        }

        var version = push is { Outcome.Succeeded: true } p && (p.Hash is null ? copy.Recorded.Version == current : p.Hash == hash)
            ? p.Outcome.Version
            : copy.Recorded.Version;
        return copy.Recorded with { Name = newName, ContentHash = hash, Version = version };
    }

    // The copies the ledger records as synced with exactly this registry skill (name and project), that still exist,
    // including those recorded under the project a link moved the skill out of, once their record follows it. A registry
    // that lists sync-state says where such a copy's skill went, asked once for all of them (registry#132); for an older one,
    // or a copy it was not asked about, the CLI's rule decides (MovedSkillLedger.FollowAsync), which needs the whole list,
    // asked for only when a record names another project than the skill's. When it cannot be read, the record stays.
    private async Task<List<LocalSkillCopy>> CopiesOfAsync(
        Uri registry, string accessToken, RegistrySkill skill, Func<Task<IReadOnlyList<RegistrySkill>?>> skills, CancellationToken cancellationToken)
    {
        var entries = _ledger.Entries(registry).OrderBy(e => e.Key, StringComparer.Ordinal)
            .Where(e => string.Equals(e.Value.Name, skill.Name, StringComparison.Ordinal) && Directory.Exists(e.Key))
            .ToList();
        bool Elsewhere(SkillLedgerEntry entry) => entry.ProjectId is { } from && skill.ProjectId is { } to && from != to;
        var book = entries.Any(e => Elsewhere(e.Value))
            ? await _answers.AskAsync(registry, accessToken, entries.Where(e => Elsewhere(e.Value)).Select(e => MoveQuestion(e.Key, e.Value)).OfType<SyncStateQuestion>(), cancellationToken)
            : null;

        var copies = new List<LocalSkillCopy>();
        foreach (var (path, entry) in entries)
        {
            SkillLedgerEntry? recorded = entry;
            if (Elsewhere(entry))
            {
                if (book?.Of(MoveQuestion(path, entry)) is { } answer)
                    recorded = FollowMove(registry, path, entry, answer, skill);
                else if (await skills() is { } all)
                    recorded = await MovedSkillLedger.FollowAsync(_registry, _ledger, registry, accessToken, path, entry, skill, all, cancellationToken);
            }

            if (recorded!.ProjectId != skill.ProjectId)
                continue;

            try
            {
                copies.Add(new LocalSkillCopy(path, recorded, SkillFileReader.Hash(SkillFileReader.Read(path)) != recorded.ContentHash));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable: it cannot be shown to be free of local work.
                copies.Add(new LocalSkillCopy(path, recorded, true));
            }
        }

        return copies;
    }

    // A copy whose record names another project than the skill's, asked about as its record says it synced. A record from
    // before versions were kept, or a copy that cannot be read, is not asked: the CLI's rule never follows the first, and
    // the second cannot be hashed.
    private static SyncStateQuestion? MoveQuestion(string path, SkillLedgerEntry entry)
    {
        if (entry is not { Name: { } name, Version: { } version })
            return null;
        try
        {
            return SkillSyncQuestions.For(name, entry.ProjectId, version, SkillFileReader.RegistryHash(SkillFileReader.Read(path)), inProject: false, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The record pointed at the skill's project and saved, when the registry says a link moved the item the copy synced
    // from to exactly that skill; otherwise the record unchanged, as the pull follows a move (SkillPullService.FollowMove).
    private SkillLedgerEntry FollowMove(Uri registry, string path, SkillLedgerEntry recorded, SyncStateAnswer answer, RegistrySkill skill)
    {
        if (answer is not { State: RegistrySyncState.MovedToProject, Current: { } moved } || moved.ProjectId != skill.ProjectId ||
            !string.Equals(moved.Name, skill.Name, StringComparison.Ordinal))
        {
            return recorded;
        }

        var followed = recorded with { ProjectId = moved.ProjectId };
        _ledger.Record(registry, path, followed);
        return followed;
    }

    /// <summary><paramref name="files"/> with the SKILL.md <c>name</c> set to <paramref name="newName"/>; <c>Changed</c> is false when it declares none.</summary>
    /// <remarks>A UTF-8 byte order mark is kept, as is every other byte (see <see cref="RewriteName"/>).</remarks>
    internal static (List<SkillUploadFile> Files, bool Changed) RenameInManifest(IEnumerable<SkillUploadFile> files, string newName)
    {
        var renamed = new List<SkillUploadFile>();
        var changed = false;
        foreach (var file in files)
        {
            if (!string.Equals(file.RelativePath, "SKILL.md", StringComparison.OrdinalIgnoreCase))
            {
                renamed.Add(file);
                continue;
            }

            var bom = file.Content.AsSpan().StartsWith(Encoding.UTF8.Preamble);
            var rewritten = RewriteName(Encoding.UTF8.GetString(bom ? file.Content[3..] : file.Content), newName);
            changed |= rewritten is not null;
            renamed.Add(rewritten is null ? file
                : new SkillUploadFile(file.RelativePath, [.. bom ? Encoding.UTF8.Preamble : [], .. Encoding.UTF8.GetBytes(rewritten)]));
        }

        return (renamed, changed);
    }

    /// <summary>Rewrites the copy's SKILL.md name and renames its folder when the folder carried the old name.</summary>
    /// <returns>Where the copy is now, whether its SKILL.md changed, and why anything was left as it was.</returns>
    /// <remarks>Also how <c>skills push --as</c> renames the copy it pushed under a new name.</remarks>
    internal static (string Path, bool ManifestRenamed, string? Note) RenameCopy(string path, string oldName, string newName)
    {
        string? note = null;
        var manifestRenamed = false;
        var manifest = Path.Combine(path, "SKILL.md");
        try
        {
            if (File.Exists(manifest))
            {
                var bytes = File.ReadAllBytes(manifest);
                var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
                var text = Encoding.UTF8.GetString(bom ? bytes[3..] : bytes);
                if (RewriteName(text, newName) is { } rewritten)
                {
                    File.WriteAllText(manifest, rewritten, new UTF8Encoding(bom));
                    manifestRenamed = true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            note = $"its SKILL.md could not be updated ({ex.Message})";
        }

        if (!string.Equals(Path.GetFileName(path), oldName, StringComparison.Ordinal))
            return (path, manifestRenamed, Join(note, $"its folder is not named '{oldName}', so it was left where it is"));
        if (!SkillInstaller.IsSafeDirectoryName(newName))
            return (path, manifestRenamed, Join(note, $"'{newName}' cannot be a folder name here, so the folder kept its name"));

        var parent = Path.GetDirectoryName(path)!;
        var destination = Path.Combine(parent, newName);
        try
        {
            if (Directory.EnumerateFileSystemEntries(parent).Any(e => string.Equals(Path.GetFileName(e), newName, StringComparison.OrdinalIgnoreCase)))
                return (path, manifestRenamed, Join(note, $"a folder named '{newName}' is already beside it, so the folder kept its name"));
            if (ProjectFactsResolver.Tracked(path))
                return (path, manifestRenamed, Join(note, $"git tracks its folder, so it kept its name. `git mv` renames it with its history"));
            Directory.Move(path, destination);
            return (destination, manifestRenamed, note);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (path, manifestRenamed, Join(note, $"the folder could not be renamed ({ex.Message})"));
        }
    }

    /// <summary>
    /// <paramref name="text"/> (a SKILL.md) with the <c>name</c> field of its front matter set to <paramref name="newName"/>;
    /// <c>null</c> when it has no front matter or no top-level <c>name</c> field, so the folder name names the skill.
    /// </summary>
    /// <remarks>Only that one line changes; line endings and everything else are kept byte for byte.</remarks>
    internal static string? RewriteName(string text, string newName)
    {
        var lines = text.Split('\n');
        if (lines.Length == 0 || lines[0].TrimEnd('\r').Trim() != "---")
            return null;

        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Trim() == "---")
                return null;
            if (!NameField().IsMatch(line))
                continue;

            var ending = lines[i].EndsWith('\r') ? "\r" : "";
            lines[i] = $"name: {YamlScalar(newName)}{ending}";
            return string.Join('\n', lines);
        }

        return null;
    }

    // A plain scalar when the name is plainly safe in YAML, otherwise a double-quoted one.
    private static string YamlScalar(string value) =>
        PlainScalar().IsMatch(value) ? value : "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    // elsewhere: the projects that have a skill of that name, by name.
    private static string NotFound(SkillTargetRequest request, Uri registry, IReadOnlyList<string> elsewhere, string? hereProblem)
    {
        var authority = registry.GetLeftPart(UriPartial.Authority);
        var message = request.ProjectStart is null
            ? $"There is no personal skill named '{request.Name}' in {authority}."
            : $"There is no skill named '{request.Name}' in this folder's project or among personal skills in {authority}.";
        if (elsewhere.Count > 0)
            message += $" It is a project skill of {string.Join(", ", elsewhere)}: run this from a checkout of that project, or pass --project <DIR>.";
        if (hereProblem is not null)
            message += $" (Could not tell which project this folder is in: {hereProblem})";
        return message + " Run `protostar skills list` to see what is there.";
    }

    private static string? Join(string? a, string b) => a is null ? b : $"{a}; {b}";

    [GeneratedRegex(@"^name\s*:")]
    private static partial Regex NameField();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._-]*$")]
    private static partial Regex PlainScalar();
}
