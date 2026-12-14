using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Protostar.Cli.Auth;

namespace Protostar.Cli.Registry;

/// <summary>The registry's name rules (registry#181): name lookups, renames that set the <c>name:</c> line, and create templates.</summary>
/// <remarks>Each is used only when <c>/v1/meta</c> lists its capability; callers check that first.</remarks>
internal sealed partial class RegistryApi
{
    private const string AmbiguousSkillType = "https://protostar.dev/problems/ambiguous-skill";
    private const string UnknownSkillProblem = "https://protostar.dev/problems/unknown-skill";
    private const string AmbiguousAgentType = "https://protostar.dev/problems/ambiguous-agent";
    private const string UnknownAgentProblem = "https://protostar.dev/problems/unknown-agent";

    /// <inheritdoc />
    public Task<NameLookupResult<RegistrySkill>> LookupSkillAsync(
        Uri registry, string accessToken, string name, bool global, Guid? projectId, CancellationToken cancellationToken) =>
        LookupAsync<ListItem, RegistrySkill>(
            registry, accessToken, $"/v1/skills/lookup?{LookupQuery(name, global ? "global" : null, projectId)}",
            s => s is { Name: not null, ContentHash: not null }
                ? new RegistrySkill(s.Name, s.Description, s.Version, s.ContentHash, s.UpdatedAt, s.ProjectId, s.ProjectName, s.FirstVersion ?? 1, s.Id, s.Provenance)
                : null,
            AmbiguousSkillType, UnknownSkillProblem, "skill", cancellationToken);

    /// <inheritdoc />
    public Task<NameLookupResult<RegistryAgent>> LookupAgentAsync(
        Uri registry, string accessToken, string name, bool personal, Guid? projectId, CancellationToken cancellationToken) =>
        LookupAsync<AgentListItem, RegistryAgent>(
            registry, accessToken, $"/v1/agents/lookup?{LookupQuery(name, personal ? "personal" : null, projectId)}",
            a => a is { Name: not null, ContentHash: not null }
                ? new RegistryAgent(a.Name, a.Version, a.ContentHash, a.ProjectId, a.ProjectName, a.FirstVersion ?? 1, a.Description, a.Path, a.Id, a.Provenance)
                : null,
            AmbiguousAgentType, UnknownAgentProblem, "agent", cancellationToken);

    /// <inheritdoc />
    public Task<RegistryRename> RenameSkillSettingNameAsync(
        Uri registry, string accessToken, string name, Guid? projectId, string newName, CancellationToken cancellationToken, Guid machineId = default) =>
        RenameSettingNameAsync(registry, accessToken, SkillPath(name, "/rename", projectId), newName, StaleSkillVersionType, machineId, cancellationToken);

    /// <inheritdoc />
    public Task<RegistryRename> RenameAgentSettingNameAsync(
        Uri registry, string accessToken, string name, Guid? projectId, string newName, CancellationToken cancellationToken, Guid machineId = default) =>
        RenameSettingNameAsync(registry, accessToken, AgentPath(name, "/rename", projectId), newName, StaleAgentVersionType, machineId, cancellationToken);

