using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Protostar.Cli.Auth;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Configurations;

/// <summary>The secret patterns a push holds values back with: the registry's when it serves them, never fewer than the built-in ones.</summary>
/// <remarks>
/// <para>
/// A registry that lists <c>secret-patterns</c> owns the patterns (protostar-cli#224, registry ADR 0007): its set runs first, so a
/// value it flags is held back under the type it names. The built-in set (<see cref="SecretPatterns"/>) runs whenever the
/// registry's finds nothing, so nothing the CLI always held back is ever sent, whatever a registry serves.
/// </para>
/// <para>
/// <see cref="BuiltIn"/> is exactly <see cref="SecretPatterns.Find"/>, so a registry without the capability sees the same requests
/// as before. A served pattern that does not compile, or names an option this CLI does not know, is left out, not trusted.
/// </para>
/// </remarks>
internal sealed class SecretMatcher
{
    // The options a served pattern may name; anything else leaves that pattern out.
    private static readonly HashSet<string> KnownOptions =
    [
        nameof(RegexOptions.IgnoreCase), nameof(RegexOptions.Multiline), nameof(RegexOptions.ExplicitCapture), nameof(RegexOptions.Singleline),
        nameof(RegexOptions.IgnorePatternWhitespace), nameof(RegexOptions.CultureInvariant),
    ];

    private const int DefaultTimeoutMilliseconds = 5_000;
    private const int LongestTimeoutMilliseconds = 60_000;

    private readonly IReadOnlyList<(string Type, Regex Regex, string? Group)> _served;

    private SecretMatcher(string? version, IReadOnlyList<(string Type, Regex Regex, string? Group)> served)
    {
        Version = version;
        _served = served;
    }

    /// <summary>The built-in patterns alone, for a registry that does not serve its own.</summary>
    public static SecretMatcher BuiltIn { get; } = new(null, []);

    /// <summary>The version of the registry's set in use; <c>null</c> for <see cref="BuiltIn"/>.</summary>
    public string? Version { get; }

    /// <summary>How many of the registry's patterns are in use.</summary>
    public int ServedCount => _served.Count;

    /// <summary>The types of secret found in <paramref name="text"/>, each once; empty when it holds none.</summary>
    /// <remarks>The registry's patterns first; when they find nothing, the built-in ones.</remarks>
    public IReadOnlyList<string> Find(string text)
    {
        if (_served.Count > 0 && SecretPatterns.Run(_served, text) is { Count: > 0 } found)
            return found;
        return SecretPatterns.Find(text);
    }

    /// <summary>The matcher for the set a registry served.</summary>
    public static SecretMatcher FromServed(ServedSecretPatterns served)
    {
        var timeout = TimeSpan.FromMilliseconds(served.MatchTimeoutMilliseconds is int ms and > 0 ? Math.Min(ms, LongestTimeoutMilliseconds) : DefaultTimeoutMilliseconds);
        var compiled = new List<(string, Regex, string?)>();
        foreach (var pattern in served.Patterns ?? [])
        {
            if (pattern is not { Type: { Length: > 0 } type, Regex: { Length: > 0 } source })
                continue;
            if ((pattern.Options ?? []).Any(o => !KnownOptions.Contains(o)))
                continue;

            var options = (pattern.Options ?? []).Aggregate(RegexOptions.None, (all, o) => all | Enum.Parse<RegexOptions>(o));
            Regex regex;
            try
            {
                regex = new Regex(source, options, timeout);
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (pattern.SecretGroup is { } group && !regex.GetGroupNames().Contains(group))
                continue;
            compiled.Add((type, regex, pattern.SecretGroup));
        }

        return new SecretMatcher(served.Version, compiled);
    }
}

/// <summary>Finds the secret patterns a push to a registry holds values back with.</summary>
internal interface ISecretPatternSource
{
    /// <summary>The patterns for <paramref name="registry"/>: its own where it lists <c>secret-patterns</c>, else <see cref="SecretMatcher.BuiltIn"/>.</summary>
    /// <param name="registry">The registry the push goes to.</param>
    /// <param name="accessToken">The caller's token; a read-only one may ask.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    Task<SecretMatcher> ForAsync(Uri registry, string accessToken, CancellationToken cancellationToken);

    /// <summary>The registry's own patterns when this process has already read them; <c>null</c> otherwise. Never asks the registry.</summary>
    /// <remarks>
    /// For the checks that run without a request (the <c>SessionEnd</c> hook's, <c>status</c>, the unchanged-setup shortcut): they
    /// use the registry's patterns only when they are already in hand, and the built-in ones otherwise (protostar-cli#363).
    /// </remarks>
    /// <param name="registry">The registry the setup is backed up to.</param>
    SecretMatcher? Cached(Uri registry);
}

/// <summary>Production <see cref="ISecretPatternSource"/>.</summary>
/// <remarks>
/// Kept as <c>/v1/meta</c> is (<see cref="RegistryCapabilities"/>): read once per registry per process, and a failed read is not
/// kept, so the next push asks again. A registry that lists the capability but cannot answer gets <see cref="SecretMatcher.BuiltIn"/>,
/// which holds back what the CLI always did; the registry checks again on arrival and refuses what that misses.
/// </remarks>
internal sealed class RegistrySecretPatterns : ISecretPatternSource
{
    private readonly IRegistryCapabilities _capabilities;
    private readonly ISecretPatternApi _api;
    private readonly ConcurrentDictionary<Uri, SecretMatcher> _served = new();

    public RegistrySecretPatterns(IRegistryCapabilities capabilities, ISecretPatternApi api)
    {
        _capabilities = capabilities;
        _api = api;
    }

    /// <inheritdoc />
    public async Task<SecretMatcher> ForAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        if (_served.TryGetValue(registry, out var known))
            return known;

        var check = await _capabilities.RequireAsync(registry, cancellationToken);
        if (check.Supports(RegistryCapability.SecretPatterns) != CapabilitySupport.Listed)
            return SecretMatcher.BuiltIn;

        var served = await _api.GetSecretPatternsAsync(registry, accessToken, cancellationToken);
        if (!served.Ok || served.Value is null)
            return SecretMatcher.BuiltIn;

        var matcher = SecretMatcher.FromServed(served.Value);
        _served[registry] = matcher;
        return matcher;
    }

    /// <inheritdoc />
    public SecretMatcher? Cached(Uri registry) => _served.TryGetValue(registry, out var known) ? known : null;
}

/// <summary>An <see cref="ISecretPatternSource"/> that never asks a registry: the built-in patterns alone.</summary>
internal sealed class BuiltInSecretPatterns : ISecretPatternSource
{
    private BuiltInSecretPatterns()
    {
    }

    /// <summary>The one instance.</summary>
    public static BuiltInSecretPatterns Instance { get; } = new();

    /// <inheritdoc />
    public Task<SecretMatcher> ForAsync(Uri registry, string accessToken, CancellationToken cancellationToken) => Task.FromResult(SecretMatcher.BuiltIn);

    /// <inheritdoc />
    public SecretMatcher? Cached(Uri registry) => null;
}
