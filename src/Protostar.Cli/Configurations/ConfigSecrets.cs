using System.Text.Json.Nodes;
using Protostar.Cli.Harness;

namespace Protostar.Cli.Configurations;

/// <summary>A held-back value this machine has no value for, which <c>configs secrets</c> asks for.</summary>
/// <param name="Key">How it is shown: <c>settings/env/NAME</c>, or the server's key with <c>/env/NAME</c> or <c>/headers/NAME</c>.</param>
/// <param name="Entry">The entry it belongs to: <c>settings/env/NAME</c>, or the MCP server's key.</param>
/// <param name="Place">Where it goes.</param>
/// <param name="Name">The variable's or header's name.</param>
/// <param name="Source">The source that held it back, as people know it.</param>
/// <param name="Folder">For a local-scope MCP server, this machine's checkout it is configured in.</param>
internal sealed record MissingSecret(string Key, string Entry, SecretPlace Place, string Name, string Source, string? Folder);

/// <summary>A value held back by a secret pattern that this machine lacks the entry for: it cannot be typed in.</summary>
/// <param name="Key">The entry key, such as <c>file/hooks/deploy.sh</c>.</param>
/// <param name="SecretType">The pattern's type.</param>
/// <param name="Source">The source that held it back.</param>
internal sealed record UnfillableSecret(string Key, string? SecretType, string Source);

/// <summary>Which held-back values a source has (recorded at <c>configs pull</c>), and which of them this machine lacks.</summary>
/// <remarks>
/// <para>
/// Names only: the source never sent a value, and this works from the ledger and this machine's files alone, so nothing
/// reaches the registry. A value is missing when its place exists here and holds no value: a settings <c>env</c> name
/// absent from <c>settings.json</c>, or an <c>env</c> or header name absent from an MCP server this machine has. A server
/// this machine does not have (a pull did not write it) has nowhere to put a value, so it is not asked about.
/// </para>
/// <para>
/// A value a pattern found (a script held back whole, a token in an MCP server's <c>args</c>) cannot be filled in by
/// typing: putting a secret back into a script would leave one that holds it again. It is listed while this machine lacks
/// the entry, with the advice to move the secret into an environment variable.
/// </para>
/// </remarks>
internal static class ConfigSecrets
{
    /// <summary>The values <paramref name="source"/> held back, by name and place.</summary>
    /// <param name="source">The source's entries by key, as the registry sent them.</param>
    /// <param name="folder">For a local-scope MCP server's key, this machine's checkout of its project; <c>null</c> when it has none.</param>
    public static IReadOnlyList<HeldBackSecret> HeldBackIn(IReadOnlyDictionary<string, JsonObject> source, Func<string, string?> folder)
    {
        var found = new List<HeldBackSecret>();
        foreach (var (key, entry) in source.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var kind = entry["kind"]?.GetValue<string>();
            if (kind == "env")
            {
                found.Add(new HeldBackSecret(key, SecretPlace.SettingsEnv, key["settings/env/".Length..]));
                continue;
            }

            if (kind == "file")
            {
                if (IsHeldBack(entry))
                    found.Add(new HeldBackSecret(key, SecretPlace.Entry, SecretType: Type(entry)));
                continue;
            }

            var value = entry["value"];
            var local = kind == LocalMcpServers.Kind && key.Split('/').Length == 3 ? folder(key) : null;
            if (kind == LocalMcpServers.Kind && value is JsonObject server)
            {
                foreach (var (field, place) in new[] { ("env", SecretPlace.McpEnv), ("headers", SecretPlace.McpHeader) })
                {
                    if (server[field] is not JsonObject named)
                        continue;
                    foreach (var (name, held) in named)
                    {
                        if (held is JsonObject h && IsHeldBack(h))
                            found.Add(new HeldBackSecret(key, place, name, Folder: local));
                    }
                }

                value = new JsonObject(server.Where(p => p.Key is not ("env" or "headers")).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));
            }

            if (FirstHeldBack(value) is { } flagged)
                found.Add(new HeldBackSecret(key, SecretPlace.Entry, SecretType: Type(flagged), Folder: local));
        }

