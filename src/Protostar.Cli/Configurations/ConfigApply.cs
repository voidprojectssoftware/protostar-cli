using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Configurations;

/// <summary>What <c>configs pull</c> does with one entry.</summary>
internal enum ApplyStep
{
    /// <summary>Only the source has it: written here.</summary>
    Add,

    /// <summary>Both have it, different, and this machine has not changed it since the last pull: the source's is written.</summary>
    Change,

    /// <summary>An earlier pull of this source wrote it, this machine has not changed it since, and the source dropped it: removed.</summary>
    Remove,

    /// <summary>Changed here since the last pull of this source, and changed on the source too: written only with <c>--force</c>.</summary>
    Conflict,

    /// <summary>Changed or removed here since the last pull of this source, which has not changed it: this machine's stays.</summary>
    KeptHere,

    /// <summary>The source's value cannot be written: it held a secret this machine does not have, or the registry redacted it.</summary>
    NotWritten,
}

/// <summary>One entry of a pull's plan.</summary>
/// <param name="Key">The entry key.</param>
/// <param name="Kind">The entry kind.</param>
/// <param name="Step">What is done with it.</param>
/// <param name="Here">This machine's entry as the registry showed it (redacted, no file bytes); <c>null</c> when it has none.</param>
/// <param name="There">The source's entry, likewise.</param>
/// <param name="TextDiff">The registry's line diff from this machine's file to the source's, when it made one.</param>
/// <param name="Flags">Why the source's value is tied to its machine, from the registry: such an entry is written only when that is confirmed too.</param>
/// <param name="MissingSecrets">Values held back on the source that this machine does not have; the entry is written without them.</param>
/// <param name="Reason">For <see cref="ApplyStep.KeptHere"/> and <see cref="ApplyStep.NotWritten"/>, why.</param>
/// <param name="Write">What would be written or removed; <c>null</c> for an entry nothing can be written for.</param>
internal sealed record ApplyItem(
    string Key, string Kind, ApplyStep Step, JsonObject? Here, JsonObject? There, string? TextDiff, IReadOnlyList<string> Flags,
    IReadOnlyList<string> MissingSecrets, string? Reason, ConfigurationWrite? Write);

/// <summary>A pull's plan entry by entry, and the secret values the source has that this machine lacks.</summary>
/// <param name="Items">Every entry that would change, or that cannot, sorted by key.</param>
/// <param name="MissingSecrets">Every value held back on the source that this machine has no value for, for <c>configs secrets</c>.</param>
internal sealed record ApplyItems(IReadOnlyList<ApplyItem> Items, IReadOnlyList<string> MissingSecrets);

/// <summary>The rules of applying another machine's setup here (registry ADR 0004), around the registry's diff.</summary>
/// <remarks>
/// <para>
/// The registry says what differs (ADR 0007): <c>only-right</c> is on the source only, <c>only-left</c> here only, <c>changed</c>
/// on both. This adds the one rule only this machine can apply, from its ledger: whether an entry was changed here since this
/// machine last applied the source. A changed entry the ledger never saw is a plain change, shown in the preview; one
/// changed here and not on the source is kept; one changed on both is a conflict. An entry only here is removed only when an
/// earlier pull wrote it and it is as that pull left it.
/// </para>
/// <para>
/// It also turns the source's value into what this machine writes: <c>~</c> at the start of a path becomes this machine's
/// home, except in Markdown files and where Claude Code expands it itself (<see cref="KeepsHome"/>), and each held-back value
/// is filled from this machine's own entry at the same place. An MCP
/// server's <c>env</c> or <c>headers</c> value this machine lacks is left out and listed; any other held-back or redacted
/// value stops the entry from being written. No value from the registry fills a secret: it has none.
/// </para>
/// <para>
/// Marketplaces and plugins are only ever added (protostar-cli#217): a pull never uninstalls one, a plugin's differing version
/// is not a change (Claude Code installs the marketplace's current version), and a marketplace of the same name from another
/// source is listed as not written. A marketplace whose source is a local folder is flagged as tied to its machine.
/// </para>
/// </remarks>
internal static partial class ConfigApply
{
    /// <summary>The placeholder a printed command carries where this machine's secret value goes.</summary>
    public const string SecretPlaceholder = "<value on this machine>";

