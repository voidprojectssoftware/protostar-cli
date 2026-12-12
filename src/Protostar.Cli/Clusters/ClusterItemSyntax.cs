using Protostar.Cli.Registry;

namespace Protostar.Cli.Clusters;

/// <summary>How <c>cluster add</c> and <c>cluster remove</c> write an item: <c>NAME</c>, or <c>KIND:NAME</c> when the name alone is not enough.</summary>
/// <remarks>
/// One prefix per item, rather than an option such as <c>--skill</c>, so that one command can take items of every kind and
/// each says for itself what it is. Only the three known prefixes count; any other text with a colon is a name.
/// </remarks>
internal static class ClusterItemSyntax
{
    /// <summary>The project name that stands for the current folder's project, as <c>--project .</c> does elsewhere.</summary>
    public const string ThisFolder = ".";

    public static ClusterItem Parse(string text)
    {
        foreach (var kind in Enum.GetValues<ClusterItemKind>())
        {
            var prefix = $"{Word(kind)}:";
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return new ClusterItem(kind, text[prefix.Length..]);
        }

        return new ClusterItem(null, text);
    }

    /// <summary><paramref name="candidate"/> as it is typed to mean exactly that item, quoted for a shell when needed.</summary>
    /// <remarks>A project whose name is shared, or would need quoting, is written by its id.</remarks>
    public static string Write(ClusterCandidate candidate) =>
        candidate.Kind == ClusterItemKind.Project && (!candidate.NameIsUnique || NeedsQuotes(candidate.Name))
            ? $"{Word(candidate.Kind)}:{candidate.Id}"
            : Quote($"{Word(candidate.Kind)}:{candidate.Name}");

    public static string Quote(string argument) => NeedsQuotes(argument) ? $"\"{argument}\"" : argument;

    /// <summary>"skill", "agent" or "project".</summary>
    public static string Word(ClusterItemKind kind) => kind.ToString().ToLowerInvariant();

    private static bool NeedsQuotes(string argument) => !argument.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or ':' or '@');
}