        return found;
    }

    /// <summary>What of <paramref name="sources"/>' held-back values this machine lacks, each once, sorted by key.</summary>
    /// <param name="sources">Each applied source's name and what it held back.</param>
    /// <param name="read">This machine's setup as it is now.</param>
    public static (IReadOnlyList<MissingSecret> Missing, IReadOnlyList<UnfillableSecret> CannotFill) Find(
        IEnumerable<(string Source, IReadOnlyList<HeldBackSecret> HeldBack)> sources, HarnessConfiguration read)
    {
        var entries = read.Entries.GroupBy(e => e.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var missing = new SortedDictionary<string, MissingSecret>(StringComparer.Ordinal);
        var cannot = new SortedDictionary<string, UnfillableSecret>(StringComparer.Ordinal);

        foreach (var (source, heldBack) in sources)
        {
            foreach (var held in heldBack)
            {
                switch (held.Place)
                {
                    case SecretPlace.SettingsEnv when held.Name is { } name:
                        if (!entries.ContainsKey(held.Key))
                            missing.TryAdd(held.Key, new MissingSecret(held.Key, held.Key, held.Place, name, source, null));
                        break;

                    case SecretPlace.McpEnv or SecretPlace.McpHeader when held.Name is { } name:
                        var field = held.Place == SecretPlace.McpEnv ? "env" : "headers";
                        if (Server(held, entries, read) is { } server && server[field]?[name] is null)
                        {
                            var key = $"{held.Key}/{field}/{name}";
                            missing.TryAdd(key, new MissingSecret(key, held.Key, held.Place, name, source, held.Folder));
                        }

                        break;

                    case SecretPlace.Entry:
                        var present = held.Key.StartsWith("mcp/", StringComparison.Ordinal) && held.Key.Split('/').Length == 3
                            ? Server(held, entries, read) is not null
                            : entries.ContainsKey(held.Key);
                        if (!present)
                            cannot.TryAdd(held.Key, new UnfillableSecret(held.Key, held.SecretType, source));
                        break;
                }
            }
        }

        return ([.. missing.Values], [.. cannot.Values]);
    }

    /// <summary>The writes that put <paramref name="values"/> in place: one per settings <c>env</c> name, one per MCP server.</summary>
    /// <param name="missing">What was asked.</param>
    /// <param name="values">The answers by <see cref="MissingSecret.Key"/>; a key without one is skipped.</param>
    /// <param name="read">This machine's setup as it is now, whose MCP servers get the values added.</param>
    /// <remarks>
    /// An MCP server is written whole, as <c>configs pull</c> writes one: its definition here with the new values added. Its
    /// <c>Shown</c> form, the only one a printed command carries, has every <c>env</c> and header value as a placeholder.
    /// </remarks>
    public static IReadOnlyList<ConfigurationWrite> Writes(IReadOnlyList<MissingSecret> missing, IReadOnlyDictionary<string, string> values, HarnessConfiguration read)
    {
        var entries = read.Entries.GroupBy(e => e.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var writes = new List<ConfigurationWrite>();
        var answered = missing.Where(m => values.TryGetValue(m.Key, out var v) && v.Length > 0).ToList();

        foreach (var secret in answered.Where(m => m.Place == SecretPlace.SettingsEnv))
            writes.Add(new ConfigurationWrite(secret.Entry, "env", JsonValue.Create(values[secret.Key])));

        foreach (var server in answered.Where(m => m.Place != SecretPlace.SettingsEnv).GroupBy(m => (m.Entry, m.Folder)))
        {
            var held = new HeldBackSecret(server.Key.Entry, SecretPlace.McpEnv, Folder: server.Key.Folder);
            if (Server(held, entries, read) is not { } current)
                continue;

            var value = current.DeepClone().AsObject();
            foreach (var secret in server)
            {
                var field = secret.Place == SecretPlace.McpEnv ? "env" : "headers";
                if (value[field] is not JsonObject named)
                    value[field] = named = new JsonObject();
                named[secret.Name] = values[secret.Key];
            }

            var shown = value.DeepClone().AsObject();
            foreach (var field in new[] { "env", "headers" })
            {
                if (shown[field] is JsonObject named)
                {
                    foreach (var name in named.Select(p => p.Key).ToList())
                        named[name] = ConfigApply.SecretPlaceholder;
                }
            }

            writes.Add(new ConfigurationWrite(server.Key.Entry, LocalMcpServers.Kind, value, Shown: shown, Folder: server.Key.Folder, Previous: current.DeepClone().AsObject()));
        }

        return writes;
    }

    // The MCP server a held-back value belongs to, as this machine has it now; null when it has none.
    private static JsonObject? Server(HeldBackSecret held, IReadOnlyDictionary<string, HarnessConfigurationEntry> entries, HarnessConfiguration read)
    {
        if (held.Key.Split('/') is not ["mcp", .., var name] parts)
            return null;
        if (parts.Length == 2)
            return entries.GetValueOrDefault(held.Key)?.Value as JsonObject;
        return held.Folder is null
            ? null
            : read.LocalMcpServers.FirstOrDefault(s => s.Folder == held.Folder && s.Name == name)?.Definition;
    }

    private static JsonObject? FirstHeldBack(JsonNode? node) => node switch
    {
        JsonObject obj when IsHeldBack(obj) => obj,
        JsonObject obj => obj.Select(p => FirstHeldBack(p.Value)).FirstOrDefault(f => f is not null),
        JsonArray array => array.Select(FirstHeldBack).FirstOrDefault(f => f is not null),
        _ => null,
    };

    private static bool IsHeldBack(JsonObject node) => node["heldBack"] is JsonValue held && held.TryGetValue<bool>(out var on) && on;

    private static string? Type(JsonObject node) => node["secretType"] is JsonValue t && t.TryGetValue<string>(out var type) ? type : null;
}
