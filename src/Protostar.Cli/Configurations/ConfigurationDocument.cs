using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;

namespace Protostar.Cli.Configurations;

/// <summary>A harness setup as it may leave this machine: secret values held back, the home folder as <c>~</c>, in the registry's format 1.</summary>
/// <remarks>
/// <para>
/// Built from what a harness read (<see cref="IConfigurationCapability"/>), by the rules of registry ADR 0004. Held back
/// always: every <c>env</c> value (the harness never reads them), and every <c>env</c> and <c>headers</c> value of an MCP
/// server or of a marketplace's source. Held back when the secret patterns flag it (<see cref="SecretMatcher"/>: the registry's where it serves them, never fewer than the built-in <see cref="SecretPatterns"/>): any other string, replaced in place by
/// <c>{"heldBack": true, "secretType": TYPE}</c>, and any file, which is then sent by name alone. Cutting the secret out of a
/// script would leave one that runs and does the wrong thing, so a flagged file is held back whole.
/// </para>
/// <para>
/// The home folder is replaced by <c>~</c> in every JSON string and every text file, matched with either separator and, on
/// Windows, ignoring case, so <c>C:\Users\Me\.claude\x.ps1</c> is stored as <c>~\.claude\x.ps1</c>. Nothing else is rewritten.
/// </para>
/// <para>
/// <see cref="Hash"/> is the registry's: SHA-256 over the canonical JSON (entries sorted by key, every object's properties
/// sorted, files as <c>sha256</c> and <c>size</c>), so this machine can tell, from the registry's list alone, that its
/// snapshot is already there and send nothing.
/// </para>
/// </remarks>
internal sealed class ConfigurationDocument
{
    /// <summary>The document format the registry reads.</summary>
    public const int Format = 1;

