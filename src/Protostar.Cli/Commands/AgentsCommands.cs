using System.ComponentModel;
using Protostar.Cli.Agents;
using Protostar.Cli.Capture;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Install;
using Protostar.Cli.Registry;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar agents push [NAME...]</c>: backs up local custom agents to the registry.</summary>
/// <remarks>
/// With no names it pushes every agent found: personal ones, and the project's when run inside one. With the hidden
/// <c>--from-hook</c> it is the background push the capture hook starts at <c>SessionEnd</c> (see <see cref="BackgroundPush"/>):
/// detached, trusting the ledger, and writing to <c>capture.log</c> instead of the console.
/// </remarks>
internal sealed class AgentsPushCommand : AsyncCommand<AgentsPushCommand.Settings>
{
    private readonly IAgentPushService _push;
    private readonly IHarnessCatalog _catalog;
    private readonly IClusterChoice _clusters;

    public AgentsPushCommand(IAgentPushService push, IHarnessCatalog catalog, IClusterChoice clusters)
    {
        _clusters = clusters;
        _push = push;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("Agents to back up. Omit to back up every agent.")]
        public string[] Names { get; init; } = [];

        [CommandOption("-H|--harness <ID>")]
        [Description("Only back up agents from this harness id.")]
        public string? Harness { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Claude Code's config folder, instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("The folder whose project agents count too.")]
        public string? Project { get; init; }

        [CommandOption("--personal-only")]
        [Description("Back up only personal agents; skip the project's.")]
        public bool PersonalOnly { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }

        [CommandOption("--force")]
        [Description("Push even if unchanged, over the registry's version.")]
        public bool Force { get; init; }

        [CommandOption("--as <NEW-NAME>")]
        [Description("Push the named agent as a new agent (keep both).")]
        public string? As { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array instead of a table.")]
        public bool Json { get; init; }

        [CommandOption("--from-hook", IsHidden = true)]
        [Description("Run as the capture hook's background push: detached, ledger trusted, output to capture.log.")]
        public bool FromHook { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var request = new AgentPushRequest(
            settings.Names,
            settings.Harness,
            settings.HarnessHome,
            settings.PersonalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory(),
            settings.Registry,
            settings.Force && !settings.FromHook,
            settings.FromHook,
            settings.FromHook ? null : settings.As);

        if (settings.FromHook)
            return await PushFromHookAsync(request, settings.Registry, cancellation);

        return AgentPushPresenter.Render(await Waiting.ForAsync($"Backing up agents to {Waiting.Registry(settings.Registry)}", () => _push.PushAsync(request, cancellation)), _catalog, CaptureRecords.Append, settings.Json);
    }

    // The background push a capture hook starts when an agent changed: silent, exit 0.
    [HookMode("--from-hook")]
    private async Task<int> PushFromHookAsync(AgentPushRequest request, string? registry, CancellationToken cancellation)
    {
        using var hook = HookRun.Enter();
        BackgroundPush.DetachFromTerminal();
        request = request with { Cluster = _clusters.ForHook(registry) };
        LoadedProgram.LoadAll();
        AgentPushRunResult pushed;
        try
        {
            pushed = await _push.PushAsync(request, cancellation);
        }
        catch (RegistryRefusedException)
        {
            return HookQuiet.RegistryRefused();
        }

        return CapturePresenter.RenderBackgroundAgentPush(pushed, TextWriter.Null, CaptureLog.Append, CaptureRecords.AppendFromHook);
    }
}

/// <summary><c>protostar agents list [NAME...]</c>: lists the agents in the registry and on this machine, and how each compares (ADR 0002).</summary>
/// <remarks>
/// Registered under its old name <c>remote</c> too, hidden. With <c>--local</c> it reads only this machine. When the registry
/// cannot be asked it lists this machine's agents, says why the rest is missing and exits 1. The comparison is in
/// <see cref="AgentPullService"/> and the output in <see cref="AgentPullPresenter"/>.
/// </remarks>
internal sealed class AgentsListCommand : AsyncCommand<AgentsListCommand.Settings>
{
    private readonly IAgentPullService _pull;
    private readonly IAgentPushService _push;
    private readonly IAgentService _agents;
    private readonly IHarnessCatalog _catalog;

    public AgentsListCommand(IAgentPullService pull, IAgentPushService push, IAgentService agents, IHarnessCatalog catalog)
    {
        _pull = pull;
        _push = push;
        _agents = agents;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("Agent name(s) to list. Omit to list every agent.")]
        public string[] Names { get; init; } = [];

        [CommandOption("--version <N>")]
        [Description("Compare the named agent with its version N.")]
        public int? Version { get; init; }

        [CommandOption("-H|--harness <ID>")]
        [Description("Only list this harness's agents.")]
        public string? Harness { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Claude Code's config folder, instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("The folder whose project agents to list.")]
        public string? Project { get; init; }

        [CommandOption("--personal-only")]
        [Description("Only personal agents; leave project agents out.")]
        public bool PersonalOnly { get; init; }

        [CommandOption("--local")]
        [Description("Only this machine's agents; the registry is not asked.")]
        public bool Local { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array instead of a table.")]
        public bool Json { get; init; }

        [CommandOption("--ids")]
        [Description("Show each agent's registry id.")]
        public bool Ids { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }

        public override ValidationResult Validate() =>
            Local && Version is not null ? ValidationResult.Error("--version compares with the registry, so it cannot go with --local.")
            : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var projectStart = settings.PersonalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory();
        AgentDiscoveryResult Here() => _agents.Discover(settings.Harness, settings.HarnessHome, projectStart);
        if (settings.Local)
        {
            var here = Here();
            return AgentPullPresenter.RenderLocal(here, settings.Names, failure: null, _catalog, settings.Json, _push.Backups(here.Agents, settings.Registry));
        }

        var request = new AgentRemoteRequest(settings.Harness, settings.HarnessHome, settings.Registry, projectStart, settings.Names, settings.Version);
        var result = await Waiting.ForAsync($"Looking for agents on {Waiting.Registry(settings.Registry)}", () => _pull.CompareAsync(request, cancellation));
        return AgentPullPresenter.RegistryNotAsked(result.Failure)
            ? AgentPullPresenter.RenderLocal(Here(), settings.Names, result, _catalog, settings.Json)
            : AgentPullPresenter.RenderList(result, _catalog, settings.Json, settings.Names, settings.Ids);
    }
}

/// <summary><c>protostar agents pull [NAME...]</c>: installs or updates agents from the registry on this machine.</summary>
/// <remarks>With no names it pulls every agent. The work is in <see cref="AgentPullService"/> and the output in <see cref="AgentPullPresenter"/>.</remarks>
internal sealed class AgentsPullCommand : AsyncCommand<AgentsPullCommand.Settings>
{
    private readonly IAgentPullService _pull;
    private readonly IHarnessCatalog _catalog;

    public AgentsPullCommand(IAgentPullService pull, IHarnessCatalog catalog)
    {
        _pull = pull;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("Agents to pull. Omit to pull every agent.")]
        public string[] Names { get; init; } = [];

        [CommandOption("-H|--harness <ID>")]
        [Description("Only install into this harness id.")]
        public string? Harness { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Claude Code's config folder, instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--project <DIR>")]
        [Description("The folder whose project agents to install.")]
        public string? Project { get; init; }

        [CommandOption("--personal-only")]
        [Description("Only pull personal agents; leave project agents alone.")]
        public bool PersonalOnly { get; init; }

        [CommandOption("--registry <URL>")]
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }

        [CommandOption("--force")]
        [Description("Overwrite local changes with the registry's.")]
        public bool Force { get; init; }

        [CommandOption("--version <N>")]
        [Description("Install version N of the named agent.")]
        public int? Version { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array instead of text.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var projectStart = settings.PersonalOnly ? null : settings.Project ?? Directory.GetCurrentDirectory();
        var request = new AgentPullRequest(settings.Names, settings.Harness, settings.HarnessHome, settings.Registry, settings.Force, projectStart, settings.Version);
        var result = await Waiting.ForAsync($"Pulling agents from {Waiting.Registry(settings.Registry)}", () => _pull.PullAsync(request, cancellation));
        return settings.Json ? AgentChangeJson.Pulled(result, _catalog) : AgentPullPresenter.RenderPull(result, _catalog);
    }
}
