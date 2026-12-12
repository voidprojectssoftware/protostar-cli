using System.ComponentModel;
using Protostar.Cli.Capture;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sync;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar sync</c>: pushes, then pulls, skills, agents and memory (personal, and the current project's), with one summary.</summary>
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

    public sealed class Settings : MemorySettings;

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        using var ctrlC = new CtrlCCancellation(cancellation);
        var scope = new SyncScope(settings.Registry, settings.HarnessHome, Directory.GetCurrentDirectory());
        return SyncPresenter.Render(await _sync.RunAsync(scope, SyncPresenter.StepFinished(_catalog, CaptureRecords.Append), ctrlC.Token));
    }
}
