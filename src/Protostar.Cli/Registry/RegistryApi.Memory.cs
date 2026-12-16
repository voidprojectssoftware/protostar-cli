using System.Net.Http.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Projects;

namespace Protostar.Cli.Registry;

/// <summary>The memory half of <see cref="RegistryApi"/>.</summary>
internal sealed partial class RegistryApi : IMemoryApi
{
    /// <inheritdoc />
    public async Task<ApiResult<MemoryPushResponse>> PushMemoryAsync(
        Uri registry, string accessToken, Guid machineId, ProjectFacts? facts, IReadOnlyList<MemoryUpload> files, IReadOnlyList<string> deleted,
        MemoryHarnessFolder? harnessFolder, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, "/v1/memory", accessToken);
        request.Content = JsonContent.Create(
            new
            {
                machineId, project = facts, files = files.Select(f => new { path = f.Path, content = f.Content, baseVersion = f.BaseVersion, id = f.Id, writtenAt = f.WrittenAt }), deleted,
                harnessFolder = harnessFolder is null ? null : new { harness = harnessFolder.Harness, name = harnessFolder.Name },
            },
            options: TranscriptJson.Options);
        var result = await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<MemoryPushResponse>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken,
            machineId);
        // A registry from before memory backup has no such route. Saying so beats a bare status code.
        return result.Error == Describe(System.Net.HttpStatusCode.NotFound)
            ? ApiResult<MemoryPushResponse>.Fail(ApiCompatibility.TooOld(RegistryCapability.Memory))
            : result;
    }

    /// <inheritdoc />
    public async Task<ApiResult<bool>> RecordPulledMemoryAsync(
        Uri registry, string accessToken, Guid machineId, Guid projectId, ProjectFacts facts, IReadOnlyList<PulledMemoryFile> files,
        CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, $"/v1/memory/{projectId}/pulled", accessToken);
        request.Content = JsonContent.Create(
            new { machineId, project = facts, files = files.Select(f => new { path = f.Path, version = f.Version }) },
            options: TranscriptJson.Options);
        return await SendAsync(request, _ => Task.FromResult(true), cancellationToken, machineId);
    }

    /// <inheritdoc />
    public async Task<ApiResult<IReadOnlyList<RemoteMemoryProject>>> ListMemoryProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, "/v1/memory", accessToken);
        var result = await SendAsync<IReadOnlyList<RemoteMemoryProject>>(
            request,
            async response => await response.Content.ReadFromJsonAsync<RemoteMemoryProject[]>(TranscriptJson.Options) ?? [],
            cancellationToken);
        return result.Error == Describe(System.Net.HttpStatusCode.NotFound)
            ? ApiResult<IReadOnlyList<RemoteMemoryProject>>.Fail(ApiCompatibility.TooOld(RegistryCapability.Memory))
            : result;
    }

    /// <inheritdoc />
    public async Task<ApiResult<RemoteMemoryProjectFiles>> ListMemoryFilesAsync(Uri registry, string accessToken, Guid projectId, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, $"/v1/memory/{projectId}", accessToken);
        return await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<RemoteMemoryProjectFiles>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ApiResult<RemoteMemoryContent>> GetMemoryContentAsync(Uri registry, string accessToken, Guid projectId, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, $"/v1/memory/{projectId}/content", accessToken);
        var result = await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<RemoteMemoryContent>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
        // An unknown project carries a problem title; only a registry without the route answers a bare 404.
        return result.Error == Describe(System.Net.HttpStatusCode.NotFound)
            ? ApiResult<RemoteMemoryContent>.Fail(ApiCompatibility.TooOld(RegistryCapability.MemoryContent))
            : result;
    }

    /// <inheritdoc />
    public async Task<ApiResult<RemoteMemoryFileLocation>> LocateMemoryFileAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, $"/v1/memories/{id}", accessToken);
        return await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<RemoteMemoryFileLocation>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ApiResult<RemoteMemoryContent>> GetRedactedMemoryContentAsync(
        Uri registry, string accessToken, Guid projectId, string? path, int? version, CancellationToken cancellationToken)
    {
        var query = "redacted=true" + (path is null ? "" : "&path=" + Uri.EscapeDataString(path)) + (version is null ? "" : $"&version={version}");
        using var request = Request(HttpMethod.Get, registry, $"/v1/memory/{projectId}/content?{query}", accessToken);
        return await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<RemoteMemoryContent>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
    }
}

