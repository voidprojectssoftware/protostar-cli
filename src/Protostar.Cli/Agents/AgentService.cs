using Protostar.Cli.Harness;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Agents;

/// <summary>The custom agents found on this machine, or why none could be looked for.</summary>
/// <param name="Agents">The agents with a name, personal first, then by name.</param>
/// <param name="Failure">Why the query did not run; <see cref="SkillQueryFailure.None"/> when it did.</param>
/// <param name="OffendingHarnessId">The <c>--harness</c> id behind a failure.</param>
internal sealed record AgentDiscoveryResult(IReadOnlyList<DiscoveredAgent> Agents, SkillQueryFailure Failure, string? OffendingHarnessId);

/// <summary>Finds the custom agents on this machine, without the registry: what <c>agents list --local</c> shows.</summary>
internal interface IAgentService
{
    /// <summary>
    /// The personal agents of the selected harness(es) plus, when <paramref name="projectStart"/> is given, the agents of
    /// the project containing it. <paramref name="harnessId"/> limits it to one harness; <c>null</c> asks every harness
    /// with custom agents.
    /// </summary>
    AgentDiscoveryResult Discover(string? harnessId, string? harnessHome, string? projectStart);
}

/// <summary>Production <see cref="IAgentService"/>, the agents' copy of <see cref="SkillService"/>.</summary>
internal sealed class AgentService : IAgentService
{
    private readonly IHarnessCatalog _catalog;

    public AgentService(IHarnessCatalog catalog) => _catalog = catalog;

    /// <inheritdoc />
    public AgentDiscoveryResult Discover(string? harnessId, string? harnessHome, string? projectStart)
    {
        IReadOnlyList<IHarness> harnesses;
        if (harnessId is null)
            harnesses = [.. _catalog.All.Where(h => h is IAgentCapability)];
        else if (_catalog.ById(harnessId) is not { } harness)
            return new AgentDiscoveryResult([], SkillQueryFailure.UnknownHarness, harnessId);
        else if (harness is not IAgentCapability)
            return new AgentDiscoveryResult([], SkillQueryFailure.Unsupported, harnessId);
        else
            harnesses = [harness];

        // A file without a name is not an agent Claude Code loads; push says why it refuses one, a list leaves it out.
        var agents = harnesses
            .SelectMany(h => h.TryLocate(harnessHome, out var location) ? ((IAgentCapability)h).DiscoverAgents(location, projectStart) : [])
            .Where(a => a.Name is not null)
            .OrderBy(a => a.Scope)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new AgentDiscoveryResult(agents, SkillQueryFailure.None, null);
    }
}
