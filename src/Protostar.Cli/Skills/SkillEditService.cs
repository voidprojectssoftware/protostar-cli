using System.Text;
using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Skills;

/// <summary>Shows, creates and edits skills: <c>protostar skills show</c>, <c>skills create</c> and <c>skills edit</c> (ADR 0002).</summary>
/// <remarks>
/// <para>
/// The skills' copy of <see cref="IAgentEditService"/>, with one difference: a skill is a folder. <c>show</c> prints its
/// <c>SKILL.md</c> and lists the other files; <c>edit</c> opens <c>SKILL.md</c> alone and carries every other file of the
/// version downloaded over unchanged; <c>create</c> writes a folder holding one <c>SKILL.md</c>.
/// </para>
/// <para>
/// A skill is found as rename and delete find it (<see cref="ISkillChangeService.FindAsync"/>). <c>show</c> needs the
/// registry's redacted read (<c>skill-redacted-read</c>) and refuses an older registry by name. <c>edit</c> needs the stale
/// check (<c>stale-skill-push</c>), without which a change made elsewhere meanwhile would be overwritten.
/// </para>
/// </remarks>
internal interface ISkillEditService
{
    /// <summary>Reads the registry's copy of the skill <paramref name="request"/> names, redacted.</summary>
    Task<SkillShowResult> ShowAsync(SkillTargetRequest request, int? version, CancellationToken cancellationToken);

    /// <summary>Reads this machine's copy of the skill <paramref name="name"/>.</summary>
    SkillLocalShow ShowLocal(string name, string? harnessHome, string? projectStart);

    /// <summary>Finds the skill and downloads its stored files, with <c>SKILL.md</c> in a draft, ready for the editor.</summary>
    Task<SkillEditStart> StartEditAsync(SkillTargetRequest request, CancellationToken cancellationToken);

    /// <summary>Pushes the version downloaded with the edited <c>SKILL.md</c>, unless it is unchanged or renames the skill, and brings this machine's copies along.</summary>
    Task<SkillEditResult> FinishEditAsync(SkillDraft draft, string? harnessHome, string? projectStart, CancellationToken cancellationToken);

    /// <summary>Checks that the name is free here and in the registry, and says where the skill goes.</summary>
    Task<SkillCreateCheck> CheckCreateAsync(SkillCreateRequest request, CancellationToken cancellationToken);

    /// <summary>Writes the new skill's folder with <paramref name="manifest"/> as its <c>SKILL.md</c>, and backs it up.</summary>
    Task<SkillCreateResult> CreateAsync(SkillCreateCheck check, byte[] manifest, CancellationToken cancellationToken);
}

/// <summary>The registry's copy of a skill, or why it could not be read.</summary>
internal sealed record SkillShowResult(SkillTargetResult Find, RegistrySkillContent? Content, string? Error);

/// <summary>This machine's copy of a skill: its folder and files.</summary>
internal sealed record SkillLocalShow(DiscoveredSkill? Skill, IReadOnlyList<SkillUploadFile>? Files, string? Problem);

/// <summary>A skill downloaded for editing.</summary>
/// <param name="Target">The skill.</param>
/// <param name="Path">The draft of its <c>SKILL.md</c>.</param>
/// <param name="Original">The stored <c>SKILL.md</c>, to tell whether anything changed.</param>
/// <param name="Files">Every file of the version downloaded; all but <c>SKILL.md</c> are pushed again unchanged.</param>
/// <param name="Version">The version downloaded, which the push is based on.</param>
internal sealed record SkillDraft(SkillTarget Target, string Path, byte[] Original, IReadOnlyList<SkillUploadFile> Files, int Version);

/// <summary>The start of an edit: the draft, or why there is none.</summary>
internal sealed record SkillEditStart(SkillTargetResult Find, SkillDraft? Draft, IReadOnlyList<LocalSkillCopy> Edited, string? Error);

/// <summary>An edit's result.</summary>
internal sealed record SkillEditResult(
    SkillDraft Draft, EditOutcome Outcome, SkillPushOutcome? Push = null, string? NewName = null, IReadOnlyList<SkillPullEntry>? Copies = null, string? Problem = null);

/// <summary>Which skill to create.</summary>
/// <param name="ProjectStart">A folder in the project to create it in; <c>null</c> for a personal (global) skill.</param>
internal sealed record SkillCreateRequest(string Name, string? Registry, string? HarnessHome, string? ProjectStart);

/// <summary>Whether a skill can be created, and where.</summary>
/// <param name="Path">The skill folder it will be written to.</param>
internal sealed record SkillCreateCheck(SkillCreateRequest Request, SkillPullRunFailure Failure, string? Detail, Uri? Registry, string? Path, byte[] Template);

