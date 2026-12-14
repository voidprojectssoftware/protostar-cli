using System.Text;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Agents;

/// <summary>Shows, creates and edits custom agents: <c>protostar agents show</c>, <c>agents create</c> and <c>agents edit</c> (ADR 0002).</summary>
/// <remarks>
/// <para>
/// An agent is found as rename and delete find it (<see cref="IAgentChangeService.FindAsync"/>): personal, or this folder's
/// project's. <c>show</c> prints the registry's copy with secrets redacted; <c>--local</c> prints this machine's file.
/// </para>
/// <para>
/// <c>edit</c> works on the registry's stored bytes, never the redacted text, in a draft outside the harness folders. It is
/// refused while a copy here has unpushed changes. The edited file is pushed based on the version downloaded, so a change
/// made elsewhere meanwhile is refused rather than overwritten, and the draft is then kept. Afterwards this machine's copies
/// follow by <c>pull</c>'s rules.
/// </para>
/// <para>
/// <c>create</c> writes the new file where <c>push</c> finds it, as <c>NAME.md</c> in the personal or project agents folder,
/// and backs it up in the same step through <see cref="IAgentPushService"/>, so the project rules and the sync record are
/// the push's own. It never overwrites a file, and refuses a name in use here or in the registry, or deleted or renamed away
/// there, as <c>push --as</c> does.
/// </para>
/// <para>Returns data only; <see cref="AgentEditPresenter"/> renders it.</para>
/// </remarks>
internal interface IAgentEditService
{
    /// <summary>Reads the registry's copy of the agent <paramref name="request"/> names, redacted.</summary>
    Task<AgentShowResult> ShowAsync(AgentTargetRequest request, int? version, CancellationToken cancellationToken);

    /// <summary>Reads this machine's copy of the agent <paramref name="name"/>.</summary>
    AgentLocalShow ShowLocal(string name, string? harnessHome, string? projectStart);

    /// <summary>Finds the agent and downloads its stored bytes into a draft, ready for the editor.</summary>
    Task<AgentEditStart> StartEditAsync(AgentTargetRequest request, CancellationToken cancellationToken);

    /// <summary>Pushes the edited draft, unless it is unchanged or renames the agent, and brings this machine's copies along.</summary>
    /// <param name="draft">What <see cref="StartEditAsync"/> downloaded.</param>
    /// <param name="harnessHome">Override the harness config root, for the pull afterwards.</param>
    /// <param name="projectStart">The folder the command runs in, for the pull afterwards; <c>null</c> for personal only.</param>
    Task<AgentEditResult> FinishEditAsync(AgentDraft draft, string? harnessHome, string? projectStart, CancellationToken cancellationToken);

    /// <summary>Checks that <see cref="AgentCreateRequest.Name"/> is free here and in the registry, and says where the file goes.</summary>
    Task<AgentCreateCheck> CheckCreateAsync(AgentCreateRequest request, CancellationToken cancellationToken);

    /// <summary>Writes the new agent file with <paramref name="content"/> and backs it up.</summary>
    /// <remarks>Refused, with nothing written, when the content's <c>name</c> line is not the name created.</remarks>
    Task<AgentCreateResult> CreateAsync(AgentCreateCheck check, byte[] content, CancellationToken cancellationToken);
}

/// <summary>The registry's copy of an agent, or why it could not be read.</summary>
/// <param name="Find">The lookup; its failure, when it failed.</param>
/// <param name="Content">The redacted file; <c>null</c> on failure.</param>
/// <param name="Error">Why the read failed after the agent was found; <c>null</c> otherwise.</param>
internal sealed record AgentShowResult(AgentTargetResult Find, RemoteAgentContent? Content, string? Error);

/// <summary>This machine's copy of an agent.</summary>
/// <param name="Agent">The file found; <c>null</c> when there is none, or several.</param>
/// <param name="Content">Its bytes; <c>null</c> when it was not found or could not be read.</param>
/// <param name="Problem">Why there is nothing to show; <c>null</c> otherwise.</param>
internal sealed record AgentLocalShow(DiscoveredAgent? Agent, byte[]? Content, string? Problem);

/// <summary>An agent downloaded for editing.</summary>
/// <param name="Target">The agent.</param>
/// <param name="Path">The draft file the editor opens.</param>
/// <param name="Original">The stored bytes downloaded, to tell whether anything changed.</param>
/// <param name="Version">The version downloaded, which the push is based on.</param>
/// <param name="RemotePath">The file's path relative to the agents folder, as the registry keeps it.</param>
internal sealed record AgentDraft(AgentTarget Target, string Path, byte[] Original, int Version, string RemotePath);

