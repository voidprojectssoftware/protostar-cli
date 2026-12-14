using System.ComponentModel;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Update;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar update</c>: replaces the installed binary with the newest release.</summary>
/// <remarks>The exit codes, which a Dockerfile or script reads, are <see cref="UpdatePresenter.ExitCode"/>.</remarks>
internal sealed class UpdateCommand : AsyncCommand<UpdateCommand.Settings>
{
    private readonly IUpdateService _update;
    private readonly WhatsNewNotice _whatsNew;

    public UpdateCommand(IUpdateService update, WhatsNewNotice whatsNew)
    {
        _update = update;
        _whatsNew = whatsNew;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--check")]
        [Description("Only say whether there is a newer version. Changes nothing. Exits 0 when this is the newest, 100 when there is a newer one, 3 when this build cannot check (a development build), 1 when the check failed.")]
        public bool Check { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object: outcome (updated, alreadyNewest, available, refused, failed, stopped), channel, from, to, path, problem, installer. See docs/reference/json-output.md.")]
        public bool Json { get; init; }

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
        var result = await UpdatePresenter.WithProgressAsync(progress => _update.RunAsync(settings.Track, settings.Check, progress, ctrlC.Token), settings.Json);
        var exit = settings.Json ? UpdatePresenter.RenderJson(result) : UpdatePresenter.Render(result, settings.Track);

        // The notes were just printed, so the first run of the new version need not print them again.
        if (result is { Outcome: UpdateOutcome.Updated, News: not null, To: { } installed })
            _whatsNew.Seen(installed);
        return exit;
    }
}
