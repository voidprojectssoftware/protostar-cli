using System.Text.Json;
using System.Text.Json.Serialization;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Sync;

/// <summary>A skill or agent version this machine was offered by <c>sync</c> and the person said no to (cli#316).</summary>
/// <param name="Kind"><see cref="ClusterItemKind.Skill"/> or <see cref="ClusterItemKind.Agent"/>.</param>
/// <param name="Name">The registry's name for it.</param>
/// <param name="ProjectId">Its project; <c>null</c> for a personal one.</param>
/// <param name="Version">The registry version that was declined; a later one is asked about again.</param>
/// <param name="DeclinedAt">When the person said no; <c>null</c> in a record that does not say.</param>
internal sealed record DeclinedItem(ClusterItemKind Kind, string Name, Guid? ProjectId, int Version, DateTimeOffset? DeclinedAt = null);

/// <summary>Remembers, per registry, the new items this machine declined, so <c>sync</c> does not ask about them again (cli#316).</summary>
/// <remarks>
/// One of the sync ledgers, beside the skill and agent ledgers: those are keyed by a folder or file on this machine, and a
/// declined item has neither. An item stays declined until the registry has a later version of it, or until it is installed
/// here (<c>protostar skills pull NAME</c> or <c>protostar agents pull NAME</c>), when the record is dropped.
/// </remarks>
internal interface IDeclineLedger
{
    /// <summary>Every item declined on this machine for <paramref name="registry"/>; empty when there is no record.</summary>
    /// <remarks>Never throws: a missing, unreadable or older file reads as nothing declined, so the items are asked about again.</remarks>
    IReadOnlyList<DeclinedItem> Entries(Uri registry);

    /// <summary>Records <paramref name="items"/> as declined, each replacing any earlier record of the same item.</summary>
    /// <remarks>Never throws: a ledger that cannot be written only means the next sync asks again.</remarks>
    void Record(Uri registry, IEnumerable<DeclinedItem> items);

    /// <summary>Drops the records of <paramref name="items"/>, matched by kind, name and project.</summary>
    /// <remarks>Never throws, like <see cref="Record"/>.</remarks>
    void Forget(Uri registry, IEnumerable<DeclinedItem> items);
}

/// <summary>Production <see cref="IDeclineLedger"/>: a JSON file at <c>~/.protostar/declined.json</c>, written as the other ledgers are.</summary>
internal sealed class DeclineLedger : IDeclineLedger
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static string FilePath => Path.Combine(ProtostarPaths.ConfigDir(), "declined.json");

    /// <inheritdoc />
    public IReadOnlyList<DeclinedItem> Entries(Uri registry) =>
        Load().TryGetValue(RegistryEndpoint.CredentialKey(registry), out var items) ? items : Array.Empty<DeclinedItem>();

    /// <inheritdoc />
    public void Record(Uri registry, IEnumerable<DeclinedItem> items)
    {
        var added = items.ToList();
        if (added.Count > 0)
            Change(registry, list => [.. list.Where(d => !added.Any(a => Same(a, d))), .. added]);
    }

    /// <inheritdoc />
    public void Forget(Uri registry, IEnumerable<DeclinedItem> items)
    {
        var gone = items.ToList();
        if (gone.Count > 0)
            Change(registry, list => [.. list.Where(d => !gone.Any(g => Same(g, d)))]);
    }

    /// <summary>Whether two records name the same item, whatever their versions.</summary>
    internal static bool Same(DeclinedItem a, DeclinedItem b) =>
        a.Kind == b.Kind && a.ProjectId == b.ProjectId && string.Equals(a.Name, b.Name, StringComparison.Ordinal);

    private static void Change(Uri registry, Func<List<DeclinedItem>, List<DeclinedItem>> change)
    {
        try
        {
            var ledger = Load();
            var key = RegistryEndpoint.CredentialKey(registry);
            var items = change(ledger.TryGetValue(key, out var list) ? list : new List<DeclinedItem>());
            if (items.Count == 0)
                ledger.Remove(key);
            else
                ledger[key] = items;

            Directory.CreateDirectory(ProtostarPaths.ConfigDir());
            var temp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(ledger, Options));
            FileRetry.Replace(temp, FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: see the interface remarks.
        }
    }

    private static Dictionary<string, List<DeclinedItem>> Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var ledger = JsonSerializer.Deserialize<Dictionary<string, List<DeclinedItem>?>>(File.ReadAllText(FilePath), Options) ?? [];
                // A record with no name, or of a kind sync never offers, is dropped rather than failing the whole file.
                return ledger.ToDictionary(
                    p => p.Key,
                    p => (p.Value ?? []).Where(d => d is { Name: not null, Kind: ClusterItemKind.Skill or ClusterItemKind.Agent }).ToList(),
                    StringComparer.Ordinal);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            // A missing, corrupt, or unreadable ledger only means the items are asked about again.
        }

        return [];
    }
}