/// <summary>The start of an edit: the draft, or why there is none.</summary>
/// <param name="Find">The lookup; its failure, when it failed.</param>
/// <param name="Draft">The draft; <c>null</c> when the edit stopped.</param>
/// <param name="Edited">This machine's copies with changes not pushed, which stop the edit; empty otherwise.</param>
/// <param name="Error">Why the download failed; <c>null</c> otherwise.</param>
internal sealed record AgentEditStart(AgentTargetResult Find, AgentDraft? Draft, IReadOnlyList<LocalAgentCopy> Edited, string? Error);

/// <summary>An edit's result.</summary>
/// <param name="Draft">What was edited.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="Push">The registry's answer when the edit was sent; <c>null</c> otherwise.</param>
/// <param name="NewName">For <see cref="EditOutcome.NameChanged"/>, the name the draft now gives.</param>
/// <param name="Copies">What the pull afterwards did with this machine's copies; empty when there are none.</param>
/// <param name="Problem">Why the draft could not be read, or the pull afterwards failed; <c>null</c> otherwise.</param>
internal sealed record AgentEditResult(
    AgentDraft Draft, EditOutcome Outcome, AgentPushOutcome? Push = null, string? NewName = null, IReadOnlyList<AgentPullEntry>? Copies = null, string? Problem = null);

/// <summary>Which agent to create.</summary>
/// <param name="Name">The new agent's name, which is its file name too.</param>
/// <param name="Registry">The <c>--registry</c> option.</param>
/// <param name="HarnessHome">Override the harness config root.</param>
/// <param name="ProjectStart">A folder in the project to create it in; <c>null</c> for a personal agent.</param>
internal sealed record AgentCreateRequest(string Name, string? Registry, string? HarnessHome, string? ProjectStart);

/// <summary>Whether an agent can be created, and where.</summary>
/// <param name="Request">What was asked.</param>
/// <param name="Failure">Why it stopped before anything was written, as for a lookup; <see cref="AgentPullRunFailure.None"/> to go ahead.</param>
/// <param name="Detail">The failure's detail or explanation.</param>
/// <param name="Registry">The registry, when it could be resolved.</param>
/// <param name="Path">The file it will be written to.</param>
/// <param name="Template">The smallest valid file for it, for the editor to start from.</param>
internal sealed record AgentCreateCheck(AgentCreateRequest Request, AgentPullRunFailure Failure, string? Detail, Uri? Registry, string? Path, byte[] Template);

/// <summary>A create's result.</summary>
/// <param name="Check">Where it went.</param>
/// <param name="Written">True when the file was written here.</param>
/// <param name="Problem">Why it was not written; <c>null</c> when it was.</param>
/// <param name="Push">The backup of the new file; <c>null</c> when it was not written.</param>
/// <param name="Cluster">The cluster this machine keeps to, which the new personal agent is not in; <c>null</c> for none.</param>
internal sealed record AgentCreateResult(AgentCreateCheck Check, bool Written, string? Problem, AgentPushRunResult? Push, string? Cluster = null);

/// <summary>Production <see cref="IAgentEditService"/>.</summary>
internal sealed class AgentEditService : IAgentEditService
{
    private readonly IAgentChangeService _changes;
    private readonly IAgentApi _api;
    private readonly IAgentPushService _push;
    private readonly IAgentPullService _pull;
    private readonly IAgentService _agents;
    private readonly IHarnessCatalog _catalog;
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IProjectFactsResolver _facts;
    private readonly IProjectApi _projects;
    private readonly IMachineIdentity _machine;
    private readonly IMachineRegistration _registration;
    private readonly IClusterStore _clusters;

    public AgentEditService(
        IAgentChangeService changes, IAgentApi api, IAgentPushService push, IAgentPullService pull, IAgentService agents, IHarnessCatalog catalog,
        IAccessTokenProvider tokens, IRegistryCapabilities capabilities, IProjectFactsResolver facts, IProjectApi projects, IMachineIdentity machine,
        IClusterStore clusters, IMachineRegistration registration)
    {
        _registration = registration;
        _changes = changes;
        _api = api;
        _push = push;
        _pull = pull;
        _agents = agents;
        _catalog = catalog;
        _tokens = tokens;
        _capabilities = capabilities;
        _facts = facts;
        _projects = projects;
        _machine = machine;
        _clusters = clusters;
    }