/// <summary>A create's result.</summary>
internal sealed record SkillCreateResult(SkillCreateCheck Check, bool Written, string? Problem, SkillPushRunResult? Push, string? Cluster = null);

/// <summary>Production <see cref="ISkillEditService"/>.</summary>
internal sealed class SkillEditService : ISkillEditService
{
    /// <summary>The file a skill's editor step opens.</summary>
    public const string Manifest = "SKILL.md";

    private readonly ISkillChangeService _changes;
    private readonly IRegistryApi _registry;
    private readonly ISkillReadApi _reads;
    private readonly ISkillPushService _push;
    private readonly ISkillPullService _pull;
    private readonly ISkillService _skills;
    private readonly IHarnessCatalog _catalog;
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IProjectFactsResolver _facts;
    private readonly IProjectApi _projects;
    private readonly IMachineIdentity _machine;
    private readonly IMachineRegistration _registration;
    private readonly IClusterStore _clusters;

    public SkillEditService(
        ISkillChangeService changes, IRegistryApi registry, ISkillReadApi reads, ISkillPushService push, ISkillPullService pull, ISkillService skills,
        IHarnessCatalog catalog, IAccessTokenProvider tokens, IRegistryCapabilities capabilities, IProjectFactsResolver facts, IProjectApi projects,
        IMachineIdentity machine, IClusterStore clusters, IMachineRegistration registration)
    {
        _registration = registration;
        _changes = changes;
        _registry = registry;
        _reads = reads;
        _push = push;
        _pull = pull;
        _skills = skills;
        _catalog = catalog;
        _tokens = tokens;
        _capabilities = capabilities;
        _facts = facts;
        _projects = projects;
        _machine = machine;
        _clusters = clusters;
    }

    /// <inheritdoc />
    public async Task<SkillShowResult> ShowAsync(SkillTargetRequest request, int? version, CancellationToken cancellationToken)
    {
        var found = await _changes.FindAsync(request with { Needs = RegistryCapability.SkillRedactedRead }, cancellationToken);
        if (found.Target is not { } target)
            return new SkillShowResult(found, null, null);

        var read = await _reads.GetRedactedSkillFilesAsync(target.Registry, target.AccessToken, target.Skill.Name, target.Skill.ProjectId, version, cancellationToken);
        return new SkillShowResult(found, read.Content, read.Error);
    }

