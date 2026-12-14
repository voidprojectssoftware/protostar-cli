using System.Net.Http.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Projects;

namespace Protostar.Cli.Registry;

/// <summary>The project half of <see cref="RegistryApi"/>.</summary>
internal sealed partial class RegistryApi : IProjectApi
{
    /// <inheritdoc />
    public Task<ApiResult<RemoteProject>> ResolveProjectAsync(
        Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken) =>
        PostAsync<RemoteProject>(registry, accessToken, "/v1/projects/resolve", new { machineId, facts }, cancellationToken);

    /// <inheritdoc />
    public Task<ApiResult<ProjectLinkChange>> LinkFolderAsync(
        Uri registry, string accessToken, Guid machineId, ProjectFacts facts, string project, CancellationToken cancellationToken) =>
        PostAsync<ProjectLinkChange>(registry, accessToken, "/v1/projects/link", new { machineId, facts, project }, cancellationToken);

    /// <inheritdoc />
    public Task<ApiResult<ProjectLinkChange>> UnlinkFolderAsync(
        Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken) =>
        PostAsync<ProjectLinkChange>(registry, accessToken, "/v1/projects/unlink", new { machineId, facts }, cancellationToken);

    /// <inheritdoc />
    public async Task<ApiResult<IReadOnlyList<RemoteProjectListing>>> ListProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, "/v1/projects", accessToken);
        return await SendAsync<IReadOnlyList<RemoteProjectListing>>(
            request,
            async response => await response.Content.ReadFromJsonAsync<List<RemoteProjectListing>>(TranscriptJson.Options) ?? [],
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ApiResult<ProjectRename>> RenameProjectAsync(Uri registry, string accessToken, string project, string name, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Patch, registry, $"/v1/projects/{Uri.EscapeDataString(project)}", accessToken);
        request.Content = JsonContent.Create(new { name }, options: TranscriptJson.Options);
        return await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<ProjectRename>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
    }

    private const string AmbiguousProjectType = "https://protostar.dev/problems/ambiguous-project";

    /// <inheritdoc />
    public async Task<ProjectLookupResult> LookUpProjectAsync(Uri registry, string accessToken, string project, bool withMemory, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, "/v1/projects/lookup", accessToken);
        request.Content = JsonContent.Create(new { project, withMemory = withMemory ? true : (bool?)null }, options: TranscriptJson.Options);
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadAsync<RemoteProjectListing>(response, cancellationToken) is { Id: var id } found && id != Guid.Empty
                    ? new ProjectLookupResult(NameLookupOutcome.Found, found, [], null)
                    : ProjectLookupResult.Failed("The registry sent an unreadable project.");
            }

            var problem = await ReadAsync<ProjectLookupProblem>(response, cancellationToken);
            var candidates = (problem?.Candidates ?? [])
                .Where(c => c.Name is not null)
                .Select(c => new ProjectCandidate(c.Id, c.Name!, c.Origin))
                .ToList();
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict && problem?.Type == AmbiguousProjectType)
                return new ProjectLookupResult(NameLookupOutcome.Ambiguous, null, candidates, problem.Title);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound && problem?.Type == UnknownProjectType)
                return new ProjectLookupResult(NameLookupOutcome.NotFound, null, candidates, problem.Title);
            return ProjectLookupResult.Failed(response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                ? problem?.Title ?? "The registry rejected the session. Run `protostar auth login`."
                : problem?.Title ?? Describe(response.StatusCode));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, request.RequestUri!);
            return ProjectLookupResult.Failed($"Could not reach the registry: {ex.Message}");
        }
    }

    private sealed record ProjectLookupProblem
    {
        [System.Text.Json.Serialization.JsonPropertyName("type")] public string? Type { get; init; }
        [System.Text.Json.Serialization.JsonPropertyName("title")] public string? Title { get; init; }
        [System.Text.Json.Serialization.JsonPropertyName("candidates")] public List<ProjectCandidateItem>? Candidates { get; init; }
    }

    private sealed record ProjectCandidateItem
    {
        [System.Text.Json.Serialization.JsonPropertyName("id")] public Guid Id { get; init; }
        [System.Text.Json.Serialization.JsonPropertyName("name")] public string? Name { get; init; }
        [System.Text.Json.Serialization.JsonPropertyName("origin")] public string? Origin { get; init; }
    }

    private async Task<ApiResult<T>> PostAsync<T>(Uri registry, string accessToken, string path, object body, CancellationToken cancellationToken)
        where T : class
    {
        using var request = Request(HttpMethod.Post, registry, path, accessToken);
        request.Content = JsonContent.Create(body, options: TranscriptJson.Options);
        return await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<T>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
    }
}