    /// <inheritdoc />
    public async Task<AgentShowResult> ShowAsync(AgentTargetRequest request, int? version, CancellationToken cancellationToken)
    {
        var found = await _changes.FindAsync(request with { Needs = RegistryCapability.AgentContent, Changes = true }, cancellationToken);
        if (found.Target is not { } target)
            return new AgentShowResult(found, null, null);

        var read = await _api.GetRedactedAgentContentAsync(target.Registry, target.AccessToken, target.Agent.Name, target.Agent.ProjectId, version, cancellationToken);
        return read.Ok
            ? new AgentShowResult(found, read.Value, null)
            : new AgentShowResult(found, null, version is { } v && read.AgentUnknown ? $"'{target.Agent.Name}' has no version {v}." : read.Error);
    }

    /// <inheritdoc />
    public AgentLocalShow ShowLocal(string name, string? harnessHome, string? projectStart)
    {
        var here = _agents.Discover(null, harnessHome, projectStart).Agents.Where(a => string.Equals(a.Name, name, StringComparison.Ordinal)).ToList();
        if (here.Count == 0)
            return new AgentLocalShow(null, null, $"There is no agent named '{name}' on this machine. Run `protostar agents list --local` to see what is here.");
        if (here.Count > 1)
        {
            return new AgentLocalShow(null, null,
                $"'{name}' is more than one agent here ({string.Join(", ", here.Select(a => a.Path))}). Pass --personal-only for the personal one, or --project <DIR>.");
        }

        try
        {
            return new AgentLocalShow(here[0], File.ReadAllBytes(here[0].Path), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AgentLocalShow(here[0], null, $"Could not read {here[0].Path}: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AgentEditStart> StartEditAsync(AgentTargetRequest request, CancellationToken cancellationToken)
    {
        var found = await _changes.FindAsync(request with { Needs = RegistryCapability.AgentContent }, cancellationToken);
        if (found.Target is not { } target)
            return new AgentEditStart(found, null, [], null);

        // An edit's push files a project agent by its folder's facts, which only a checkout of its project has.
        if (target.Agent.ProjectId is { } owner && target.ProjectFacts is null)
            return new AgentEditStart(found, null, [],
                $"The agent '{target.Agent.Name}' belongs to the project {target.Agent.ProjectName ?? owner.ToString()}, and this folder is not in it: " +
                "run this from a checkout of that project, or pass --project <DIR>.");

        // An edit pushed over a copy with unpushed work would leave that copy neither the old version nor the new one.
        var edited = target.Copies.Where(c => c.HasLocalChanges).ToList();
        if (edited.Count > 0)
            return new AgentEditStart(found, null, edited, null);

        // The stored bytes, never the redacted text, which would save markers over the real values.
        var stored = await _api.GetAgentContentAsync(target.Registry, target.AccessToken, target.Agent.Name, target.Agent.ProjectId, null, cancellationToken);
        if (!stored.Ok)
            return new AgentEditStart(found, null, [], stored.Error);

        var content = stored.Value!;
        var fileName = Path.GetFileName(content.Path.Replace('/', Path.DirectorySeparatorChar));
        var path = Draft.Create(fileName.Length > 0 ? fileName : $"{target.Agent.Name}.md", content.Content);
        return new AgentEditStart(found, new AgentDraft(target, path, content.Content, content.Version, content.Path), [], null);
    }

    /// <inheritdoc />
    public async Task<AgentEditResult> FinishEditAsync(AgentDraft draft, string? harnessHome, string? projectStart, CancellationToken cancellationToken)
    {
        byte[] edited;
        try
        {
            edited = File.ReadAllBytes(draft.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AgentEditResult(draft, EditOutcome.Unreadable, Problem: ex.Message);
        }

        if (edited.AsSpan().SequenceEqual(draft.Original))
        {
            Draft.Discard(draft.Path);
            return new AgentEditResult(draft, EditOutcome.Unchanged);
        }

        var target = draft.Target;
        if (AgentInstaller.NameOf(edited) is var name && !string.Equals(name, target.Agent.Name, StringComparison.Ordinal))
            return new AgentEditResult(draft, EditOutcome.NameChanged, NewName: name);

        var project = target.ProjectFacts is { } facts ? new SkillProject(_machine.Get().Id, facts) : null;
        await _registration.EnsureAsync(target.Registry, target.AccessToken, cancellationToken);
        var pushed = await _api.PushAgentAsync(target.Registry, target.AccessToken, draft.RemotePath, edited, project, draft.Version, _machine.Get().Id, cancellationToken);
        if (!pushed.Succeeded)
            return new AgentEditResult(draft, EditOutcome.Refused, pushed);

        Draft.Discard(draft.Path);
        if (target.Copies.Count == 0)
            return new AgentEditResult(draft, EditOutcome.Pushed, pushed);

        // This machine's unedited copies follow by pull's rules; none had local changes, or the edit would not have started.
        var pull = await _pull.PullAsync(
            new AgentPullRequest([target.Agent.Name], null, harnessHome, target.Registry.ToString(), ProjectStart: target.Agent.ProjectId is null ? null : projectStart),
            cancellationToken);
        return new AgentEditResult(draft, EditOutcome.Pushed, pushed, Copies: pull.Entries,
            Problem: pull.Failure == AgentPullRunFailure.None ? null : AgentPullPresenter.FailureMessage(pull.Failure, pull.Detail, pull.Registry, _catalog));
    }

    /// <inheritdoc />
    public async Task<AgentCreateCheck> CheckCreateAsync(AgentCreateRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name;
        var template = Encoding.UTF8.GetBytes($"---\nname: {name}\ndescription: \n---\n\n");
        AgentCreateCheck Fail(AgentPullRunFailure failure, string? detail, Uri? registry = null) => new(request, failure, detail, registry, null, template);

        if (NameProblem(name) is { } problem)
            return Fail(AgentPullRunFailure.NameRefused, problem);

        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(request.Registry);
        }
        catch (FormatException ex)
        {
            return Fail(AgentPullRunFailure.InvalidRegistry, ex.Message);
        }

        var harness = _catalog.All.FirstOrDefault(h => h is IAgentCapability && h.TryLocate(request.HarnessHome, out _));
        if (harness is null || !harness.TryLocate(request.HarnessHome, out var location))
            return Fail(AgentPullRunFailure.NoHarness, null, registry);
        var capability = (IAgentCapability)harness;

        ProjectFacts? facts = null;
        string folder;
        if (request.ProjectStart is { } start)
        {
            facts = _facts.Resolve(Path.GetFullPath(start));
            folder = capability.ProjectAgentsDirectory(facts.IsGit ? facts.TopLevel ?? facts.Directory : facts.Directory);
        }
        else
        {
            folder = capability.GlobalAgentsDirectory(location);
        }

        var path = Path.Combine(folder, $"{name}.md");
        var scope = request.ProjectStart is null ? "personal" : "this project's";

        // On this machine: any agent of that name in the scope it would join, or the file itself.
        var here = _agents.Discover(harness.Id, request.HarnessHome, request.ProjectStart).Agents
            .Where(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase) && (a.Scope == AgentScope.Personal) == (request.ProjectStart is null))
            .ToList();
        if (here.Count > 0)
            return Fail(AgentPullRunFailure.NameRefused, $"There is already an agent named '{here[0].Name}' here, at {here[0].Path}. Use {ShellWord.Inline($"protostar agents edit {name}")}, or pick another name.", registry);
        if (File.Exists(path) || Directory.Exists(path))
            return Fail(AgentPullRunFailure.NameRefused, $"{path} already exists, and create never overwrites a file. Pick another name.", registry);

        // In the registry: a live agent of that name in the scope, or one deleted or renamed away from it.
        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
        {
            var failure = lookup.State switch
            {
                SessionState.None => AgentPullRunFailure.NotLoggedIn,
                SessionState.RegistryUnreachable => AgentPullRunFailure.RegistryUnreachable,
                _ => AgentPullRunFailure.SessionExpired,
            };
            return Fail(failure, lookup.Problem, registry);
        }

        var check = facts is null
            ? await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Agents)
            : await _capabilities.RequireAsync(registry, cancellationToken, RegistryCapability.Agents, RegistryCapability.Projects);
        if (!check.Ok)
        {
            return Fail(check.Failure == RegistryCheckFailure.Unreachable ? AgentPullRunFailure.RegistryUnreachable
                : check.Missing is not null ? AgentPullRunFailure.RegistryTooOld
                : AgentPullRunFailure.Incompatible, check.Detail, registry);
        }

        // The registry's draft (create-templates, registry#181): the same bytes for a plain name, the name quoted where YAML needs it.
        // NameProblem above stays: a name is a file name here too, which is stricter than the registry's rule.
        if (check.Supports(RegistryCapability.CreateTemplates) == CapabilitySupport.Listed)
        {
            var drafted = await _api.GetAgentTemplateAsync(registry, session.AccessToken, name, cancellationToken);
            if (drafted.Refused)
                return Fail(AgentPullRunFailure.NameRefused, drafted.Error, registry);
            if (drafted.Value is not { } text)
                return Fail(AgentPullRunFailure.ListFailed, $"the template a new agent starts from could not be read ({drafted.Error})", registry);
            template = Encoding.UTF8.GetBytes(text);
        }

        var list = await _api.ListAgentsAsync(registry, session.AccessToken, cancellationToken);
        if (list.Agents is not { } agents)
            return Fail(AgentPullRunFailure.ListFailed, list.Error, registry);

        Guid? projectId = null;
        if (facts is not null)
        {
            var resolved = await _projects.ResolveProjectAsync(registry, session.AccessToken, _machine.Get().Id, facts, cancellationToken);
            projectId = resolved.Ok ? resolved.Value!.ProjectId : null;
        }

        bool InScope(Guid? id) => facts is null ? id is null : projectId is { } p && id == p;
        if (agents.FirstOrDefault(a => InScope(a.ProjectId) && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) is { } live)
            return Fail(AgentPullRunFailure.NameRefused, $"The registry already has {scope} agent '{live.Name}'. Use {ShellWord.Inline($"protostar agents edit {live.Name}")}, or {ShellWord.Inline($"protostar agents pull {live.Name}")} to bring it here.", registry);
        if (list.Removed.FirstOrDefault(r => InScope(r.ProjectId) && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) is { } removed)
        {
            return Fail(AgentPullRunFailure.NameRefused, removed.RenamedTo is { } to
                ? $"'{removed.Name}' was renamed to '{to}' in the registry, so the name stays reserved for copies of it. Pick another name."
                : $"'{removed.Name}' was deleted from the registry, which remembers the name so old copies are not pushed back. Pick another name.", registry);
        }

        return new AgentCreateCheck(request, AgentPullRunFailure.None, null, registry, path, template);
    }

    /// <inheritdoc />
    public async Task<AgentCreateResult> CreateAsync(AgentCreateCheck check, byte[] content, CancellationToken cancellationToken)
    {
        var name = check.Request.Name;
        if (AgentInstaller.NameOf(content) is var said && !string.Equals(said, name, StringComparison.Ordinal))
        {
            return new AgentCreateResult(check, false, said is null
                ? $"The file has no `name: {name}` line in its front matter, which Claude Code needs to load it."
                : $"The file's `name:` line says '{said}', not '{name}'. Create '{said}' instead, or put the name back.", null);
        }

        // Push refuses a file Claude Code would not load; refused here, nothing is left behind.
        var bom = content.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        if (string.IsNullOrWhiteSpace(ClaudeCodeHarness.ParseAgentFrontMatter(Encoding.UTF8.GetString(bom ? content[3..] : content)).Description))
            return new AgentCreateResult(check, false, "The file has no `description:` in its front matter, which Claude Code needs to load it. Fill it in.", null);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(check.Path!)!);
            // CreateNew: a file that appeared since the check is never overwritten.
            using (var file = new FileStream(check.Path!, FileMode.CreateNew, FileAccess.Write))
                file.Write(content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AgentCreateResult(check, false, $"Could not write {check.Path}: {ex.Message}", null);
        }

        var request = check.Request;
        var push = await _push.PushAsync(new AgentPushRequest([name], null, request.HarnessHome, request.ProjectStart, request.Registry), cancellationToken);

        // A personal agent made on a machine that keeps to a cluster is backed up but not added to it, as sync says of one.
        string? cluster = null;
        if (request.ProjectStart is null && push.Succeeded && check.Registry is { } registry && _clusters.Load(registry).Cluster is { } chosen)
        {
            cluster = chosen.Name;
            _clusters.Save(registry, chosen with { Mentioned = [.. chosen.Mentioned, ClusterChoice.Normalize(check.Path!)] });
        }

        return new AgentCreateResult(check, true, null, push, cluster);
    }

    // The rule push --as applies, since the name becomes the file name too.
    internal static string? NameProblem(string name) =>
        string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith('.') || name.StartsWith('.') ||
        name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 || name.Any(char.IsControl)
            ? $"'{name}' cannot be a name: it becomes the file name too, so it must not be blank, start or end with a space, start or end with '.', " +
              "or contain / \\ : * ? \" < > | or control characters."
            : null;
}
