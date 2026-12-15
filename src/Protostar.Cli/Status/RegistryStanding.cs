using Protostar.Cli.Agents;
using Protostar.Cli.Configurations;
using Protostar.Cli.Memory;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Status;

/// <summary>The four kinds of thing kept both here and in the registry, as <c>protostar status</c> compares them.</summary>
internal enum StandingKind
{
    Skills,
    Agents,
    Memory,
    Settings,
}

/// <summary>How one kind stands here against the registry: counts of items in step, ahead here, behind here, and needing a decision.</summary>
/// <param name="InStep">Items here exactly as the registry has them.</param>
/// <param name="Ahead">Items changed or made here that the registry does not have yet: a push takes them up.</param>
/// <param name="Behind">Items the registry has newer, or that are not here yet: a pull brings them down.</param>
/// <param name="Decisions">Items changed on both sides, or removed in the registry while kept here: only the person can choose.</param>
/// <param name="Problem">Why the registry could not be asked about this kind; the counts are then all 0.</param>
internal sealed record KindStanding(StandingKind Kind, int InStep, int Ahead, int Behind, int Decisions, string? Problem = null)
{
    /// <summary>The one command that brings this kind level, or shows the choices; <c>null</c> when it is level, or was not asked.</summary>
    public string? Fix => Problem is not null ? null
        : Decisions > 0 ? Kind switch
        {
            StandingKind.Skills => "protostar skills list",
            StandingKind.Agents => "protostar agents list",
            _ => "protostar memories list",
        }
        : Ahead > 0 && Behind > 0 ? "protostar sync"
        : Ahead > 0 ? $"protostar {Command} push"
        : Behind > 0 ? $"protostar {Command} pull"
        : null;

    private string Command => Kind switch
    {
        StandingKind.Skills => "skills",
        StandingKind.Agents => "agents",
        StandingKind.Memory => "memories",
        _ => "configs",
    };
}

