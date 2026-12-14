using System.Collections.Concurrent;

namespace Protostar.Cli.Projects;

/// <summary>Tells whether a checkout is on its repo's default branch, the only branch project skills and agents sync from.</summary>
/// <remarks>
/// Owner's rule on cli#78: project skills and agents sync only in a checkout on the default branch, so a feature-branch
/// checkout or worktree neither pushes its edits nor has its working tree changed by a pull. Global skills and personal
/// agents are not affected.
/// </remarks>
internal interface ICheckoutBranches
{
    /// <summary>Where the checkout holding <paramref name="folder"/> stands against its default branch.</summary>
    /// <remarks>Never throws. Answers are cached per folder for the life of the reader (one CLI run).</remarks>
    CheckoutBranch Of(string folder);
}

/// <summary>Where a checkout stands against its default branch.</summary>
internal enum BranchState
{
    /// <summary>Not in a git work tree (or git is not installed): there are no branches, so it syncs as always.</summary>
    NotGit,

    /// <summary>On the default branch: it syncs.</summary>
    OnDefault,

    /// <summary>On another branch, or a detached <c>HEAD</c>: project skills and agents do not sync here.</summary>
    OffDefault,

    /// <summary>The default branch could not be told, so it syncs as before, and the run says so once.</summary>
    DefaultUnknown,
}

/// <summary>A checkout's branch and its repo's default branch.</summary>
/// <param name="State">Where the checkout stands.</param>
/// <param name="Current">The checked-out branch's short name; <c>null</c> for a detached <c>HEAD</c> or outside git.</param>
/// <param name="Default">The default branch's short name; <c>null</c> when it could not be told.</param>
internal sealed record CheckoutBranch(BranchState State, string? Current, string? Default)
{
    /// <summary>Why nothing of <paramref name="what"/> synced here, as a table row says it; <c>null</c> unless <see cref="BranchState.OffDefault"/>.</summary>
    /// <param name="what">For example "project skills".</param>
    public string? Holds(string what) => State == BranchState.OffDefault
        ? $"{(Current is null ? "On a detached HEAD" : $"On branch {Current}")}; {what} sync only from {Default}."
        : null;

    /// <summary>What a run says once when the default branch could not be told; <c>null</c> otherwise.</summary>
    public string? Unknown(string what) => State == BranchState.DefaultUnknown
        ? $"Could not tell this repo's default branch (no origin/HEAD, and not exactly one of main and master), so {what} synced from " +
          $"{(Current is null ? "a detached HEAD" : $"branch {Current}")} as before. Where the repo has an origin, `git remote set-head origin --auto` sets it."
        : null;
}

/// <summary>Production <see cref="ICheckoutBranches"/>, which runs the <c>git</c> executable.</summary>
/// <remarks>
/// The default branch is <c>refs/remotes/origin/HEAD</c>; without it, <c>main</c> or <c>master</c> when exactly one of
/// them exists locally; otherwise it is unknown. This is stricter than <see cref="ProjectFactsResolver"/>'s default branch,
/// which falls back to any remote or <c>HEAD</c> to find a root commit: here a wrong guess would stop a checkout syncing.
/// </remarks>
internal sealed class CheckoutBranches : ICheckoutBranches
{
    private readonly string _git;
    private readonly ConcurrentDictionary<string, CheckoutBranch> _cache = new(StringComparer.Ordinal);

    public CheckoutBranches()
        : this("git")
    {
    }

    /// <summary>Uses <paramref name="git"/> as the git executable; tests pass one that does not exist.</summary>
    internal CheckoutBranches(string git) => _git = git;

    /// <inheritdoc />
    public CheckoutBranch Of(string folder) => _cache.GetOrAdd(ProjectFactsResolver.NearestExisting(folder), Read);

    private CheckoutBranch Read(string directory)
    {
        if (ProjectFactsResolver.Run(_git, directory, "rev-parse", "--is-inside-work-tree") is not [ "true", ..])
            return new CheckoutBranch(BranchState.NotGit, null, null);

        // symbolic-ref -q exits 1 on a detached HEAD, which Run reports as null.
        var current = ProjectFactsResolver.Run(_git, directory, "symbolic-ref", "-q", "--short", "HEAD")?.FirstOrDefault(l => l.Length > 0);
        var fallback = (ProjectFactsResolver.Run(_git, directory, "for-each-ref", "--format=%(refname:short)", "refs/heads/main", "refs/heads/master") ?? [])
            .Where(l => l.Length > 0).ToList();
        var remoteHead = ProjectFactsResolver.Run(_git, directory, "symbolic-ref", "-q", "refs/remotes/origin/HEAD")?.FirstOrDefault(l => l.Length > 0);
        const string prefix = "refs/remotes/origin/";
        var defaultBranch = remoteHead is not null && remoteHead.StartsWith(prefix, StringComparison.Ordinal) ? remoteHead[prefix.Length..]
            : fallback.Count == 1 ? fallback[0]
            : null;

        if (defaultBranch is null)
            return new CheckoutBranch(BranchState.DefaultUnknown, current, null);
        return new CheckoutBranch(string.Equals(current, defaultBranch, StringComparison.Ordinal) ? BranchState.OnDefault : BranchState.OffDefault, current, defaultBranch);
    }
}