    /// <inheritdoc />
    public async Task<ApiResult<string>> GetSkillTemplateAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, $"/v1/skills/template?name={Uri.EscapeDataString(name)}", accessToken);
        var result = await SendAsync(
            request,
            async response => (await response.Content.ReadFromJsonAsync<SkillTemplateBody>(TranscriptJson.Options, cancellationToken))?.Files?
                .FirstOrDefault(f => string.Equals(f.Path, "SKILL.md", StringComparison.OrdinalIgnoreCase))?.Text
                ?? throw new JsonException("No SKILL.md in the template."),
            cancellationToken);
        return result;
    }

    /// <inheritdoc />
    public async Task<ApiResult<string>> GetAgentTemplateAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, $"/v1/agents/template?name={Uri.EscapeDataString(name)}", accessToken);
        return await SendAsync(
            request,
            async response => (await response.Content.ReadFromJsonAsync<AgentTemplateBody>(TranscriptJson.Options, cancellationToken))?.Content
                ?? throw new JsonException("No content in the template."),
            cancellationToken);
    }

    // name=, then the unscoped flag (global or personal) and the project, each only when asked.
    private static string LookupQuery(string name, string? unscoped, Guid? projectId) =>
        $"name={Uri.EscapeDataString(name)}" + (unscoped is null ? "" : $"&{unscoped}=true") + (projectId is { } id ? $"&project={id}" : "");

    // 200 is the item; a 409 or 404 of the lookup's problem types carries the candidates; anything else is a failure to show.
    private async Task<NameLookupResult<T>> LookupAsync<TBody, T>(
        Uri registry, string accessToken, string path, Func<TBody, T?> map, string ambiguousType, string unknownType, string kind,
        CancellationToken cancellationToken)
        where TBody : class
        where T : class
    {
        using var request = Request(HttpMethod.Get, registry, path, accessToken);
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadAsync<TBody>(response, cancellationToken) is { } body && map(body) is { } item
                    ? new NameLookupResult<T>(NameLookupOutcome.Found, item, [], null)
                    : NameLookupResult<T>.Failed($"The registry sent an unreadable {kind}.");
            }

            var problem = await ReadAsync<LookupProblem>(response, cancellationToken);
            var candidates = (problem?.Candidates ?? [])
                .Where(c => c.Name is not null)
                .Select(c => new NameCandidate(c.Id, c.Name!, c.ProjectId, c.Project, c.Version))
                .ToList();
            if (response.StatusCode == HttpStatusCode.Conflict && problem?.Type == ambiguousType)
                return new NameLookupResult<T>(NameLookupOutcome.Ambiguous, null, candidates, problem.Title);
            if (response.StatusCode == HttpStatusCode.NotFound && problem?.Type == unknownType)
                return new NameLookupResult<T>(NameLookupOutcome.NotFound, null, candidates, problem.Title);
            return NameLookupResult<T>.Failed(response.StatusCode == HttpStatusCode.Unauthorized
                ? problem?.Title ?? "The registry rejected the session. Run `protostar auth login`."
                : problem?.Title ?? Describe(response.StatusCode));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, request.RequestUri!);
            return NameLookupResult<T>.Failed($"Could not reach the registry: {ex.Message}");
        }
    }

    private async Task<RegistryRename> RenameSettingNameAsync(
        Uri registry, string accessToken, string path, string newName, string staleType, Guid machineId, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, path, accessToken);
        // machineId names the machine on the version the rename stores; a registry from before registry#215 ignores it.
        request.Content = JsonContent.Create(
            new { newName, rewriteName = true, machineId = machineId == Guid.Empty ? (Guid?)null : machineId }, options: TranscriptJson.Options);
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var body = await ReadAsync<RenameSettingNameBody>(response, cancellationToken);
                return new RegistryRename(body?.Name ?? newName, body?.Version, body?.NameRewritten ?? false, null);
            }

            var problem = await ReadAsync<ProblemResponse>(response, cancellationToken);
            var reason = problem?.Title ?? problem?.Detail;
            if (response.StatusCode == HttpStatusCode.Conflict && problem?.Type == staleType)
                return new RegistryRename(null, null, false, reason ?? "A push landed during the rename.", Stale: true);
            return new RegistryRename(null, null, false, response.StatusCode == HttpStatusCode.Unauthorized
                ? reason ?? "The registry rejected the session. Run `protostar auth login`."
                : reason ?? Describe(response.StatusCode));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, request.RequestUri!);
            return new RegistryRename(null, null, false, $"Could not reach the registry: {ex.Message}");
        }
    }

    private sealed record LookupProblem
    {
        [JsonPropertyName("type")] public string? Type { get; init; }
        [JsonPropertyName("title")] public string? Title { get; init; }
        [JsonPropertyName("candidates")] public List<CandidateItem>? Candidates { get; init; }
    }

    private sealed record CandidateItem
    {
        [JsonPropertyName("id")] public Guid Id { get; init; }
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("projectId")] public Guid? ProjectId { get; init; }
        [JsonPropertyName("project")] public string? Project { get; init; }
        [JsonPropertyName("version")] public int Version { get; init; }
    }

    private sealed record RenameSettingNameBody
    {
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("version")] public int? Version { get; init; }
        [JsonPropertyName("nameRewritten")] public bool? NameRewritten { get; init; }
    }

    private sealed record SkillTemplateBody
    {
        [JsonPropertyName("files")] public List<SkillTemplateFileBody>? Files { get; init; }
    }

    private sealed record SkillTemplateFileBody
    {
        [JsonPropertyName("path")] public string? Path { get; init; }
        [JsonPropertyName("text")] public string? Text { get; init; }
    }

    private sealed record AgentTemplateBody
    {
        [JsonPropertyName("content")] public string? Content { get; init; }
    }
}
