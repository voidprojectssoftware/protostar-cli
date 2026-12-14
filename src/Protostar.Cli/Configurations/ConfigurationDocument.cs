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
/// server. Held back when <see cref="SecretPatterns"/> flags it: any other string, replaced in place by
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
    public static ConfigurationDocument Build(string harness, HarnessConfiguration configuration, bool ignoreCase)
    {
        var home = HomePattern(configuration.Home, ignoreCase);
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

                case "file":
                    var bytes = Rewritten(entry.Content ?? [], home);
                    if (SecretPatterns.Find(Encoding.UTF8.GetString(bytes)) is [var type, ..])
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
                    built["value"] = Normalised(entry.Key, entry.Value, home, entry.Kind == "mcp-server" ? 0 : -1, heldBack);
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

    // Depth counts from an MCP server's value (0), whose env and headers are always held back; -1 is any other entry.
    private static JsonNode? Normalised(string key, JsonNode? node, Regex home, int depth, List<HeldBackValue> heldBack)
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

                    copy[name] = Normalised(key, child, home, depth < 0 ? -1 : depth + 1, heldBack);
                }

                return copy;

            case JsonArray array:
                return new JsonArray(array.Select(n => Normalised(key, n, home, depth < 0 ? -1 : depth + 1, heldBack)).ToArray());

            case JsonValue value when value.TryGetValue<string>(out var text):
                if (SecretPatterns.Find(text) is [var type, ..])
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
