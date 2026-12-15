using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Projects;

/// <summary>Finds checkouts of the registry's projects already on this machine, for <c>protostar setup</c>.</summary>
/// <remarks>
/// A new machine often has its repos cloned before protostar is installed, and no harness has opened them yet, so no
/// transcript records them. Setup looks for them in the folders it is told about and asks the registry which project each
/// is, the way a session backup files it (<c>POST /v1/projects/resolve</c>, by root commit, then origin URL, then folder).
/// </remarks>
internal interface ICheckoutFinder
{
    /// <summary>The checkouts under <paramref name="roots"/> that are in one of the registry's projects.</summary>
    /// <param name="registry">The registry to ask.</param>
    /// <param name="roots">Where to look: each folder and <see cref="CheckoutFinder.Depth"/> levels below it.</param>
    /// <param name="start">The folder setup runs in; its own checkout is left out, as setup brings it everything already.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    Task<CheckoutSearch> FindAsync(Uri registry, IReadOnlyList<string> roots, string? start, CancellationToken cancellationToken);

    /// <summary>The checkouts below <paramref name="folder"/> when it is not in a checkout itself; <c>null</c> when it is, and nothing was looked for.</summary>
    /// <remarks>For <c>sync</c>, which brings the checkout it runs in everything through its steps, and so looks below only a folder above the checkouts (cli#346).</remarks>
    Task<CheckoutSearch?> FindBelowAsync(Uri registry, string folder, CancellationToken cancellationToken);
}

/// <summary>A checkout on this machine and the registry project it is in.</summary>
/// <param name="Directory">The checkout's top folder.</param>
/// <param name="ProjectId">The registry's project.</param>
/// <param name="ProjectName">The registry's name for it.</param>
internal sealed record FoundCheckout(string Directory, Guid ProjectId, string ProjectName);

/// <summary>Where setup looked for checkouts, and what it found.</summary>
/// <param name="Roots">The folders searched, each with <see cref="CheckoutFinder.Depth"/> levels below it.</param>
/// <param name="Found">The checkouts in one of the registry's projects, in path order.</param>
/// <param name="Error">Why the registry could not be asked; <c>null</c> when it was.</param>
internal sealed record CheckoutSearch(IReadOnlyList<string> Roots, IReadOnlyList<FoundCheckout> Found, string? Error = null)
{
    /// <summary>The checkout setup runs in, when it is in one of the registry's projects; <c>null</c> otherwise.</summary>
    /// <remarks>Never in <see cref="Found"/>: the steps pull it as the folder they start in. Setup's plan lists it with the others (cli#344).</remarks>
    public FoundCheckout? Start { get; init; }
}

/// <summary>Production <see cref="ICheckoutFinder"/>.</summary>
internal sealed class CheckoutFinder : ICheckoutFinder
{
    /// <summary>How many levels below each folder are looked in.</summary>
    /// <remarks>
    /// Two, so setup run in a home folder finds <c>~/repos/NAME</c>, and run in <c>~/repos</c> finds a repo grouped one level
    /// further down. Deeper would start to crawl the disk.
    /// </remarks>
    public const int Depth = 2;

    private readonly IAccessTokenProvider _tokens;
    private readonly IProjectFactsResolver _facts;
    private readonly IProjectApi _projects;
    private readonly IMachineIdentity _machine;

    public CheckoutFinder(IAccessTokenProvider tokens, IProjectFactsResolver facts, IProjectApi projects, IMachineIdentity machine)
    {
        _tokens = tokens;
        _facts = facts;
        _projects = projects;
        _machine = machine;
    }

    /// <inheritdoc />
    public async Task<CheckoutSearch> FindAsync(Uri registry, IReadOnlyList<string> roots, string? start, CancellationToken cancellationToken)
    {
        var searched = roots.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).ToList();
        var here = start is null ? null : _facts.Resolve(start) is { IsGit: true } startFacts ? startFacts.TopLevel : null;
        var candidates = searched
            .SelectMany(root => CheckoutScan.Under(root, Depth))
            .Distinct(StringComparer.Ordinal)
            .Select(_facts.Resolve)
            // A submodule or a nested repo's own top folder, not the folder that holds it; the checkout setup runs in is already done.
            .Where(f => f is { IsGit: true, TopLevel: { } top } && (here is null || !SamePath(top, here)) && SamePath(top, f.Directory))
            .ToList();
        var hereFacts = here is null ? null : _facts.Resolve(here);
        if (candidates.Count == 0 && hereFacts is null)
            return new CheckoutSearch(searched, []);

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return new CheckoutSearch(searched, [], lookup.Problem ?? "Not signed in.");

        var machineId = _machine.Get().Id;
        FoundCheckout? started = null;
        if (hereFacts is not null)
        {
            var resolved = await _projects.ResolveProjectAsync(registry, session.AccessToken, machineId, hereFacts, cancellationToken);
            if (!resolved.Ok)
                return new CheckoutSearch(searched, [], resolved.Error);
            if (resolved.Value!.ProjectId is { } project)
                started = new FoundCheckout(here!, project, resolved.Value.Name);
        }

        var found = new List<FoundCheckout>();
        foreach (var facts in candidates)
        {
            var resolved = await _projects.ResolveProjectAsync(registry, session.AccessToken, machineId, facts, cancellationToken);
            if (!resolved.Ok)
                return new CheckoutSearch(searched, found, resolved.Error) { Start = started };
            if (resolved.Value!.ProjectId is { } project)
                found.Add(new FoundCheckout(facts.TopLevel!, project, resolved.Value.Name));
        }

        return new CheckoutSearch(searched, found) { Start = started };
    }

    /// <inheritdoc />
    public async Task<CheckoutSearch?> FindBelowAsync(Uri registry, string folder, CancellationToken cancellationToken) =>
        _facts.Resolve(folder) is { IsGit: true } ? null : await FindAsync(registry, [folder], null, cancellationToken);

    private static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