    /// <inheritdoc />
    public SkillLocalShow ShowLocal(string name, string? harnessHome, string? projectStart)
    {
        var here = _skills.Discover(null, harnessHome, projectStart).Skills.Where(s => string.Equals(s.Name, name, StringComparison.Ordinal)).ToList();
        if (here.Count == 0)
            return new SkillLocalShow(null, null, $"There is no skill named '{name}' on this machine. Run `protostar skills list --local` to see what is here.");
        if (here.Count > 1)
        {
            return new SkillLocalShow(null, null,
                $"'{name}' is more than one skill here ({string.Join(", ", here.Select(s => s.Path))}). Pass --personal-only for the personal one, or --project <DIR>.");
        }

        try
        {
            return new SkillLocalShow(here[0], SkillFileReader.Read(here[0].Path), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SkillLocalShow(here[0], null, $"Could not read {here[0].Path}: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<SkillEditStart> StartEditAsync(SkillTargetRequest request, CancellationToken cancellationToken)
    {
        var found = await _changes.FindAsync(request with { Needs = RegistryCapability.StaleSkillPush, Changes = true }, cancellationToken);
        if (found.Target is not { } target)
            return new SkillEditStart(found, null, [], null);

        var edited = target.Copies.Where(c => c.HasLocalChanges).ToList();
        if (edited.Count > 0)
            return new SkillEditStart(found, null, edited, null);

        // The stored bytes, never the redacted text, which would save markers over the real values.
        var stored = await _registry.GetSkillFilesAsync(target.Registry, target.AccessToken, target.Skill.Name, target.Skill.ProjectId, null, cancellationToken);
        if (stored.Content is not { } content)
            return new SkillEditStart(found, null, [], stored.Error);
        if (content.Files.FirstOrDefault(f => f.RelativePath == Manifest) is not { } manifest)
            return new SkillEditStart(found, null, [], $"The registry's v{content.Version} has no {Manifest} to edit.");

        var files = content.Files.Select(f => new SkillUploadFile(f.RelativePath, f.Content)).ToList();
        return new SkillEditStart(found, new SkillDraft(target, Draft.Create(Manifest, manifest.Content), manifest.Content, files, content.Version), [], null);
    }

    /// <inheritdoc />
    public async Task<SkillEditResult> FinishEditAsync(SkillDraft draft, string? harnessHome, string? projectStart, CancellationToken cancellationToken)
    {
        byte[] edited;
        try
        {
            edited = File.ReadAllBytes(draft.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SkillEditResult(draft, EditOutcome.Unreadable, Problem: ex.Message);
        }

        if (edited.AsSpan().SequenceEqual(draft.Original))
        {
            Draft.Discard(draft.Path);
            return new SkillEditResult(draft, EditOutcome.Unchanged);
        }

        // A changed name line is a rename, which keeps history only through `skills rename`.
        if (NameOf(edited) is var name && !string.Equals(name, NameOf(draft.Original), StringComparison.Ordinal))
            return new SkillEditResult(draft, EditOutcome.NameChanged, NewName: name);

        var target = draft.Target;
        var files = draft.Files.Select(f => f.RelativePath == Manifest ? f with { Content = edited } : f).ToList();
        var project = target.ProjectFacts is { } facts ? new SkillProject(_machine.Get().Id, facts) : null;
        await _registration.EnsureAsync(target.Registry, target.AccessToken, cancellationToken);
        var pushed = await _registry.PushSkillAsync(target.Registry, target.AccessToken, target.Skill.Name, files, project, draft.Version, _machine.Get().Id, cancellationToken);
        if (!pushed.Succeeded)
            return new SkillEditResult(draft, EditOutcome.Refused, pushed);

        Draft.Discard(draft.Path);
        if (target.Copies.Count == 0)
            return new SkillEditResult(draft, EditOutcome.Pushed, pushed);

        // This machine's unedited copies follow by pull's rules; none had local changes, or the edit would not have started.
        var pull = await _pull.PullAsync(
            new SkillPullRequest([target.Skill.Name], null, harnessHome, target.Registry.ToString(), ProjectStart: target.Skill.ProjectId is null ? null : projectStart),
            cancellationToken);
        return new SkillEditResult(draft, EditOutcome.Pushed, pushed, Copies: pull.Entries,
            Problem: pull.Failure == SkillPullRunFailure.None ? null : SkillPullPresenter.FailureMessage(pull.Failure, pull.Detail, pull.Registry, _catalog));
    }

    /// <inheritdoc />
    public async Task<SkillCreateCheck> CheckCreateAsync(SkillCreateRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name;
        var template = Encoding.UTF8.GetBytes($"---\nname: {name}\ndescription: \n---\n\n");
        SkillCreateCheck Fail(SkillPullRunFailure failure, string? detail, Uri? registry = null) => new(request, failure, detail, registry, null, template);

        if (AgentEditService.NameProblem(name) is { } problem)
            return Fail(SkillPullRunFailure.NameRefused, problem);

        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException ex)
        {
            return Fail(SkillPullRunFailure.InvalidRegistry, ex.Message);
        }

        var harness = _catalog.All.FirstOrDefault(h => h is ISkillCapability && h.TryLocate(request.HarnessHome, out _));
        if (harness is null || !harness.TryLocate(request.HarnessHome, out var location))
            return Fail(SkillPullRunFailure.NoHarness, null, registry);
        var capability = (ISkillCapability)harness;

        ProjectFacts? facts = null;
        string folder;
        if (request.ProjectStart is { } start)
        {
            facts = _facts.Resolve(Path.GetFullPath(start));
            folder = capability.ProjectSkillsDirectory(facts.IsGit ? facts.TopLevel ?? facts.Directory : facts.Directory);
        }
        else
        {
            folder = capability.GlobalSkillsDirectory(location);
        }

        var path = Path.Combine(folder, name);
        var scope = request.ProjectStart is null ? "personal" : "this project's";

        var here = _skills.Discover(harness.Id, request.HarnessHome, request.ProjectStart).Skills
            .Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase) && (s.Scope == SkillScope.Global) == (request.ProjectStart is null))
            .ToList();
        if (here.Count > 0)
            return Fail(SkillPullRunFailure.NameRefused, $"There is already a skill named '{here[0].Name}' here, at {here[0].Path}. Use {ShellWord.Inline($"protostar skills edit {name}")}, or pick another name.", registry);
        if (Directory.Exists(path) || File.Exists(path))
            return Fail(SkillPullRunFailure.NameRefused, $"{path} already exists, and create never overwrites anything. Pick another name.", registry);

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return Fail(SkillPullService.Failure(lookup.State), lookup.Problem, registry);

        var check = facts is null
            ? await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Skills)
            : await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Skills, RegistryCapability.ProjectSkills, RegistryCapability.Projects);
        if (!check.Ok)
            return Fail(SkillPullService.Failure(check), check.Detail, registry);

        // The registry's draft (create-templates, registry#181): the same bytes for a plain name, the name quoted where YAML needs it.
        // NameProblem above stays: a name is a folder name here too, which is stricter than the registry's rule.
        if (check.Supports(RegistryCapability.CreateTemplates) == CapabilitySupport.Listed)
        {
            var drafted = await _registry.GetSkillTemplateAsync(registry, session.AccessToken, name, cancellationToken);
            if (drafted.Refused)
                return Fail(SkillPullRunFailure.NameRefused, drafted.Error, registry);
            if (drafted.Value is not { } text)
                return Fail(SkillPullRunFailure.ListFailed, $"the template a new skill starts from could not be read ({drafted.Error})", registry);
            template = Encoding.UTF8.GetBytes(text);
        }

        var list = await _registry.ListSkillsAsync(registry, session.AccessToken, cancellationToken);
        if (list.Skills is not { } skills)
            return Fail(SkillPullRunFailure.ListFailed, list.Error, registry);

        Guid? projectId = null;
        if (facts is not null)
        {
            var resolved = await _projects.ResolveProjectAsync(registry, session.AccessToken, _machine.Get().Id, facts, cancellationToken);
            projectId = resolved.Ok ? resolved.Value!.ProjectId : null;
        }

        bool InScope(Guid? id) => facts is null ? id is null : projectId is { } p && id == p;
        if (skills.FirstOrDefault(s => InScope(s.ProjectId) && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) is { } live)
            return Fail(SkillPullRunFailure.NameRefused, $"The registry already has {scope} skill '{live.Name}'. Use {ShellWord.Inline($"protostar skills edit {live.Name}")}, or {ShellWord.Inline($"protostar skills pull {live.Name}")} to bring it here.", registry);
        if ((list.Removed ?? []).FirstOrDefault(r => InScope(r.ProjectId) && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) is { } removed)
        {
            return Fail(SkillPullRunFailure.NameRefused, removed.RenamedTo is { } to
                ? $"'{removed.Name}' was renamed to '{to}' in the registry, so the name stays reserved for copies of it. Pick another name."
                : $"'{removed.Name}' was deleted from the registry, which remembers the name so old copies are not pushed back. Pick another name.", registry);
        }

        return new SkillCreateCheck(request, SkillPullRunFailure.None, null, registry, path, template);
    }

