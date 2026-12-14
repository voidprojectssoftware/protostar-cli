using Protostar.Cli.Projects;

namespace Protostar.Cli.Sessions;

/// <summary>Where a session from another machine ran, and where its project is checked out on this one.</summary>
/// <param name="Root">The other machine's checkout of the project: the session's working folder, less its place in the project.</param>
/// <param name="Project">The project's name in the registry.</param>
/// <param name="Here">This machine's checkout of the project; <c>null</c> when none was found.</param>
internal sealed record SessionPaths(string Root, string Project, string? Here)
{
    /// <summary>A path the session named, relative to its project when it is under <see cref="Root"/>; otherwise the path as it is.</summary>
    /// <remarks>For display only: nothing stored or searched changes, and <c>--json</c> keeps the path the session recorded.</remarks>
    public string Relative(string path)
    {
        if (path.Length <= Root.Length || !path.StartsWith(Root, StringComparison.Ordinal))
            return path;
        return path[Root.Length] is '/' or '\\' ? path[(Root.Length + 1)..] : path;
    }
}

/// <summary>Finds what <c>sessions show</c> says about a session's paths: the other machine's checkout, and this machine's.</summary>
internal interface ISessionPaths
{
    /// <summary>The session's checkout on the machine it ran on, and this machine's; <c>null</c> for a session of this machine, or one with no project or folder.</summary>
    /// <param name="session">The session shown.</param>
    /// <param name="start">The folder the command runs in: its checkout and the checkouts up to two levels under it are looked at.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <remarks>Never fails: a checkout that cannot be found leaves <see cref="SessionPaths.Here"/> <c>null</c>.</remarks>
    Task<SessionPaths?> GetAsync(OpenedSession session, string start, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="ISessionPaths"/>, over the checkout finder <c>setup</c> uses (cli#272).</summary>
internal sealed class SessionPathFinder : ISessionPaths
{
    private readonly ICheckoutFinder _checkouts;
    private readonly IProjectFactsResolver _facts;
    private readonly IMachineIdentity _machine;

    public SessionPathFinder(ICheckoutFinder checkouts, IProjectFactsResolver facts, IMachineIdentity machine)
    {
        _checkouts = checkouts;
        _facts = facts;
        _machine = machine;
    }

    /// <inheritdoc />
    public async Task<SessionPaths?> GetAsync(OpenedSession session, string start, CancellationToken cancellationToken)
    {
        var transcript = session.Detail.Transcript;
        if (transcript is not { ProjectId: { } projectId, Project: { } project, WorkingDirectory: { Length: > 0 } folder } || transcript.MachineId == _machine.Get().Id)
            return null;
        if (Root(folder, transcript.ProjectSubpath) is not { } root)
            return null;

        // The folder it runs in, its checkout's top, and the checkouts below it, as setup looks for them.
        var roots = new List<string> { start };
        if (_facts.Resolve(start) is { IsGit: true, TopLevel: { } top })
            roots.Insert(0, top);
        var found = await _checkouts.FindAsync(session.Registry, roots, start: null, cancellationToken);
        var here = found.Found.FirstOrDefault(c => c.ProjectId == projectId)?.Directory;
        return new SessionPaths(root, project, here);
    }

    // The checkout's top folder: the working folder less the project subpath ("src/app/"), on either machine's separators.
    private static string? Root(string folder, string? subpath)
    {
        var trimmed = folder.TrimEnd('/', '\\');
        var within = (subpath ?? "").Trim('/', '\\');
        if (within.Length == 0)
            return trimmed;
        var normalized = trimmed.Replace('\\', '/');
        if (!normalized.EndsWith("/" + within.Replace('\\', '/'), StringComparison.Ordinal))
            return null;
        return trimmed[..(trimmed.Length - within.Length - 1)];
    }
}
