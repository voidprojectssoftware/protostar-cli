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
}

/// <summary>One source's last apply.</summary>
/// <param name="Name">The source as people know it, such as the machine's name.</param>
/// <param name="Version">The source's version applied.</param>
/// <param name="AppliedAt">When.</param>
/// <param name="Entries">Each entry this machine holds as the source had it, by key.</param>
internal sealed record ConfigLedgerSource(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("appliedAt")] DateTimeOffset AppliedAt,
    [property: JsonPropertyName("entries")] IReadOnlyDictionary<string, ConfigLedgerEntry> Entries);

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
    public bool Record(Uri registry, string configDir, string source, ConfigLedgerSource record)
    {
        try
        {
            var ledger = Load();
            ledger[Key(registry, configDir, source)] = record;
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

    // The registry, the harness folder written into, and the source, such as machine:ID.
    private static string Key(Uri registry, string configDir, string source) =>
        $"{RegistryEndpoint.CredentialKey(registry)}|{Path.TrimEndingDirectorySeparator(Path.GetFullPath(configDir))}|{source}";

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
