using Protostar.Cli.Clusters;
using Protostar.Cli.Setup;

namespace Protostar.Cli.Unit;

/// <summary>A machine that keeps to no cluster, or whose cluster cannot be used.</summary>
internal sealed class FakeClusterChoice : IClusterChoice
{
    /// <summary>Why the cluster cannot be used.</summary>
    public ClusterProblem? Problem { get; set; }

    /// <summary>What a run has to say about the cluster it kept to.</summary>
    public ClusterReport? Report { get; set; }

    public ClusterStanding? Standing { get; set; }

    public ClusterFilter? Hook { get; set; }

    /// <summary>The configuration the cluster carries.</summary>
    public Protostar.Cli.Registry.RemoteClusterMember? Configuration { get; set; }

    public Task<ClusterOpening> OpenAsync(ClusterRequest request, CancellationToken cancellationToken) => Task.FromResult(new ClusterOpening(Report: Report, Problem: Problem) { Configuration = Configuration });

    public ClusterReport? Finish(ClusterOpening opening, IReadOnlyList<SetupStepResult> steps) => Problem is null ? Report : null;

    public ClusterFilter? ForHook(string? registry) => Hook;

    public Task<ClusterStanding?> StandingAsync(Uri registry, bool ask, CancellationToken cancellationToken) => Task.FromResult(Standing);
}
