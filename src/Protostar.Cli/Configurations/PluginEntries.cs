using System.Text.Json.Nodes;

namespace Protostar.Cli.Configurations;

/// <summary>Claude Code's plugins and marketplaces as entries, and the <c>claude plugin</c> commands that put them back (protostar-cli#217).</summary>
/// <remarks>
/// <para>
/// A <c>marketplace/NAME</c> entry's value is the marketplace's <c>source</c> object from <c>known_marketplaces.json</c>, such as
/// <c>{"source": "github", "repo": "o/r"}</c>, and nothing else: where it was cloned to and when are this machine's. A
/// <c>plugin/NAME@MARKETPLACE</c> entry's value is <c>{"version": "1.4.0"}</c>, for information: Claude Code installs the
/// marketplace's current version, and its CLI has no way to ask for another.
/// </para>
/// <para>
/// The commands are those of Claude Code's plugin CLI reference (code.claude.com/docs/en/plugins/cli-reference, read
/// 2026-12-14): <c>claude plugin marketplace add SOURCE --scope user</c>, where SOURCE is <c>owner/repo[#ref]</c>, a git URL
/// <c>[#ref]</c>, a <c>marketplace.json</c> URL or a local path, with <c>--sparse PATHS</c> for a git checkout limited to some
/// folders; and <c>claude plugin install NAME@MARKETPLACE --scope user</c>. Both default to user scope; it is given anyway, so
/// the command says what it does.
/// </para>
/// </remarks>
internal static class PluginEntries
{
    /// <summary>The kind of a <c>marketplace/NAME</c> entry.</summary>
    public const string MarketplaceKind = "marketplace";

    /// <summary>The kind of a <c>plugin/NAME@MARKETPLACE</c> entry.</summary>
    public const string PluginKind = "plugin";

    /// <summary>The arguments of <c>claude plugin marketplace add</c> for <paramref name="source"/>, or why it has none.</summary>
    /// <param name="source">The entry's value as this machine writes it: <c>~</c> already made this machine's home.</param>
    public static (IReadOnlyList<string>? Arguments, string? Problem) MarketplaceAdd(JsonNode? source)
    {
        if (source is not JsonObject value || Text(value, "source") is not { } type)
            return (null, "it names no source Claude Code can add it from");

        string? argument;
        switch (type)
        {
            case "github":
                argument = Text(value, "repo") is { } repo ? WithRef(repo, value) : null;
                break;
            case "git":
                argument = Text(value, "url") is { } url ? WithRef(url, value) : null;
                break;
            case "url":
                if (value["headers"] is JsonObject { Count: > 0 } || value["headersHelper"] is not null)
                    return (null, "it is fetched with headers, which claude plugin marketplace add cannot set");
                argument = Text(value, "url");
                break;
            case "directory" or "file":
                argument = Text(value, "path");
                break;
            default:
                return (null, $"Claude Code's CLI cannot add a marketplace whose source is {type}");
        }

        if (argument is null)
            return (null, $"its {type} source is missing what names it");
        if (type is "github" or "git" && Text(value, "path") is not null)
            return (null, "it is read from a folder inside its repository, which claude plugin marketplace add cannot say");

        var arguments = new List<string> { "plugin", "marketplace", "add", argument, "--scope", "user" };
        if (value["sparsePaths"] is JsonArray { Count: > 0 } sparse && type is "github" or "git")
        {
            arguments.Add("--sparse");
            arguments.AddRange(sparse.Select(p => p?.ToString() ?? "").Where(p => p.Length > 0));
        }

        return (arguments, null);
    }

    /// <summary>The arguments of <c>claude plugin install</c> for the entry <paramref name="key"/>.</summary>
    public static IReadOnlyList<string> PluginInstall(string key) => ["plugin", "install", key["plugin/".Length..], "--scope", "user"];

    /// <summary>The marketplace a <c>plugin/NAME@MARKETPLACE</c> entry comes from: what follows the last <c>@</c>.</summary>
    public static string? MarketplaceOf(string key) => key.LastIndexOf('@') is var at and > 0 && at < key.Length - 1 ? key[(at + 1)..] : null;

    /// <summary>The folder or file a marketplace is read from on its machine, for one whose source is local; <c>null</c> otherwise.</summary>
    public static string? LocalFolder(JsonNode? source) =>
        source is JsonObject value && Text(value, "source") is "directory" or "file" ? Text(value, "path") ?? "" : null;

    /// <summary>The version recorded for a plugin entry, when there is one.</summary>
    public static string? Version(JsonObject? entry) => entry?["value"] is JsonObject value ? Text(value, "version") : null;

    private static string WithRef(string at, JsonObject value) => Text(value, "ref") is { Length: > 0 } reference ? $"{at}#{reference}" : at;

    private static string? Text(JsonObject value, string name) =>
        value[name] is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;
}
