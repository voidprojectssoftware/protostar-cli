using Protostar.Cli.Auth;
using Protostar.Cli.Setup;

namespace Protostar.Cli.Sync;

/// <summary>Brings this machine level with the registry: pushes, then pulls, skills, agents and memory.</summary>
/// <remarks>
/// Backs <c>protostar sync</c>. It runs the same <see cref="ISyncSteps"/> as <c>protostar setup</c>, and nothing else: it
/// does not sign in, install hooks, register the MCP server or back up sessions. Harness configuration joins it once
/// epic E4 exists, as one more step after memory.
/// </remarks>
internal interface ISyncService
{
    /// <summary>Checks the stored session, then runs the skills, agents and memory steps in that order, reporting each as it finishes.</summary>
    /// <remarks>Every step runs even when an earlier one failed, so a registry that drops mid-run, or a refusal, is named without hiding the rest.</remarks>
    Task<SyncResult> RunAsync(SyncScope scope, Action<SetupStepResult> stepFinished, CancellationToken cancellationToken);
}

/// <summary>Why a sync did not run its steps.</summary>
internal enum SyncStop
{
    None,

    /// <summary>The <c>--registry</c> URL was not valid; see <see cref="SyncResult.Detail"/>.</summary>
    InvalidRegistry,

    /// <summary>There is no usable session for the registry; <c>protostar setup</c> signs in.</summary>
    NotSignedIn,

    /// <summary>The registry could not be reached to check the session.</summary>
    RegistryUnreachable,
}

/// <summary>The result of a sync.</summary>
/// <param name="Registry">The registry synced with; <c>null</c> when the URL was invalid.</param>
/// <param name="Stop">Why no step ran, or <see cref="SyncStop.None"/>.</param>
/// <param name="Detail">The invalid URL's reason, for <see cref="SyncStop.InvalidRegistry"/>.</param>
/// <param name="Steps">The skills, agents and memory steps, in order; empty when <paramref name="Stop"/> is set.</param>
internal sealed record SyncResult(Uri? Registry, SyncStop Stop, string? Detail, IReadOnlyList<SetupStepResult> Steps)
{
    /// <summary>True when every step ran, none failed and nothing is left for the user to decide.</summary>
    public bool Level => Stop == SyncStop.None && Steps.All(s => s.Outcome is SetupOutcome.Done or SetupOutcome.AlreadyDone or SetupOutcome.Skipped);
}

/// <summary>Production <see cref="ISyncService"/>.</summary>
internal sealed class SyncService : ISyncService
{
    private readonly ISignInService _signIn;
    private readonly ISyncSteps _steps;

    public SyncService(ISignInService signIn, ISyncSteps steps)
    {
        _signIn = signIn;
        _steps = steps;
    }

    /// <inheritdoc />
    public async Task<SyncResult> RunAsync(SyncScope scope, Action<SetupStepResult> stepFinished, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(scope.Registry);
        }
        catch (FormatException ex)
        {
            return new SyncResult(null, SyncStop.InvalidRegistry, ex.Message, []);
        }

        // Checked once up front, so a machine never signed in gets one line naming setup instead of three failed steps.
        var check = await _signIn.CheckAsync(registry, cancellationToken);
        if (check.Verification != SessionVerification.Verified)
        {
            var stop = check.Verification == SessionVerification.Unreachable ? SyncStop.RegistryUnreachable : SyncStop.NotSignedIn;
            return new SyncResult(registry, stop, null, []);
        }

        var steps = new List<SetupStepResult>();
        foreach (var step in new Func<SyncScope, CancellationToken, Task<SetupStepResult>>[] { _steps.SkillsAsync, _steps.AgentsAsync, _steps.MemoryAsync })
        {
            var result = await step(scope, cancellationToken);
            steps.Add(result);
            stepFinished(result);
        }
        return new SyncResult(registry, SyncStop.None, null, steps);
    }
}
