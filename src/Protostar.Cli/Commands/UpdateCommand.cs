using System.ComponentModel;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Update;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar update</c>: replaces the installed binary with the newest release.</summary>
internal sealed class UpdateCommand : AsyncCommand<UpdateCommand.Settings>
{
    private readonly IUpdateService _update;

    public UpdateCommand(IUpdateService update) => _update = update;

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--check")]
        [Description("Only say whether there is a newer version. Changes nothing.")]
        public bool Check { get; init; }

        [CommandOption("--channel <NAME>")]
        [Description("Take the release from `stable` or `edge`, even an older one. Defaults to the track this version came from, and then never goes back.")]
        public string? Channel { get; init; }

        internal ReleaseChannel? Track => Channel switch { "stable" => ReleaseChannel.Stable, "edge" => ReleaseChannel.Edge, _ => null };

        public override ValidationResult Validate() =>
            Channel is not null && Track is null ? ValidationResult.Error("--channel must be stable or edge.") : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        using var ctrlC = new CtrlCCancellation(cancellation);
        var result = await UpdatePresenter.WithProgressAsync(progress => _update.RunAsync(settings.Track, settings.Check, progress, ctrlC.Token));
        return UpdatePresenter.Render(result, settings.Track);
    }
}