    private static readonly JsonSerializerOptions Canonical = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = false };

    private readonly IReadOnlyDictionary<string, byte[]> _files;

    private ConfigurationDocument(string harness, JsonObject canonical, IReadOnlyDictionary<string, byte[]> files, IReadOnlyList<HeldBackValue> heldBack)
    {
        Harness = harness;
        _files = files;
        HeldBack = heldBack;
        Json = Sorted(canonical)!.ToJsonString(Canonical);
        Hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Json)));
        EntryCount = canonical["entries"]!.AsArray().Count;
    }

    /// <summary>The harness, such as <c>claude-code</c>.</summary>
    public string Harness { get; }

    /// <summary>The canonical JSON, without file bytes.</summary>
    public string Json { get; }

    /// <summary>SHA-256 of <see cref="Json"/>, uppercase hex: the registry's <c>documentHash</c> for the same entries.</summary>
    public string Hash { get; }

    /// <summary>How many entries the document has.</summary>
    public int EntryCount { get; }

    /// <summary>Every value held back, by entry and reason, to tell the person pushing.</summary>
    public IReadOnlyList<HeldBackValue> HeldBack { get; }

    /// <summary>Builds the document from what <paramref name="harness"/> read.</summary>
    /// <param name="harness">The harness's id.</param>
    /// <param name="configuration">The setup as read from disk.</param>
    /// <param name="ignoreCase">Match the home folder ignoring case, as on Windows.</param>
    /// <param name="heldBackFiles">File entries already held back where they were written, by key, with the pattern type when one was named.</param>
    /// <param name="secrets">The patterns that flag a value to hold back; <see cref="SecretMatcher.BuiltIn"/> when <c>null</c>.</param>
    public static ConfigurationDocument Build(
        string harness, HarnessConfiguration configuration, bool ignoreCase, IReadOnlyDictionary<string, string?>? heldBackFiles = null, SecretMatcher? secrets = null)
    {
        var home = HomePattern(configuration.Home, ignoreCase);
        secrets ??= SecretMatcher.BuiltIn;
        var entries = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var heldBack = new List<HeldBackValue>();

        foreach (var entry in configuration.Entries)
        {
            var built = new JsonObject { ["key"] = entry.Key, ["kind"] = entry.Kind };
            switch (entry.Kind)
            {
                case "env":
                    built["heldBack"] = true;
                    heldBack.Add(new HeldBackValue(entry.Key, "env"));
                    break;

                case "file" when heldBackFiles?.TryGetValue(entry.Key, out var heldType) == true:
                    built["heldBack"] = true;
                    if (heldType is not null)
                        built["secretType"] = heldType;
                    heldBack.Add(new HeldBackValue(entry.Key, heldType ?? "file"));
                    break;

                case "file":
                    var bytes = Rewritten(entry.Content ?? [], home);
                    if (secrets.Find(Encoding.UTF8.GetString(bytes)) is [var type, ..])
                    {
                        built["heldBack"] = true;
                        built["secretType"] = type;
                        heldBack.Add(new HeldBackValue(entry.Key, type));
                        break;
                    }

                    files[entry.Key] = bytes;
                    built["sha256"] = Convert.ToHexString(SHA256.HashData(bytes));
                    built["size"] = bytes.LongLength;
                    if (entry.Executable)
                        built["executable"] = true;
                    break;

                default:
                    built["value"] = Normalised(entry.Key, entry.Value, home, entry.Kind is "mcp-server" or PluginEntries.MarketplaceKind ? 0 : -1, heldBack, secrets);
                    break;
            }

            entries[entry.Key] = built;
        }

        var canonical = new JsonObject
        {
            ["entries"] = new JsonArray(entries.Values.Select(e => (JsonNode)e).ToArray()),
            ["format"] = Format,
            ["harness"] = harness,
        };
        return new ConfigurationDocument(harness, canonical, files, heldBack);
    }

    /// <summary>Builds the document to send from one a person or an agent wrote, normalised as a push is.</summary>
    /// <param name="sent">The document as written: <c>format</c> 1, <c>harness</c>, and <c>entries</c> as <c>configs show --json</c> prints them.</param>
    /// <param name="home">This machine's home folder, stored as <c>~</c>.</param>
    /// <param name="ignoreCase">Match the home folder ignoring case, as on Windows.</param>
    /// <returns>The document, or why it cannot be sent; nothing in the problem repeats a value.</returns>
    /// <remarks>
    /// <para>
    /// The same rules as <see cref="Build"/>: the home folder becomes <c>~</c>, and a string or file the secret patterns flag is
    /// held back. One rule is stricter. A value given where a value is never sent (an <c>env</c> entry, an MCP server's
    /// <c>env</c> or <c>headers</c>) is refused, not quietly dropped: the writer meant to publish it, and the place to put it
    /// is each machine's own setup, through <c>configs secrets</c>. Write each as <c>{"heldBack": true}</c>.
    /// </para>
    /// <para>A file entry carries its bytes as base64 <c>content</c>, or <c>heldBack: true</c> for one kept on each machine.</para>
    /// </remarks>
    public static (ConfigurationDocument? Document, string? Problem) FromSent(JsonNode? sent, string home, bool ignoreCase, SecretMatcher? secrets = null)
    {
        if (sent is not JsonObject root)
            return (null, "The document is not a JSON object.");
        if (root["format"] is not JsonValue format || !format.TryGetValue<int>(out var number) || number != Format)
            return (null, $"The document's format must be {Format}.");
        if (root["harness"]?.GetValueKind() != JsonValueKind.String || root["harness"]!.GetValue<string>() is not { Length: > 0 } harness)
            return (null, "The document names no harness.");
        if (root["entries"] is not JsonArray list)
            return (null, "The document has no entries list.");

        var entries = new List<HarnessConfigurationEntry>();
        var heldBackFiles = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var item in list)
        {
            if (item is not JsonObject entry || entry["key"]?.GetValueKind() != JsonValueKind.String || entry["kind"]?.GetValueKind() != JsonValueKind.String)
                return (null, "Every entry needs a key and a kind.");
            var key = entry["key"]!.GetValue<string>();
            var kind = entry["kind"]!.GetValue<string>();
            var held = IsHeldBack(entry);
            switch (kind)
            {
                case "env":
                    if (!held || entry["value"] is not null)
                        return (null, $"{key} gives a value. An env value is never sent: write it as {{\"heldBack\": true}} and set it on each machine with protostar configs secrets.");
                    entries.Add(new HarnessConfigurationEntry(key, kind, null));
                    break;

                case "file" when held:
                    heldBackFiles[key] = entry["secretType"]?.GetValueKind() == JsonValueKind.String ? entry["secretType"]!.GetValue<string>() : null;
                    entries.Add(new HarnessConfigurationEntry(key, kind, null));
                    break;

                case "file":
                    if (entry["content"]?.GetValueKind() != JsonValueKind.String)
                        return (null, $"{key} has no content: a file entry carries its bytes as base64 content, or heldBack: true.");
                    byte[] bytes;
                    try
                    {
                        bytes = Convert.FromBase64String(entry["content"]!.GetValue<string>());
                    }
                    catch (FormatException)
                    {
                        return (null, $"{key}'s content is not base64.");
                    }

                    var executable = entry["executable"] is JsonValue x && x.TryGetValue<bool>(out var isExecutable) && isExecutable;
                    entries.Add(new HarnessConfigurationEntry(key, kind, null, bytes, executable));
                    break;

                case "mcp-server" when GivenValues(entry["value"]) is { Count: > 0 } given:
                    return (null, $"{key} gives a value for {string.Join(", ", given)}. An MCP server's env and headers values are never sent: write each as {{\"heldBack\": true}} and set it on each machine with protostar configs secrets.");

                default:
                    entries.Add(new HarnessConfigurationEntry(key, kind, entry["value"]?.DeepClone()));
                    break;
            }
        }

        if (entries.Select(e => e.Key).Distinct(StringComparer.Ordinal).Count() != entries.Count)
            return (null, "Two entries have the same key.");
        return (Build(harness, new HarnessConfiguration(home, entries, []), ignoreCase, heldBackFiles, secrets), null);
    }

    private static bool IsHeldBack(JsonObject node) => node["heldBack"] is JsonValue held && held.TryGetValue<bool>(out var isHeld) && isHeld;

    // The env and headers names of an MCP server's value that carry a value rather than a held-back marker.
    private static List<string> GivenValues(JsonNode? value)
    {
        var given = new List<string>();
        foreach (var name in new[] { "env", "headers" })
        {
            if (value is JsonObject server && server[name] is JsonObject named)
                given.AddRange(named.Where(p => p.Value is not JsonObject marker || !IsHeldBack(marker)).Select(p => $"{name}/{p.Key}"));
        }

        return given;
    }

    /// <summary>The document to send: <see cref="Json"/> with each file entry's bytes as base64 <c>content</c>.</summary>
    public JsonObject ToPush()
    {
        var root = JsonNode.Parse(Json)!.AsObject();
        foreach (var entry in root["entries"]!.AsArray().Select(e => e!.AsObject()))
        {
            if (_files.TryGetValue(entry["key"]!.GetValue<string>(), out var bytes))
                entry["content"] = Convert.ToBase64String(bytes);
        }

        return root;
    }

    // Every object's properties in ordinal order, entries and values alike, as the registry writes the canonical form.
    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray array => new JsonArray(array.Select(Sorted).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };

    /// <summary>A regex matching <paramref name="home"/> as a whole path, with either separator.</summary>
    /// <remarks>Not inside a longer name: <c>/home/me</c> does not match in <c>/home/meg</c>, <c>/home/me.old</c> or <c>/x/home/me</c>, but does before a full stop.</remarks>
    internal static Regex HomePattern(string home, bool ignoreCase)
    {
        var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        return new Regex($@"(?<![\w.\-\\/~]){ClaudeCodeHarness.AnySeparator(home.TrimEnd('/', '\\'))}(?![\w\-]|\.[\w\-])", options, TimeSpan.FromSeconds(1));
    }

    // Text files with the home folder as ~; bytes that are not UTF-8 text are sent as they are.
    private static byte[] Rewritten(byte[] content, Regex home)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return content;
        }

        var rewritten = home.Replace(text, "~");
        return ReferenceEquals(rewritten, text) || rewritten == text ? content : Encoding.UTF8.GetBytes(rewritten);
    }

    // Depth counts from an MCP server's or a marketplace's value (0), whose env and headers are always held back; -1 is any other entry.
    private static JsonNode? Normalised(string key, JsonNode? node, Regex home, int depth, List<HeldBackValue> heldBack, SecretMatcher secrets)
    {
        switch (node)
        {
            case JsonObject obj:
                var copy = new JsonObject();
                foreach (var (name, child) in obj)
                {
                    if (depth == 0 && name is "env" or "headers" && child is JsonObject named)
                    {
                        var held = new JsonObject();
                        foreach (var inner in named.Select(p => p.Key))
                        {
                            held[inner] = new JsonObject { ["heldBack"] = true };
                            heldBack.Add(new HeldBackValue($"{key}/{name}/{inner}", name == "env" ? "env" : "header"));
                        }

                        copy[name] = held;
                        continue;
                    }

                    copy[name] = Normalised(key, child, home, depth < 0 ? -1 : depth + 1, heldBack, secrets);
                }

                return copy;

            case JsonArray array:
                return new JsonArray(array.Select(n => Normalised(key, n, home, depth < 0 ? -1 : depth + 1, heldBack, secrets)).ToArray());

            case JsonValue value when value.TryGetValue<string>(out var text):
                if (secrets.Find(text) is [var type, ..])
                {
                    heldBack.Add(new HeldBackValue(key, type));
                    return new JsonObject { ["heldBack"] = true, ["secretType"] = type };
                }

                return JsonValue.Create(home.Replace(text, "~"));

            default:
                return node?.DeepClone();
        }
    }
}

/// <summary>A value held back from a push: the entry it was in, and why.</summary>
/// <param name="Key">The entry key; for an MCP server's env or header, with <c>/env/NAME</c> or <c>/headers/NAME</c> after it.</param>
/// <param name="Reason"><c>env</c>, <c>header</c>, or the secret pattern's type, such as <c>github-token</c>.</param>
internal sealed record HeldBackValue(string Key, string Reason);
