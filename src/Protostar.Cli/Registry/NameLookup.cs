using System.Text;

namespace Protostar.Cli.Registry;

/// <summary>How a registry name lookup ended (registry#181).</summary>
internal enum NameLookupOutcome
{
    /// <summary>Exactly one item of that name in the scopes asked.</summary>
    Found,

    /// <summary>None in the scopes asked; the candidates are the items of that name in other scopes.</summary>
    NotFound,

    /// <summary>More than one in the scopes asked; the candidates are all of them, and the registry picked none.</summary>
    Ambiguous,

    /// <summary>The request failed; see the error.</summary>
    Failed,
}

/// <summary>One item a name could mean, as the registry's lookup refusal lists it.</summary>
/// <param name="Id">The item's id: <c>--id</c> names it on its own.</param>
/// <param name="Name">Its name.</param>
/// <param name="ProjectId">Its project; <c>null</c> for a global skill or personal agent.</param>
/// <param name="Project">That project's name; <c>null</c> for a global skill or personal agent.</param>
/// <param name="Version">Its current version.</param>
internal sealed record NameCandidate(Guid Id, string Name, Guid? ProjectId, string? Project, int Version);

/// <summary>What the registry's name lookup answered.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Item">The item, for <see cref="NameLookupOutcome.Found"/>.</param>
/// <param name="Candidates">For <see cref="NameLookupOutcome.Ambiguous"/> and <see cref="NameLookupOutcome.NotFound"/>, as the outcome says; empty otherwise.</param>
/// <param name="Error">For <see cref="NameLookupOutcome.Failed"/>, why; otherwise the registry's own title, if any.</param>
internal sealed record NameLookupResult<T>(NameLookupOutcome Outcome, T? Item, IReadOnlyList<NameCandidate> Candidates, string? Error) where T : class
{
    public static NameLookupResult<T> Failed(string error) => new(NameLookupOutcome.Failed, null, [], error);
}

/// <summary>A rename that also set the item's <c>name:</c> line (capability <c>rename-rewrites-name</c>).</summary>
/// <param name="Name">The name afterwards; <c>null</c> when the registry refused.</param>
/// <param name="Version">The current version afterwards.</param>
/// <param name="NameRewritten">True when the registry stored a version to set the <c>name:</c> line.</param>
/// <param name="Error">Why the registry refused; <c>null</c> on success.</param>
/// <param name="Stale">A push landed during the rename, so nothing changed.</param>
internal sealed record RegistryRename(string? Name, int? Version, bool NameRewritten, string? Error, bool Stale = false)
{
    public bool Ok => Error is null;
}

/// <summary>Words for the candidates of a name the registry refused to pick for.</summary>
internal static class NameCandidates
{
    /// <summary>The message for a name that means more than one item: each candidate on its own line, then how to pick one.</summary>
    /// <param name="kind">"skill" or "agent".</param>
    /// <param name="unscoped">What the item without a project is called: "personal skill" or "personal agent".</param>
    /// <param name="name">The name asked for.</param>
    /// <param name="candidates">The registry's candidates.</param>
    /// <param name="pick">How to pick one, as a sentence.</param>
    public static string Ambiguous(string kind, string unscoped, string name, IReadOnlyList<NameCandidate> candidates, string pick)
    {
        var text = new StringBuilder($"'{name}' names more than one {kind}, so none was picked:");
        foreach (var candidate in candidates)
        {
            var where = candidate.ProjectId is null ? unscoped : $"{kind} of project {candidate.Project ?? candidate.ProjectId.ToString()}";
            text.Append($"\n  {where}: id {candidate.Id}, v{candidate.Version}");
        }

        return text.Append('\n').Append(pick).ToString();
    }

    /// <summary>The projects among <paramref name="candidates"/>, by name, for "it is a project skill of X".</summary>
    public static IReadOnlyList<string> Projects(IEnumerable<NameCandidate> candidates) =>
        candidates.Where(c => c.ProjectId is not null).Select(c => c.Project ?? c.ProjectId.ToString()!).ToList();
}
