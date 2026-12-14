using Protostar.Cli.Registry;

namespace Protostar.Cli.Unit;

/// <summary>The registry's rule for a typed project (registry#133, ADR 0010), for fakes of <c>POST /v1/projects/lookup</c>.</summary>
internal static class FakeProjectLookup
{
    /// <summary>
    /// An id matches exactly; else a whole short name, ignoring case, wins; else text in a name or origin, ignoring case, where of
    /// several the one whose whole origin it is wins when only one has it.
    /// </summary>
    public static ProjectLookupResult Of(IEnumerable<(Guid Id, string Name, string? Origin)> projects, string text)
    {
        var all = projects.ToList();
        var matches = Guid.TryParse(text, out var id) ? all.Where(p => p.Id == id).ToList()
            : all.Where(p => string.Equals(p.Name, text, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } named ? named
            : all.Where(p => p.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || p.Origin?.Contains(text, StringComparison.OrdinalIgnoreCase) == true).ToList();
        if (matches.Count > 1 && matches.Where(p => string.Equals(p.Origin, text, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: 1 } exact)
            matches = exact;
        return matches.Count switch
        {
            0 => new ProjectLookupResult(NameLookupOutcome.NotFound, null, [.. all.Select(Candidate)], "No such project."),
            1 => new ProjectLookupResult(
                NameLookupOutcome.Found, new RemoteProjectListing { Id = matches[0].Id, Name = matches[0].Name, Origin = matches[0].Origin ?? "" }, [], null),
            _ => new ProjectLookupResult(NameLookupOutcome.Ambiguous, null, [.. matches.Select(Candidate)], "More than one project."),
        };

        static ProjectCandidate Candidate((Guid Id, string Name, string? Origin) p) => new(p.Id, p.Name, p.Origin);
    }
}
