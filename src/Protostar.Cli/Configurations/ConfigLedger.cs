using System.Text.Json;
using System.Text.Json.Serialization;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Configurations;

/// <summary>What this machine wrote when it last applied each source's setup: <c>~/.protostar/config-ledger.json</c>.</summary>
/// <remarks>
/// <para>
/// A record of this machine's own writes (ADR 0007's line: the ledger is the machine's, the diff is the registry's). It is what
/// tells "changed here since the last pull" from "came from the source", which the registry cannot know, since it never sees
/// this machine's files between pushes.
/// </para>
/// <para>
/// One record per registry, harness folder and source. A missing or unreadable ledger is an empty one: every entry then
/// looks never applied, so nothing is removed and nothing is called a conflict, and the preview still shows every change.
/// </para>
/// </remarks>
internal interface IConfigLedger
{
    /// <summary>What was applied from <paramref name="source"/> into <paramref name="configDir"/>; <c>null</c> when nothing was.</summary>
    ConfigLedgerSource? Get(Uri registry, string configDir, string source);

    /// <summary>Replaces the record of <paramref name="source"/>. Best effort: a ledger that cannot be written is left as it was.</summary>
    /// <returns>Whether it was written.</returns>
    bool Record(Uri registry, string configDir, string source, ConfigLedgerSource record);

    /// <summary>Every source applied into <paramref name="configDir"/>, from any registry, by its ledger key.</summary>
    /// <remarks>What <c>configs secrets</c> reads: it works on this machine alone, so it asks no registry which sources there are.</remarks>
    IReadOnlyDictionary<string, ConfigLedgerSource> InFolder(string configDir);

    /// <summary>The newest apply of another machine's settings or a named configuration into <paramref name="configDir"/> from <paramref name="registry"/>; <c>null</c> when there was none.</summary>
    /// <remarks>What <c>status</c> reads for its Setup row (cli#329): this machine alone, no registry asked. This machine's own push record is not an apply.</remarks>
    ConfigApplied? LastApplied(Uri registry, string configDir);

    /// <summary>Replaces the record under a key <see cref="InFolder"/> gave. Best effort, as <see cref="Record(Uri, string, string, ConfigLedgerSource)"/>.</summary>
    bool Record(string key, ConfigLedgerSource record);

    /// <summary>The fingerprint of the setup in <paramref name="configDir"/> when it was last backed up to <paramref name="registry"/>; <c>null</c> when it never was.</summary>
    /// <remarks>What the <c>SessionEnd</c> hook compares with, in process, to decide whether to start a backup (registry ADR 0004).</remarks>
    string? Pushed(Uri registry, string configDir);

    /// <summary>Records that the setup with <paramref name="fingerprint"/> is the registry's snapshot as version <paramref name="version"/>. Best effort, as <see cref="Record(Uri, string, string, ConfigLedgerSource)"/>.</summary>
    /// <param name="registry">The registry backed up to.</param>
    /// <param name="configDir">The harness folder.</param>
    /// <param name="fingerprint">The fingerprint with the built-in secret patterns.</param>
    /// <param name="version">The snapshot version.</param>
    /// <param name="served">The fingerprint with the registry's own patterns, when the push used them; <c>null</c> otherwise.</param>
    void RecordPushed(Uri registry, string configDir, string fingerprint, int version, ServedFingerprint? served = null);
}