/// <summary>Compares this machine with the registry for skills, agents, memory and settings, for <c>protostar status</c>.</summary>
/// <remarks>
/// One pass of the requests the list commands make (lists and sync state, never content), so it stays quick: skills and
/// agents as <c>skills list</c> and <c>agents list</c> compare them, memory as <c>memories list</c> lists the projects that
/// have a memory folder here, and settings from this machine alone, against the fingerprint of its last backup. Sessions
/// are not compared: there can be thousands, and status already says what is pending.
/// </remarks>
internal interface IRegistryStanding
{
    /// <summary>One standing per <see cref="StandingKind"/>, in its order.</summary>
    /// <param name="registry">The <c>--registry</c> option, resolved as every command resolves it.</param>
    /// <param name="harnessHome">Override the harness config root.</param>
    /// <param name="start">The folder status runs in, whose project's skills, agents and memory count too.</param>
    Task<IReadOnlyList<KindStanding>> CompareAsync(string? registry, string? harnessHome, string start, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="IRegistryStanding"/>, over the services the list commands use.</summary>
internal sealed class RegistryStanding : IRegistryStanding
{
    private readonly ISkillPullService _skills;
    private readonly IAgentPullService _agents;
    private readonly IMemorySyncService _memory;
    private readonly IConfigurationService _settings;

    public RegistryStanding(ISkillPullService skills, IAgentPullService agents, IMemorySyncService memory, IConfigurationService settings)
    {
        _skills = skills;
        _agents = agents;
        _memory = memory;
        _settings = settings;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KindStanding>> CompareAsync(string? registry, string? harnessHome, string start, CancellationToken cancellationToken)
    {
        var skills = await _skills.CompareAsync(new SkillRemoteRequest(null, harnessHome, registry, start), cancellationToken);
        var agents = await _agents.CompareAsync(new AgentRemoteRequest(null, harnessHome, registry, start), cancellationToken);
        var memory = await _memory.ListAsync(new MemoryListRequest(registry, harnessHome, null, LocalOnly: false, start, HereOnly: true), cancellationToken);
        return
        [
            skills.Failure == SkillPullRunFailure.None ? Of(StandingKind.Skills, skills.Skills.Select(s => Place(s.State))) : Unasked(StandingKind.Skills, skills.Detail),
            agents.Failure == AgentPullRunFailure.None ? Of(StandingKind.Agents, agents.Agents.Select(a => Place(a.State))) : Unasked(StandingKind.Agents, agents.Detail),
            memory.Failure == SessionSyncFailure.None ? Of(StandingKind.Memory, Places(memory)) : Unasked(StandingKind.Memory, memory.Detail),
            _settings.Changed(registry, harnessHome) ? new KindStanding(StandingKind.Settings, 0, 1, 0, 0) : new KindStanding(StandingKind.Settings, 1, 0, 0, 0),
        ];
    }

    /// <summary>Where each item stands, counted.</summary>
    internal static KindStanding Of(StandingKind kind, IEnumerable<ItemPlace?> places)
    {
        var all = places.OfType<ItemPlace>().ToList();
        return new KindStanding(kind, all.Count(p => p == ItemPlace.InStep), all.Count(p => p == ItemPlace.Ahead),
            all.Count(p => p == ItemPlace.Behind), all.Count(p => p == ItemPlace.Decision));
    }

    private static KindStanding Unasked(StandingKind kind, string? detail) =>
        new(kind, 0, 0, 0, 0, detail ?? "the registry could not be asked");

    /// <summary>Where a skill stands; <c>null</c> for another project's, which is never synced here.</summary>
    internal static ItemPlace? Place(SkillSyncState state) => state switch
    {
        SkillSyncState.UpToDate => ItemPlace.InStep,
        SkillSyncState.LocalChanges or SkillSyncState.LocalOnly => ItemPlace.Ahead,
        SkillSyncState.NotInstalled or SkillSyncState.UpdateAvailable => ItemPlace.Behind,
        SkillSyncState.OtherProject => null,
        _ => ItemPlace.Decision,
    };

    /// <summary>Where an agent stands; <c>null</c> for another project's.</summary>
    internal static ItemPlace? Place(AgentSyncState state) => state switch
    {
        AgentSyncState.UpToDate => ItemPlace.InStep,
        AgentSyncState.LocalChanges or AgentSyncState.LocalOnly => ItemPlace.Ahead,
        AgentSyncState.NotInstalled or AgentSyncState.UpdateAvailable => ItemPlace.Behind,
        AgentSyncState.OtherProject => null,
        _ => ItemPlace.Decision,
    };

    /// <summary>Where each memory file of a project with a memory folder here stands.</summary>
    /// <remarks>
    /// A file here compares its synced version with the registry's newest; one only in the registry is behind, unless this
    /// machine told the registry it deleted it. Files too large to back up, or moved to another project, never sync from here.
    /// </remarks>
    internal static IEnumerable<ItemPlace?> Places(MemoryListResult list)
    {
        foreach (var project in list.Projects.Where(p => p.Files.Any(f => f.Copies.Any(c => c.State is not null))))
        {
            foreach (var file in project.Files)
            {
                var here = file.Copies.FirstOrDefault(c => c.State is not null);
                var newer = here?.Version is { } synced && file.Latest > synced;
                yield return here?.State switch
                {
                    null when file.DeletedAt is not null || file.Erased || file.Copies.Any(c => c.ThisMachine && c.DeletedAt is not null) => null,
                    null => ItemPlace.Behind,
                    MemoryLocalState.BackedUp => newer ? ItemPlace.Behind : ItemPlace.InStep,
                    MemoryLocalState.Changed when newer => ItemPlace.Decision,
                    MemoryLocalState.New or MemoryLocalState.Changed or MemoryLocalState.DeletedHere or MemoryLocalState.Missing => ItemPlace.Ahead,
                    MemoryLocalState.ConflictCopy => ItemPlace.Decision,
                    _ => null,
                };
            }
        }
    }
}

/// <summary>Where one item stands here against the registry.</summary>
internal enum ItemPlace
{
    InStep,
    Ahead,
    Behind,
    Decision,
}
