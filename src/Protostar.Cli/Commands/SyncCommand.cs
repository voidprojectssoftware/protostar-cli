using System.ComponentModel;
using Protostar.Cli.Capture;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Setup;
using Protostar.Cli.Sync;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar sync [NAME]</c>: pushes, then pulls, skills, agents and memory (personal, and the current project's), with one summary; with a name, only what is in that cluster.</summary>
/// <remarks>The steps are in <see cref="SyncService"/> and the output in <see cref="SyncPresenter"/>.</remarks>
internal sealed class SyncCommand : AsyncCommand<SyncCommand.Settings>
{
    private readonly ISyncService _sync;
    private readonly IHarnessCatalog _catalog;

    public SyncCommand(ISyncService sync, IHarnessCatalog catalog)
    {
        _sync = sync;
        _catalog = catalog;
    }

    public sealed class Settings : MemorySettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("Keep to this cluster. See CLUSTERS below.")]
        public string? Name { get; init; }

        [CommandOption("-y|--yes")]
        [Description("Install what is new and apply the cluster's settings.")]
        public bool Yes { get; init; }

        [CommandOption("--all")]
        [Description("Stop keeping to a cluster and sync everything again.")]
        public bool All { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of the steps.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            All && Name is not null ? ValidationResult.Error("Name a cluster or use --all, not both.") : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        using var ctrlC = new CtrlCCancellation(cancellation);
        var scope = new SyncScope(settings.Registry, settings.HarnessHome, Directory.GetCurrentDirectory())
        {
            Pick = new ClusterPick(settings.Name, settings.All),
        };
        var registry = Waiting.Registry(settings.Registry);
        SyncResult result;
        using (var waiting = Waiting.Start(SetupPresenter.Doing(SetupStep.SignIn, registry)))
        {
            result = await _sync.RunAsync(scope, SyncPresenter.StepFinished(_catalog, CaptureRecords.Append, settings.Json), ctrlC.Token,
                step => waiting.Say(SetupPresenter.Doing(step, registry)),
                ConfigurationPresenter.AskForCluster(settings.Yes, !Terminal.CanAsk, settings.Json),
                settings.Yes || settings.Json || !Terminal.CanAsk ? null : SyncPresenter.AskNew);
        }
        return settings.Json ? SyncJson.Render(result, _catalog) : SyncPresenter.Render(result, scope.Pick);
    }
}
