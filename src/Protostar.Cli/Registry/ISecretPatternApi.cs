using System.Text.Json.Serialization;

namespace Protostar.Cli.Registry;

/// <summary>The registry's secret patterns (<c>GET /v1/secret-patterns</c>, capability <c>secret-patterns</c>).</summary>
internal interface ISecretPatternApi
{
    /// <summary>The patterns the registry holds values back with, in the order they run.</summary>
    /// <remarks>Used only when <c>/v1/meta</c> lists <c>secret-patterns</c>; callers check that first.</remarks>
    Task<ApiResult<ServedSecretPatterns>> GetSecretPatternsAsync(Uri registry, string accessToken, CancellationToken cancellationToken);
}

/// <summary>The answer of <c>GET /v1/secret-patterns</c>.</summary>
internal sealed record ServedSecretPatterns
{
    /// <summary>Names the set; it changes whenever a pattern does.</summary>
    [JsonPropertyName("version")] public string? Version { get; init; }

    /// <summary>The longest one pattern may spend on one text, in milliseconds.</summary>
    [JsonPropertyName("matchTimeoutMilliseconds")] public int? MatchTimeoutMilliseconds { get; init; }

    /// <summary>The patterns, in the order they run.</summary>
    [JsonPropertyName("patterns")] public IReadOnlyList<ServedSecretPattern>? Patterns { get; init; }
}

/// <summary>One served secret pattern.</summary>
internal sealed record ServedSecretPattern
{
    /// <summary>The type its marker names, such as <c>github-token</c>.</summary>
    [JsonPropertyName("type")] public string? Type { get; init; }

    /// <summary>The .NET regular expression.</summary>
    [JsonPropertyName("regex")] public string? Regex { get; init; }

    /// <summary>Its <c>RegexOptions</c>, by their .NET names.</summary>
    [JsonPropertyName("options")] public IReadOnlyList<string>? Options { get; init; }

    /// <summary>The named group that is the secret; <c>null</c> when the whole match is.</summary>
    [JsonPropertyName("secretGroup")] public string? SecretGroup { get; init; }
}
