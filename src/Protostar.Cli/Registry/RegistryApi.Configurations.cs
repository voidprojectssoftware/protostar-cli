using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Registry;

internal sealed partial class RegistryApi : IConfigurationApi
{
    private const string ClaudeCode = "claude-code";

    /// <inheritdoc />
    public async Task<ConfigReply<SnapshotPushed>> PushSnapshotAsync(
        Uri registry, string accessToken, Guid machineId, JsonObject document, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, "/v1/snapshots", accessToken);
        request.Content = JsonContent.Create(new JsonObject { ["machineId"] = machineId, ["harness"] = document["harness"]?.DeepClone(), ["document"] = document });
        return await SendConfigAsync(request, ReadConfigAsync<SnapshotPushed>, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigReply<IReadOnlyList<RemoteSnapshot>>> ListSnapshotsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, "/v1/snapshots", accessToken);
        return await SendConfigAsync(request, async (r, c) => (IReadOnlyList<RemoteSnapshot>)(await ReadConfigAsync<SnapshotList>(r, c)).Snapshots, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigReply<SnapshotContent>> GetSnapshotAsync(Uri registry, string accessToken, Guid machineId, int? version, CancellationToken cancellationToken)
    {
        var query = $"?harness={ClaudeCode}&redacted=true" + (version is { } v ? $"&version={v}" : "");
        using var request = Request(HttpMethod.Get, registry, $"/v1/snapshots/{machineId}/content{query}", accessToken);
        return await SendConfigAsync(request, ReadConfigAsync<SnapshotContent>, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigReply<ConfigDiff>> DiffAsync(Uri registry, string accessToken, JsonObject left, JsonObject right, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, "/v1/snapshots/diff", accessToken);
        request.Content = JsonContent.Create(new JsonObject { ["harness"] = ClaudeCode, ["left"] = left, ["right"] = right });
        return await SendConfigAsync(request, async (response, cancel) =>
        {
            var json = await ReadConfigAsync<JsonObject>(response, cancel);
            var diff = json.Deserialize<ConfigDiff>(TranscriptJson.Options) ?? throw new JsonException("Empty diff.");
            return diff with { Json = json };
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigReply<bool>> DeleteSnapshotAsync(Uri registry, string accessToken, Guid machineId, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Delete, registry, $"/v1/snapshots/{machineId}?harness={ClaudeCode}", accessToken);
        return await SendConfigAsync(request, (_, _) => Task.FromResult(true), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigReply<ConfigurationList>> ListConfigurationsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, registry, $"/v1/configurations?harness={ClaudeCode}", accessToken);
        return await SendConfigAsync(request, ReadConfigAsync<ConfigurationList>, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigReply<ConfigurationContent>> GetConfigurationAsync(
        Uri registry, string accessToken, string name, int? version, bool redacted, CancellationToken cancellationToken)
    {
        var query = $"?harness={ClaudeCode}&redacted={(redacted ? "true" : "false")}" + (version is { } v ? $"&version={v}" : "");
        using var request = Request(HttpMethod.Get, registry, $"/v1/configurations/{Uri.EscapeDataString(name)}/content{query}", accessToken);
        return await SendConfigAsync(request, ReadConfigAsync<ConfigurationContent>, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigReply<ConfigurationPushed>> PushConfigurationAsync(
        Uri registry, string accessToken, string name, int baseVersion, JsonObject? document, Guid? fromMachine, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, "/v1/configurations", accessToken);
        var body = new JsonObject { ["name"] = name, ["harness"] = ClaudeCode, ["baseVersion"] = baseVersion };
        if (document is not null)
            body["document"] = document;
        if (fromMachine is { } machine)
            body["fromMachine"] = new JsonObject { ["machineId"] = machine };
        request.Content = JsonContent.Create(body);
        return await SendConfigAsync(request, ReadConfigAsync<ConfigurationPushed>, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigReply<bool>> RenameConfigurationAsync(Uri registry, string accessToken, string name, string newName, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, registry, $"/v1/configurations/{Uri.EscapeDataString(name)}/rename?harness={ClaudeCode}", accessToken);
        request.Content = JsonContent.Create(new JsonObject { ["newName"] = newName });
        return await SendConfigAsync(request, (_, _) => Task.FromResult(true), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigReply<bool>> DeleteConfigurationAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Delete, registry, $"/v1/configurations/{Uri.EscapeDataString(name)}?harness={ClaudeCode}", accessToken);
        return await SendConfigAsync(request, (_, _) => Task.FromResult(true), cancellationToken);
    }

    private static async Task<T> ReadConfigAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync<T>(TranscriptJson.Options, cancellationToken) ?? throw new JsonException("Empty response.");

    // Its own send, as clusters have: a secret refusal carries the entries refused, which ApiResult has no place for.
    private async Task<ConfigReply<T>> SendConfigAsync<T>(
        HttpRequestMessage request, Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        try
        {
            if (await TooLargeAsync(request, cancellationToken) is { } tooLarge)
                return new ConfigReply<T>(default, tooLarge, false);

            using var response = await _http.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
                return new ConfigReply<T>(await read(response, cancellationToken), null, true);

            var problem = response.Content.Headers.ContentType?.MediaType == "application/problem+json"
                ? await response.Content.ReadFromJsonAsync<ConfigProblem>(TranscriptJson.Options, cancellationToken)
                : null;
            var refusal = new ConfigRefusal(problem?.Type, problem?.Title ?? Describe(response.StatusCode), problem?.Secrets)
            {
                CurrentVersion = problem?.CurrentVersion,
                RenamedTo = problem?.RenamedTo,
            };
            return new ConfigReply<T>(default, refusal, false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            RegistryEndpoint.NoteTimeout(ex, request.RequestUri!);
            return new ConfigReply<T>(default, null, false);
        }
    }

    // A body larger than the registry serves as its configurationRequestBytes (registry#254), refused before it is sent as the
    // registry would refuse it: a registry behind AWS Lambda takes about 4 MB (registry ADR 0015).
    private async Task<ConfigRefusal?> TooLargeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Content is null || request.RequestUri is null)
            return null;
        await request.Content.LoadIntoBufferAsync(cancellationToken);
        var most = Served(request.RequestUri).ConfigurationRequestBytes;
        return request.Content.Headers.ContentLength is { } length && length > most
            ? new ConfigRefusal(ConfigurationTooLargeType,
                $"This configuration is {SessionsPresenter.Bytes(length)} to send, more than this registry takes in one request ({SessionsPresenter.Bytes(most)}), so nothing was sent.",
                null)
            : null;
    }

    /// <summary>The registry's problem type for a configuration, snapshot or diff request over its limit (registry#254).</summary>
    internal const string ConfigurationTooLargeType = "https://protostar.dev/problems/configuration-too-large";

    private sealed record SnapshotList(IReadOnlyList<RemoteSnapshot> Snapshots);

    private sealed record ConfigProblem(string? Type, string? Title, IReadOnlyList<RefusedSecret>? Secrets, int? CurrentVersion, string? RenamedTo);
}