/// <summary>Memory writes: <c>memories create</c> and <c>memories edit</c>.</summary>
internal sealed partial class RegistryApi
{
    private const string StaleMemoryVersionType = "https://protostar.dev/problems/stale-memory-version";
    private const string MemoryFileExistsType = "https://protostar.dev/problems/memory-file-exists";

    /// <inheritdoc />
    public async Task<ApiResult<RemoteMemoryFile>> GetMemoryFileAsync(Uri registry, string accessToken, Guid projectId, string path, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, $"/v1/memory/{projectId}/content?path={Uri.EscapeDataString(path)}", accessToken);
        var result = await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<RemoteMemoryContent>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
        if (!result.Ok)
            return new ApiResult<RemoteMemoryFile>(null, result.Error, MemoryUnknown: result.MemoryUnknown, Refused: result.Refused);
        return result.Value!.Files.SingleOrDefault(f => f.Path == path) is { } file
            ? ApiResult<RemoteMemoryFile>.Success(file)
            : ApiResult<RemoteMemoryFile>.UnknownMemory($"No memory file {path}.");
    }

    /// <inheritdoc />
    public async Task<ApiResult<MemoryWriteAnswer>> WriteMemoryFileAsync(
        Uri registry, string accessToken, Guid machineId, Guid projectId, string path, byte[] content, int? baseVersion, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Put, registry, $"/v1/memory/{projectId}/files", accessToken);
        request.Content = JsonContent.Create(new { machineId, path, content, baseVersion }, options: TranscriptJson.Options);
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var body = await ReadAsync<WriteResponse>(response, cancellationToken);
                return ApiResult<MemoryWriteAnswer>.Success(new MemoryWriteAnswer(MemoryWriteRefusal.None, body?.Version ?? 0, body?.Change, Id: body?.Id));
            }

            var problem = await ReadAsync<ProblemResponse>(response, cancellationToken);
            var reason = problem?.Title ?? problem?.Detail ?? Describe(response.StatusCode);
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict && problem?.CurrentVersion is { } current &&
                problem.Type is StaleMemoryVersionType or MemoryFileExistsType)
            {
                var refusal = problem.Type == StaleMemoryVersionType ? MemoryWriteRefusal.Stale : MemoryWriteRefusal.Exists;
                return ApiResult<MemoryWriteAnswer>.Success(new MemoryWriteAnswer(refusal, current, null, reason));
            }

            return response.StatusCode switch
            {
                System.Net.HttpStatusCode.BadRequest when problem?.Type == UnknownMachineType => ApiResult<MemoryWriteAnswer>.UnknownMachine(reason),
                System.Net.HttpStatusCode.NotFound when problem?.Type is UnknownProjectType or UnknownMemoryFileType => ApiResult<MemoryWriteAnswer>.UnknownMemory(reason),
                // A registry from before memory writes has no such route, and answers without a problem.
                System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed => ApiResult<MemoryWriteAnswer>.Fail(ApiCompatibility.TooOld(RegistryCapability.MemoryWrite)),
                System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.RequestEntityTooLarge => ApiResult<MemoryWriteAnswer>.RefusedRequest(reason),
                _ => ApiResult<MemoryWriteAnswer>.Fail(reason),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, request.RequestUri!);
            return ApiResult<MemoryWriteAnswer>.Fail($"Could not reach the registry: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<ApiResult<MemoryDeleteAnswer>> DeleteMemoryFileAsync(
        Uri registry, string accessToken, Guid projectId, string path, bool allVersions, CancellationToken cancellationToken)
    {
        var query = "path=" + Uri.EscapeDataString(path) + (allVersions ? "&allVersions=true" : "");
        using var request = Request(HttpMethod.Delete, registry, $"/v1/memory/{projectId}/files?{query}", accessToken);
        var result = await SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<MemoryDeleteAnswer>(TranscriptJson.Options) ?? throw new System.Text.Json.JsonException("Empty response."),
            cancellationToken);
        // A registry from before memory deletes has no such route, and answers without a problem.
        return result.Error == Describe(System.Net.HttpStatusCode.NotFound) || result.Error == Describe(System.Net.HttpStatusCode.MethodNotAllowed)
            ? ApiResult<MemoryDeleteAnswer>.Fail(ApiCompatibility.TooOld(RegistryCapability.MemoryDelete))
            : result;
    }

    private const string MemoryPathTakenType = "https://protostar.dev/problems/memory-path-taken";

    /// <inheritdoc />
    public async Task<ApiResult<MemoryMoveAnswer>> MoveMemoryFileAsync(
        Uri registry, string accessToken, Guid id, string project, string? path, bool merge, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, $"/v1/memories/{id}/move", accessToken);
        request.Content = JsonContent.Create(new { project, path, merge }, options: TranscriptJson.Options);
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
                return await ReadAsync<MemoryMoveAnswer>(response, cancellationToken) is { } moved
                    ? ApiResult<MemoryMoveAnswer>.Success(moved)
                    : ApiResult<MemoryMoveAnswer>.Fail("Empty response.");

            var problem = await ReadAsync<ProblemResponse>(response, cancellationToken);
            var reason = problem?.Title ?? problem?.Detail ?? Describe(response.StatusCode);
            return response.StatusCode switch
            {
                System.Net.HttpStatusCode.Conflict when problem?.Type == MemoryPathTakenType =>
                    ApiResult<MemoryMoveAnswer>.Success(new MemoryMoveAnswer { TakenBy = problem.Id, Reason = reason }),
                System.Net.HttpStatusCode.NotFound when problem?.Type is UnknownProjectType or UnknownMemoryFileType => ApiResult<MemoryMoveAnswer>.UnknownMemory(reason),
                // A registry from before memory moves has no such route, and answers without a problem.
                System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed => ApiResult<MemoryMoveAnswer>.Fail(ApiCompatibility.TooOld(RegistryCapability.MemoryMove)),
                System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict => ApiResult<MemoryMoveAnswer>.RefusedRequest(reason),
                _ => ApiResult<MemoryMoveAnswer>.Fail(reason),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, request.RequestUri!);
            return ApiResult<MemoryMoveAnswer>.Fail($"Could not reach the registry: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<ApiResult<IReadOnlyList<MemoryRelationAnswer>>> GetMemoryRelationsAsync(
        Uri registry, string accessToken, Guid projectId, IReadOnlyList<MemoryRelationQuestion> files, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, "/v1/memories/relations", accessToken);
        request.Content = JsonContent.Create(
            new { projectId, files = files.Select(f => new { path = f.Path, baseVersion = f.BaseVersion, id = f.Id }) },
            options: TranscriptJson.Options);
        return await SendAsync<IReadOnlyList<MemoryRelationAnswer>>(
            request,
            async response =>
            {
                var answered = (await response.Content.ReadFromJsonAsync<RelationsResponse>(TranscriptJson.Options, cancellationToken))?.Files;
                // One answer per copy, in the order asked; anything else cannot be read against the copies.
                return answered is { } list && list.Count == files.Count && list.Select(a => a.Path).SequenceEqual(files.Select(f => f.Path), StringComparer.Ordinal)
                    ? list
                    : throw new System.Text.Json.JsonException("The relations did not answer the copies asked.");
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ApiResult<string>> GetMemoryTemplateAsync(Uri registry, string accessToken, string path, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, $"/v1/memories/template?path={Uri.EscapeDataString(path)}", accessToken);
        return await SendAsync(
            request,
            async response => (await response.Content.ReadFromJsonAsync<TemplateResponse>(TranscriptJson.Options, cancellationToken))?.Text
                ?? throw new System.Text.Json.JsonException("No text in the template."),
            cancellationToken);
    }

    private sealed record RelationsResponse
    {
        [System.Text.Json.Serialization.JsonPropertyName("files")] public List<MemoryRelationAnswer>? Files { get; init; }
    }

    private sealed record TemplateResponse
    {
        [System.Text.Json.Serialization.JsonPropertyName("text")] public string? Text { get; init; }
    }

    private sealed record WriteResponse
    {
        [System.Text.Json.Serialization.JsonPropertyName("version")] public int Version { get; init; }
        [System.Text.Json.Serialization.JsonPropertyName("change")] public string? Change { get; init; }
        [System.Text.Json.Serialization.JsonPropertyName("id")] public Guid? Id { get; init; }
    }
}