    private static readonly JsonSerializerOptions Canonical = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Plans the pull of <paramref name="source"/>.</summary>
    /// <param name="diff">The registry's diff with this machine as it is now on the left and the source on the right.</param>
    /// <param name="source">The source's entries by key, as the registry sent them (files with <c>content</c>).</param>
    /// <param name="here">This machine's entries by key, as a push builds them (values held back, home as <c>~</c>).</param>
    /// <param name="raw">This machine's entries by key as on disk, where its secret values are.</param>
    /// <param name="ledger">The last pull of this source here; <c>null</c> when there was none.</param>
    /// <param name="home">This machine's home folder.</param>
    /// <param name="sourceName">The source's name, for reasons.</param>
    /// <param name="patterns">The secret patterns <paramref name="here"/> was built with; <see cref="SecretMatcher.BuiltIn"/> when <c>null</c>.</param>
    public static ApplyItems Plan(
        ConfigDiff diff, IReadOnlyDictionary<string, JsonObject> source, IReadOnlyDictionary<string, JsonObject> here,
        IReadOnlyDictionary<string, HarnessConfigurationEntry> raw, ConfigLedgerSource? ledger, string home, string sourceName, SecretMatcher? patterns = null)
    {
        var items = new List<ApplyItem>();
        var secrets = new List<string>();

        foreach (var entry in diff.Entries.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            var record = ledger?.Entries.GetValueOrDefault(entry.Key);
            var flags = entry.MachineSpecific.Where(m => m.Side == "right").Select(m => m.Reason).ToList();
            ApplyItem Item(ApplyStep step, string? reason = null, ConfigurationWrite? write = null, IReadOnlyList<string>? missing = null) =>
                new(entry.Key, entry.Kind, step, entry.Left, entry.Right, entry.TextDiff, write is null || step == ApplyStep.Remove ? [] : flags, missing ?? [], reason, write);

            if (entry.Kind == "env")
            {
                // Names only: a value is never written from the registry, and this machine's is never removed.
                if (entry.Change == "only-right")
                    secrets.Add(entry.Key);
                continue;
            }

            if (entry.Kind is PluginEntries.MarketplaceKind or PluginEntries.PluginKind)
            {
                // Reinstalled through Claude Code, never removed or changed in place. A plugin's version is for information:
                // the one installed here is whatever its marketplace offered when it was installed. Claude Code keeps one
                // marketplace per name, so one this machine has from another source is shown, not replaced.
                if (entry.Change == "only-left" || (entry.Kind == PluginEntries.PluginKind && entry.Change == "changed"))
                    continue;
                if (entry.Change == "changed")
                {
                    items.Add(Item(ApplyStep.NotWritten, "this machine has a marketplace of that name from another source, and Claude Code keeps one per name"));
                    continue;
                }

                if (PluginEntries.LocalFolder(entry.Right?["value"]) is { } folder)
                    flags.Add($"a marketplace in a local folder, {folder}, which this machine may not have");
            }

            if (entry.Change == "only-left")
            {
                if (record is { Written: true } && here.TryGetValue(entry.Key, out var mine) && EntryHash(mine) == record.Local)
                {
                    var previous = raw.GetValueOrDefault(entry.Key)?.Value as JsonObject;
                    items.Add(Item(ApplyStep.Remove, write: new ConfigurationWrite(entry.Key, entry.Kind, null, Remove: true, Previous: previous)));
                }

                continue;
            }

            if (!source.TryGetValue(entry.Key, out var theirs))
                continue;

            var step = ApplyStep.Add;
            if (record is not null)
            {
                var localNow = here.TryGetValue(entry.Key, out var ours) ? EntryHash(ours) : null;
                if (localNow == record.Local && EntryHash(theirs) == record.Source)
                {
                    // Neither side changed since the last pull, which wrote what it could: the difference is a secret this
                    // machine still lacks, listed again, not written again.
                    secrets.AddRange(Build(entry.Key, entry.Kind, theirs, raw.GetValueOrDefault(entry.Key), home, sourceName).Missing);
                    continue;
                }

                if (localNow != record.Local)
                {
                    step = EntryHash(theirs) == record.Source ? ApplyStep.KeptHere : ApplyStep.Conflict;
                }
                else
                {
                    step = entry.Change == "only-right" ? ApplyStep.Add : ApplyStep.Change;
                }
            }
            else if (entry.Change == "changed")
            {
                step = ApplyStep.Change;
            }

            if (step == ApplyStep.KeptHere)
            {
                items.Add(Item(step, here.ContainsKey(entry.Key)
                    ? $"changed here since the last pull of {sourceName}, which has not changed it"
                    : $"removed here since the last pull of {sourceName}, which has not changed it"));
                continue;
            }

            var built = Build(entry.Key, entry.Kind, theirs, raw.GetValueOrDefault(entry.Key), home, sourceName);
            if (built.Problem is { } problem)
            {
                items.Add(Item(ApplyStep.NotWritten, problem));
                continue;
            }

            if (entry.Kind == PluginEntries.MarketplaceKind && PluginEntries.MarketplaceAdd(built.Write!.Value).Problem is { } cannot)
            {
                items.Add(Item(ApplyStep.NotWritten, cannot));
                continue;
            }

            secrets.AddRange(built.Missing);

            // What this machine would hold afterwards is what it holds now: the difference is only a secret the source
            // lacks and this machine keeps. Nothing to write.
            if (here.TryGetValue(entry.Key, out var current)
                && WrittenHashes("claude-code", home, [built.Write!], OperatingSystem.IsWindows(), patterns)[entry.Key] == EntryHash(current))
                continue;

            items.Add(Item(step, write: built.Write, missing: built.Missing));
        }

        // A plugin from a marketplace this pull adds only when that is confirmed is tied the same way: without it, it cannot install.
        var flaggedMarketplaces = items.Where(i => i.Kind == PluginEntries.MarketplaceKind && i.Write is not null && i.Flags.Count > 0)
            .Select(i => i.Key["marketplace/".Length..]).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is { Kind: PluginEntries.PluginKind, Write: not null } plugin && PluginEntries.MarketplaceOf(plugin.Key) is { } market && flaggedMarketplaces.Contains(market))
                items[i] = plugin with { Flags = [.. plugin.Flags, $"its marketplace, {market}, is in a local folder"] };
        }

        return new ApplyItems(items, secrets);
    }

    /// <summary>The hash an entry is compared by across pulls: its canonical JSON without file bytes, a held-back value as its name.</summary>
    /// <remarks>The same for an entry this machine built and for the registry's copy of it, so a ledger can compare either with either.</remarks>
    public static string EntryHash(JsonObject entry)
    {
        var copy = new JsonObject();
        foreach (var (name, value) in entry)
        {
            if (name is "content" or "size" || (name == "executable" && value is JsonValue v && v.TryGetValue<bool>(out var on) && !on))
                continue;
            copy[name] = name == "sha256" && value is JsonValue sha && sha.TryGetValue<string>(out var text) ? text.ToUpperInvariant() : Comparable(value);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Sorted(copy)!.ToJsonString(Canonical))));
    }

    /// <summary>The ledger record after a pull: what each of the source's entries is here now.</summary>
    /// <param name="name">The source's name.</param>
    /// <param name="version">The source's version applied.</param>
    /// <param name="appliedAt">When.</param>
    /// <param name="source">The source's entries by key.</param>
    /// <param name="here">This machine's entries by key before the pull.</param>
    /// <param name="written">For each entry the pull wrote, its hash as this machine now holds it.</param>
    /// <param name="previous">The record before the pull.</param>
    /// <remarks>
    /// An entry the pull wrote, or found the same, is recorded as it is now. One it left alone (kept here, a conflict without
    /// <c>--force</c>, not written) keeps its old record, so the next pull still knows it was changed here. An entry the source
    /// no longer has is forgotten.
    /// </remarks>
    public static ConfigLedgerSource Ledger(
        string name, int version, DateTimeOffset appliedAt, IReadOnlyDictionary<string, JsonObject> source, IReadOnlyDictionary<string, JsonObject> here,
        IReadOnlyDictionary<string, string> written, ConfigLedgerSource? previous)
    {
        var entries = new SortedDictionary<string, ConfigLedgerEntry>(StringComparer.Ordinal);
        foreach (var (key, theirs) in source)
        {
            if (theirs["kind"]?.GetValue<string>() == "env")
                continue;

            var sourceHash = EntryHash(theirs);
            var before = previous?.Entries.GetValueOrDefault(key);
            if (written.TryGetValue(key, out var now))
                entries[key] = new ConfigLedgerEntry(now, sourceHash, true);
            else if (here.TryGetValue(key, out var ours) && EntryHash(ours) == sourceHash)
                entries[key] = new ConfigLedgerEntry(sourceHash, sourceHash, before?.Written ?? false);
            else if (before is not null)
                entries[key] = before;
        }

        return new ConfigLedgerSource(name, version, appliedAt, entries);
    }

    /// <summary>The hash of each of <paramref name="writes"/> as this machine will hold it once written: built as a push builds it.</summary>
    /// <param name="harness">The harness id.</param>
    /// <param name="home">This machine's home folder.</param>
    /// <param name="writes">What was, or would be, written.</param>
    /// <param name="ignoreCase">Match the home folder ignoring case, as on Windows.</param>
    /// <param name="secrets">
    /// The patterns the push to the same registry holds values back with (protostar-cli#363), so the hash agrees with the one the
    /// registry's diff and the next pull compare; <see cref="SecretMatcher.BuiltIn"/> when <c>null</c>, as with no registry.
    /// </param>
    public static IReadOnlyDictionary<string, string> WrittenHashes(
        string harness, string home, IEnumerable<ConfigurationWrite> writes, bool ignoreCase, SecretMatcher? secrets = null)
    {
        var entries = writes.Where(w => !w.Remove)
            .Select(w => new HarnessConfigurationEntry(w.Key, w.Kind, w.Value?.DeepClone(), w.Content, w.Executable))
            .ToList();
        var document = ConfigurationDocument.Build(harness, new HarnessConfiguration(home, entries, []), ignoreCase, secrets: secrets);
        return Entries(JsonNode.Parse(document.Json)!.AsObject()).ToDictionary(p => p.Key, p => EntryHash(p.Value), StringComparer.Ordinal);
    }

    /// <summary>A document's entries by key.</summary>
    public static Dictionary<string, JsonObject> Entries(JsonObject document) =>
        (document["entries"] as JsonArray ?? []).OfType<JsonObject>()
            .ToDictionary(e => e["key"]!.GetValue<string>(), e => e, StringComparer.Ordinal);

    /// <summary><c>~</c> at the start of a path in <paramref name="text"/> made this machine's <paramref name="home"/>.</summary>
    /// <remarks>
    /// "The start of a path" is <c>~</c> followed by a separator or the end, at the start of the text or after a space, a quote,
    /// <c>=</c>, <c>:</c>, <c>,</c>, <c>;</c> or <c>(</c>: where a shell would expand it. A <c>~</c> inside a word is left.
    /// </remarks>
    public static string ExpandHome(string text, string home) =>
        HomeMark().Replace(text, _ => Path.TrimEndingDirectorySeparator(home));

    /// <summary>Whether an entry of <paramref name="kind"/> keeps <c>~/</c> as it is stored, for Claude Code to expand.</summary>
    /// <remarks>
    /// Settings and hooks: Claude Code reads <c>~/</c> in a permission rule itself, and runs a status line or hook command in a
    /// shell, which expands it. Kept, a setting reads the same on every machine, whoever its user is (council wave 5). Only
    /// <c>~/</c>: a Windows path stored as <c>~\</c> is still expanded, since a shell does not expand <c>~</c> before a
    /// backslash. Files, MCP servers and marketplaces are expanded whole: a server's command and arguments reach the program
    /// with no shell, and a script may quote the path.
    /// </remarks>
    public static bool KeepsHome(string kind) => kind is "setting" or "hook";

    // A value of an entry that keeps ~/ (KeepsHome): only ~\ is expanded.
    private static string ExpandBackslashHome(string text, string home) =>
        BackslashHomeMark().Replace(text, _ => Path.TrimEndingDirectorySeparator(home));

    [GeneratedRegex(@"(?<=^|[\s""'=:,;(])~(?=[/\\]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex HomeMark();

    [GeneratedRegex(@"(?<=^|[\s""'=:,;(])~(?=\\)", RegexOptions.CultureInvariant)]
    private static partial Regex BackslashHomeMark();

    private sealed record Built(ConfigurationWrite? Write, IReadOnlyList<string> Missing, string? Problem);

    // The source's entry as this machine writes it, or why it cannot be.
    private static Built Build(string key, string kind, JsonObject theirs, HarnessConfigurationEntry? mine, string home, string sourceName)
    {
        var previous = kind == LocalMcpServers.Kind ? mine?.Value as JsonObject : null;
        if (kind == "file")
        {
            if (IsHeldBack(theirs))
                return new Built(null, [], $"it holds a secret, so {sourceName} kept it whole; move the secret into an environment variable the script reads");
            var bytes = theirs["content"] is JsonValue c && c.TryGetValue<string>(out var base64) ? Convert.FromBase64String(base64) : [];
            if (Text(bytes) is { } text)
            {
                if (text.Contains("[redacted:", StringComparison.Ordinal))
                    return new Built(null, [], "the registry redacted part of it");
                if (!key.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                    bytes = Encoding.UTF8.GetBytes(ExpandHome(text, home));
            }

            var executable = theirs["executable"] is JsonValue x && x.TryGetValue<bool>(out var on) && on;
            return new Built(new ConfigurationWrite(key, kind, null, bytes, executable), [], null);
        }

        var missing = new List<string>();
        var keepHome = KeepsHome(kind);
        var unfilled = false;
        var redacted = false;
        var value = Fill(theirs["value"], mine?.Value, depth: kind == LocalMcpServers.Kind ? 0 : -1, shown: false);
        var shown = Fill(theirs["value"], mine?.Value, depth: kind == LocalMcpServers.Kind ? 0 : -1, shown: true);
        if (redacted)
            return new Built(null, [], "the registry redacted a value in it");
        if (unfilled)
            return new Built(null, [], $"it holds a value {sourceName} kept to itself, and this machine has none to put there");
        return new Built(new ConfigurationWrite(key, kind, value, Shown: shown, Previous: previous), missing.Distinct().ToList(), null);

        // The source's value with home expanded where it must be, and each held-back value taken from this machine's at the same place.
        JsonNode? Fill(JsonNode? node, JsonNode? local, int depth, bool shown)
        {
            switch (node)
            {
                case JsonObject obj when IsHeldBack(obj):
                    if (local is null || local is JsonObject l && IsHeldBack(l))
                    {
                        unfilled = true;
                        return null;
                    }

                    return shown ? JsonValue.Create(SecretPlaceholder) : local.DeepClone();

                case JsonObject obj:
                    var copy = new JsonObject();
                    foreach (var (name, child) in obj)
                    {
                        var localChild = local is JsonObject lo ? lo[name] : null;
                        if (depth == 0 && name is "env" or "headers" && child is JsonObject named)
                        {
                            // An MCP server runs without a value it lacks; it is listed for configs secrets.
                            var kept = new JsonObject();
                            foreach (var (inner, held) in named)
                            {
                                var mineValue = localChild is JsonObject lc ? lc[inner] : null;
                                if (held is JsonObject h && IsHeldBack(h) && mineValue is null)
                                {
                                    missing.Add($"{key}/{name}/{inner}");
                                    continue;
                                }

                                kept[inner] = held is JsonObject hb && IsHeldBack(hb)
                                    ? shown ? JsonValue.Create(SecretPlaceholder) : mineValue!.DeepClone()
                                    : Fill(held, mineValue, -1, shown);
                            }

                            // This machine's own values stay, even one the source does not name: often the source only
                            // lacks it because it never had the value, and a pull must not take a secret away.
                            if (localChild is JsonObject ownValues)
                            {
                                foreach (var (inner, own) in ownValues.Where(p => !named.ContainsKey(p.Key)))
                                    kept[inner] = shown ? JsonValue.Create(SecretPlaceholder) : own?.DeepClone();
                            }

                            copy[name] = kept;
                            continue;
                        }

                        copy[name] = Fill(child, localChild, depth < 0 ? -1 : depth + 1, shown);
                    }

                    // As above, for a source with no env or headers at all.
                    if (depth == 0 && local is JsonObject localServer)
                    {
                        foreach (var name in new[] { "env", "headers" }.Where(n => !obj.ContainsKey(n) && localServer[n] is JsonObject { Count: > 0 }))
                        {
                            copy[name] = new JsonObject(localServer[name]!.AsObject()
                                .Select(p => KeyValuePair.Create(p.Key, shown ? (JsonNode?)JsonValue.Create(SecretPlaceholder) : p.Value?.DeepClone())));
                        }
                    }

                    return copy;

                case JsonArray array:
                    return new JsonArray(array.Select((n, i) => Fill(n, local is JsonArray la && i < la.Count ? la[i] : null, depth < 0 ? -1 : depth + 1, shown)).ToArray());

                case JsonValue v when v.TryGetValue<string>(out var text):
                    if (text.Contains("[redacted:", StringComparison.Ordinal))
                        redacted = true;
                    return JsonValue.Create(keepHome ? ExpandBackslashHome(text, home) : ExpandHome(text, home));

                default:
                    return node?.DeepClone();
            }
        }
    }

    private static bool IsHeldBack(JsonObject entry) => entry["heldBack"] is JsonValue held && held.TryGetValue<bool>(out var isHeld) && isHeld;

    private static string? Text(byte[] bytes)
    {
        try
        {
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return text.Contains('\0') ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    // A held-back value reduced to its name, as the registry compares it: which pattern held it back is not a difference.
    private static JsonNode? Comparable(JsonNode? node) => node switch
    {
        JsonObject obj when IsHeldBack(obj) => new JsonObject { ["heldBack"] = true },
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, Comparable(p.Value)))),
        JsonArray array => new JsonArray(array.Select(Comparable).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray array => new JsonArray(array.Select(Sorted).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };
}