    /// <inheritdoc />
    public async Task<SkillCreateResult> CreateAsync(SkillCreateCheck check, byte[] manifest, CancellationToken cancellationToken)
    {
        var name = check.Request.Name;
        if (NameOf(manifest) is var said && !string.Equals(said, name, StringComparison.Ordinal))
        {
            return new SkillCreateResult(check, false, said is null
                ? $"The {Manifest} has no `name: {name}` line in its front matter."
                : $"The {Manifest}'s `name:` line says '{said}', not '{name}'. Create '{said}' instead, or put the name back.", null);
        }
        if (string.IsNullOrWhiteSpace(FrontMatter(manifest).Description))
            return new SkillCreateResult(check, false, $"The {Manifest} has no `description:` in its front matter, which tells the agent when to use the skill. Fill it in.", null);

        try
        {
            // The folder must be new: an existing one is never written into.
            if (Directory.Exists(check.Path!) || File.Exists(check.Path!))
                return new SkillCreateResult(check, false, $"{check.Path} already exists, and create never overwrites anything.", null);
            Directory.CreateDirectory(check.Path!);
            using (var file = new FileStream(Path.Combine(check.Path!, Manifest), FileMode.CreateNew, FileAccess.Write))
                file.Write(manifest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SkillCreateResult(check, false, $"Could not write {check.Path}: {ex.Message}", null);
        }

        var request = check.Request;
        var push = await _push.PushAsync(new SkillPushRequest([name], null, request.HarnessHome, request.ProjectStart, request.Registry), cancellationToken);

        // A global skill made on a machine that keeps to a cluster is backed up but not added to it, as sync says of one.
        string? cluster = null;
        if (request.ProjectStart is null && push.Succeeded && check.Registry is { } registry && _clusters.Load(registry).Cluster is { } chosen)
        {
            cluster = chosen.Name;
            _clusters.Save(registry, chosen with { Mentioned = [.. chosen.Mentioned, ClusterChoice.Normalize(check.Path!)] });
        }

        return new SkillCreateResult(check, true, null, push, cluster);
    }

    // SKILL.md front matter is read the way an agent file's is: the same leading YAML block.
    private static (string? Name, string? Description) FrontMatter(byte[] content)
    {
        var bom = content.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        return ClaudeCodeHarness.ParseAgentFrontMatter(Encoding.UTF8.GetString(bom ? content[3..] : content));
    }

    private static string? NameOf(byte[] content) => FrontMatter(content).Name;
}
