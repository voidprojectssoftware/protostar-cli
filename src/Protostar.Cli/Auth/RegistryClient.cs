using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Auth;

/// <summary>
/// Thin HTTP client for the registry's metadata endpoint. The OAuth/OIDC mechanics (authorize,
/// token, userinfo, refresh) are handled by OidcClient against the discovery document; this client
/// only covers the protostar-specific <c>/v1/meta</c> compatibility check. The
/// registry must present a certificate this machine trusts, or the key remembered for it (<see cref="RegistryConnections"/>).
/// </summary>
internal sealed class RegistryClient(Uri registry) : IDisposable
{
    // Part of sign-in, which, like the OIDC calls around it, is not traced: only RegistryApi's client propagates (ADR 0006).
    // A registry waking up (registry ADR 0015) is asked again once, so the timeout leaves room for both.
    private readonly HttpClient _http = new(new RegistryWakeUp(RegistryConnections.Untraced())) { BaseAddress = registry, Timeout = TimeSpan.FromSeconds(60) };

    public Uri Registry { get; } = registry;

    public async Task<RegistryMeta?> GetMetaAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync("/v1/meta", cancellationToken);
        return response.IsSuccessStatusCode
            ? await ReadJsonAsync<RegistryMeta>(response, cancellationToken)
            : null;
    }

    // Parses a JSON body, returning default when the response isn't JSON (e.g. an HTML error page
    // from pointing at the wrong URL) instead of throwing a cryptic parser exception.
    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType is not "application/json")
            return default;

        try
        {
            return await response.Content.ReadFromJsonAsync<T>(AuthJson.Default, cancellationToken);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public void Dispose() => _http.Dispose();
}

internal static class AuthJson
{
    public static readonly JsonSerializerOptions Default = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

internal sealed record RegistryMeta
{
    [JsonPropertyName("service")] public string? Service { get; init; }
    [JsonPropertyName("version")] public string? Version { get; init; }
    [JsonPropertyName("apiMajors")] public int[]? ApiMajors { get; init; }

    /// <summary>The features this registry serves within its API major, by name; <c>null</c> from a registry too old to list them, which this CLI refuses (cli#372).</summary>
    [JsonPropertyName("capabilities")] public string[]? Capabilities { get; init; }

    /// <summary>The registry's own bounds (capability <c>meta-limits</c>); a value it leaves out gets <see cref="Registry.RegistryLimits.Fallback"/>.</summary>
    [JsonPropertyName("limits")] public RegistryMetaLimits? Limits { get; init; }
}

/// <summary>The <c>limits</c> of <c>/v1/meta</c>, as the registry sends them; a value it leaves out is <c>null</c>.</summary>
internal sealed record RegistryMetaLimits
{
    [JsonPropertyName("memoryFileBytes")] public int? MemoryFileBytes { get; init; }
    [JsonPropertyName("memoryFilesPerRequest")] public int? MemoryFilesPerRequest { get; init; }
    [JsonPropertyName("memoryRequestBytes")] public long? MemoryRequestBytes { get; init; }
    [JsonPropertyName("memoryPathLength")] public int? MemoryPathLength { get; init; }
    [JsonPropertyName("transcriptKeyPrefixMinLength")] public int? TranscriptKeyPrefixMinLength { get; init; }

    /// <summary>The largest transcript chunk the registry takes, as sent (compressed), since registry#254.</summary>
    [JsonPropertyName("transcriptChunkBytes")] public long? TranscriptChunkBytes { get; init; }

    /// <summary>The largest skill push body (multipart) the registry takes, since registry#254.</summary>
    [JsonPropertyName("skillRequestBytes")] public long? SkillRequestBytes { get; init; }

    /// <summary>The largest configuration, snapshot or diff request body the registry takes, since registry#254.</summary>
    [JsonPropertyName("configurationRequestBytes")] public long? ConfigurationRequestBytes { get; init; }
}
