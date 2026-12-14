using Protostar.Cli.Auth;

namespace Protostar.Cli.Registry;

/// <summary>A project a typed <c>--project</c> could mean, as the registry's lookup refusal lists it.</summary>
/// <param name="Id">The project's id: <c>--project</c> names it on its own.</param>
/// <param name="Name">Its short name.</param>
/// <param name="Origin">The remote or folder it was seen from; <c>null</c> when the registry gives none.</param>
internal sealed record ProjectCandidate(Guid Id, string Name, string? Origin);

/// <summary>What the registry's project lookup answered (capability <c>project-lookup</c>).</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Project">The project, for <see cref="NameLookupOutcome.Found"/>.</param>
/// <param name="Candidates">
/// For <see cref="NameLookupOutcome.Ambiguous"/>, every project the text could mean; for <see cref="NameLookupOutcome.NotFound"/>, every
/// project considered, by name; empty otherwise.
/// </param>
/// <param name="Error">For <see cref="NameLookupOutcome.Failed"/>, why; otherwise the registry's own title, if any.</param>
internal sealed record ProjectLookupResult(NameLookupOutcome Outcome, RemoteProjectListing? Project, IReadOnlyList<ProjectCandidate> Candidates, string? Error)
{
    public static ProjectLookupResult Failed(string error) => new(NameLookupOutcome.Failed, null, [], error);
}

/// <summary>Whether a command resolves a typed <c>--project</c> with the registry's lookup.</summary>
/// <remarks>
/// A registry that lists <c>project-lookup</c> (registry#133) decides what text means (registry ADR 0010): an id exactly, else a whole
/// short name, else text in a name or origin, refusing text several projects share. One without it keeps the CLI's own copy of the
/// rule, as before. <c>.</c> is never looked up: it is this machine's folder, which only the CLI can resolve.
/// </remarks>
internal static class ProjectLookup
{
    /// <summary>Whether <paramref name="project"/> is to be looked up on the registry <paramref name="check"/> describes.</summary>
    public static bool Applies(RegistryCheck check, string? project) =>
        !string.IsNullOrWhiteSpace(project) && project.Trim() != "." && check.Supports(RegistryCapability.ProjectLookup) == CapabilitySupport.Listed;
}
