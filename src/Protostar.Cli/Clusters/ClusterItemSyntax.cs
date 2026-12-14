using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Clusters;

/// <summary>How <c>clusters add</c> and <c>clusters remove</c> write an item: <c>NAME</c>, or <c>KIND:NAME</c> when the name alone is not enough.</summary>
/// <remarks>
/// One prefix per item, rather than an option such as <c>--skill</c>, so that one command can take items of every kind and
/// each says for itself what it is. Only the known prefixes count; any other text with a colon is a name.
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

    /// <summary><paramref name="candidate"/> as it is typed to mean exactly that item, before it is quoted for a shell.</summary>
    /// <remarks>A project or configuration whose name is shared, or would need quoting, is written by its id, which never does.</remarks>
    public static string Write(ClusterCandidate candidate) =>
        candidate.Kind is ClusterItemKind.Project or ClusterItemKind.Configuration && (!candidate.NameIsUnique || ShellWord.Quote(candidate.Name) != candidate.Name)
            ? $"{Word(candidate.Kind)}:{candidate.Id}"
            : $"{Word(candidate.Kind)}:{candidate.Name}";

    /// <summary>"skill", "agent", "project" or "configuration".</summary>
    public static string Word(ClusterItemKind kind) => kind.ToString().ToLowerInvariant();
}
