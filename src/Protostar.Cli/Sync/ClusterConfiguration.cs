using Protostar.Cli.Configurations;

namespace Protostar.Cli.Sync;

/// <summary>What the person said to a cluster's configuration after its preview.</summary>
internal enum PullAnswer
{
    /// <summary>Write it all, entries tied to the configuration's machine included (<c>--yes</c>, or yes to both questions).</summary>
    Write,

    /// <summary>Write it, but not the entries tied to the configuration's machine.</summary>
    WriteUntied,

    /// <summary>Write nothing, as asked.</summary>
    Declined,

    /// <summary>Write nothing: there was no terminal to ask on and no <c>--yes</c>.</summary>
    NoTerminal,
}

/// <summary>What a <c>sync</c> or <c>setup</c> did with the configuration its cluster carries (registry ADR 0004, cli#215).</summary>
/// <param name="Cluster">The cluster's name.</param>
/// <param name="Configuration">The configuration's name.</param>
/// <remarks>The same plan and apply as <c>configs pull NAME</c>, never with <c>--force</c>: a conflict is left for the person.</remarks>
internal sealed record ClusterConfigurationResult(string Cluster, string Configuration)
{
    /// <summary>The plan, or why there is none.</summary>
    public ConfigRun<PullPlan>? Planned { get; init; }

    /// <summary>The answer to the preview; <c>null</c> when nothing was asked.</summary>
    public PullAnswer? Answer { get; init; }

    /// <summary>What was written; <c>null</c> when nothing was.</summary>
    public ConfigPulled? Pulled { get; init; }

    /// <summary>How many entries changed here and in the configuration since the last apply, left as they are here.</summary>
    public int Conflicts => Planned?.Value?.Items.Count(i => i.Step == ApplyStep.Conflict && i.Write is not null) ?? 0;

    /// <summary>How many entries would have been written had there been a terminal to ask on.</summary>
    public int Unasked => Answer == PullAnswer.NoTerminal ? Planned!.Value!.Chosen(force: false, flagged: true).Count : 0;

    /// <summary>How many choices are left to the person: the unasked apply as one, and each conflict.</summary>
    public int Decisions => (Unasked > 0 ? 1 : 0) + Conflicts;
}