/// <summary>One source's last apply.</summary>
/// <param name="Name">The source as people know it, such as the machine's name.</param>
/// <param name="Version">The source's version applied.</param>
/// <param name="AppliedAt">When.</param>
/// <param name="Entries">Each entry this machine holds as the source had it, by key.</param>
/// <param name="Fingerprint">Only in the record of this machine's own push: <see cref="IConfigLedger.Pushed"/>.</param>
internal sealed record ConfigLedgerSource(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("appliedAt")] DateTimeOffset AppliedAt,
    [property: JsonPropertyName("entries")] IReadOnlyDictionary<string, ConfigLedgerEntry> Entries,
    [property: JsonPropertyName("fingerprint"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Fingerprint = null)
{
    /// <summary>The values the source held back (names, never values), for <c>configs secrets</c>; empty in a ledger written before <c>configs secrets</c> existed, until the next pull.</summary>
    [JsonPropertyName("heldBack")]
    public IReadOnlyList<HeldBackSecret> HeldBack { get; init; } = [];

    /// <summary>Only in the record of this machine's own push to a registry that served its secret patterns: the fingerprint as that push built it.</summary>
    /// <remarks><see cref="Fingerprint"/> stays the built-in patterns' one, which a check without the registry's patterns compares (protostar-cli#363).</remarks>
    [JsonPropertyName("served"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ServedFingerprint? Served { get; init; }
}

/// <summary>The newest apply into a harness folder, as <see cref="IConfigLedger.LastApplied"/> found it.</summary>
/// <param name="Name">The source as people know it: the machine's or the configuration's name.</param>
/// <param name="Kind"><c>machine</c> for another machine's settings, <c>configuration</c> for a named configuration.</param>
/// <param name="AppliedAt">When it was applied here.</param>
internal sealed record ConfigApplied(string Name, string Kind, DateTimeOffset AppliedAt)
{
    /// <summary>The kind of a source by its ledger key (<c>machine:ID</c> or <c>configuration:ID</c>).</summary>
    public static string KindOf(string source) => source.StartsWith("configuration:", StringComparison.Ordinal) ? "configuration" : "machine";
}

/// <summary>A setup's fingerprint built with a registry's own secret patterns (protostar-cli#363).</summary>
/// <param name="Fingerprint">The fingerprint, as <see cref="ConfigLedgerSource.Fingerprint"/> but with the registry's patterns.</param>
/// <param name="Patterns">The version of the registry's set it was built with (<see cref="SecretMatcher.Version"/>); empty when the registry named none.</param>
internal sealed record ServedFingerprint(
    [property: JsonPropertyName("fingerprint")] string Fingerprint,
    [property: JsonPropertyName("patterns")] string Patterns);

/// <summary>A value a source held back, by name and place: what <c>configs secrets</c> may ask for, or must say it cannot fill.</summary>
/// <param name="Key">The entry key, such as <c>mcp/github</c> or <c>settings/env/EDITOR</c>.</param>
/// <param name="Place">Where the value goes: <see cref="SecretPlace"/> as its JSON name.</param>
/// <param name="Name">For an <c>env</c> or header value, its name; <c>null</c> for a value held back by a pattern.</param>
/// <param name="SecretType">For a value held back by a pattern (a whole file, or a string inside an entry), the pattern's type.</param>
/// <param name="Folder">For a local-scope MCP server, this machine's checkout the pull wrote it in; never sent anywhere.</param>
internal sealed record HeldBackSecret(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("place")] SecretPlace Place,
    [property: JsonPropertyName("name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonPropertyName("secretType"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SecretType = null,
    [property: JsonPropertyName("folder"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Folder = null);

/// <summary>Where a held-back value goes on this machine.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SecretPlace>))]
internal enum SecretPlace
{
    /// <summary>The <c>env</c> block of <c>settings.json</c>.</summary>
    [JsonStringEnumMemberName("settingsEnv")]
    SettingsEnv,

    /// <summary>An MCP server's <c>env</c>.</summary>
    [JsonStringEnumMemberName("mcpEnv")]
    McpEnv,

    /// <summary>An MCP server's <c>headers</c>.</summary>
    [JsonStringEnumMemberName("mcpHeader")]
    McpHeader,

    /// <summary>Found by a secret pattern: a script held back whole, or a string inside an entry. Cannot be filled in.</summary>
    [JsonStringEnumMemberName("entry")]
    Entry,
}

/// <summary>One entry as it was after the last apply.</summary>
/// <param name="Local">The hash of the entry on this machine just after the apply (<see cref="ConfigApply.EntryHash"/>).</param>
/// <param name="Source">The hash of the source's entry then.</param>
/// <param name="Written">Whether the apply wrote it, rather than finding it already the same: only an entry an apply wrote is removed when the source drops it.</param>
internal sealed record ConfigLedgerEntry(
    [property: JsonPropertyName("local")] string Local,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("written")] bool Written);

/// <summary>Production <see cref="IConfigLedger"/>, written as the other ledgers are: a temporary file moved into place.</summary>
internal sealed class ConfigLedger : IConfigLedger
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static string LedgerPath => Path.Combine(ProtostarPaths.ConfigDir(), "config-ledger.json");

    /// <inheritdoc />
    public ConfigLedgerSource? Get(Uri registry, string configDir, string source) =>
        Load().TryGetValue(Key(registry, configDir, source), out var record) ? record : null;

    /// <inheritdoc />
    public bool Record(Uri registry, string configDir, string source, ConfigLedgerSource record) =>
        Record(Key(registry, configDir, source), record);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, ConfigLedgerSource> InFolder(string configDir)
    {
        var folder = $"|{Folder(configDir)}|";
        // This machine's own push record is not a source applied here.
        return Load().Where(p => p.Key.Contains(folder, StringComparison.Ordinal) && p.Value.Fingerprint is null).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public ConfigApplied? LastApplied(Uri registry, string configDir)
    {
        var prefix = $"{RegistryEndpoint.CredentialKey(registry)}|{Folder(configDir)}|";
        return Load()
            .Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal) && p.Key != prefix + PushSource && p.Value.Fingerprint is null)
            .OrderByDescending(p => p.Value.AppliedAt)
            .Select(p => new ConfigApplied(p.Value.Name, ConfigApplied.KindOf(p.Key[prefix.Length..]), p.Value.AppliedAt))
            .FirstOrDefault();
    }

    /// <inheritdoc />
    public bool Record(string key, ConfigLedgerSource record)
    {
        try
        {
            var ledger = Load();
            ledger[key] = record;
            Directory.CreateDirectory(ProtostarPaths.ConfigDir());
            var temp = LedgerPath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(ledger, Options));
            FileRetry.Replace(temp, LedgerPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public string? Pushed(Uri registry, string configDir) => Get(registry, configDir, PushSource)?.Fingerprint;

    /// <inheritdoc />
    public void RecordPushed(Uri registry, string configDir, string fingerprint, int version, ServedFingerprint? served = null) =>
        Record(registry, configDir, PushSource, new ConfigLedgerSource("this machine", version, DateTimeOffset.UtcNow, new Dictionary<string, ConfigLedgerEntry>(), fingerprint) { Served = served });

    // Beside the machine:ID records of what was applied, in the same file, so an older CLI reads the file as it did and skips it.
    internal const string PushSource = "push";

    // The registry, the harness folder written into, and the source, such as machine:ID.
    private static string Key(Uri registry, string configDir, string source) =>
        $"{RegistryEndpoint.CredentialKey(registry)}|{Folder(configDir)}|{source}";

    private static string Folder(string configDir) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(configDir));

    private static Dictionary<string, ConfigLedgerSource> Load()
    {
        try
        {
            if (File.Exists(LedgerPath))
                return JsonSerializer.Deserialize<Dictionary<string, ConfigLedgerSource>>(File.ReadAllText(LedgerPath)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // See the interface remarks: an unreadable ledger is an empty one.
        }

        return [];
    }
}
