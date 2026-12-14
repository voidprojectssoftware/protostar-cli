using System.ComponentModel;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Update;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar update</c>: replaces the installed binary with the newest release, or with the one <c>--version</c> names.</summary>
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
        [Description("Only say whether there is a newer version (with --version, whether that one can be installed). Changes nothing. Exits 0 when this is the newest, 100 when there is a newer one, 3 when this build cannot check (a development build), 1 when the check failed.")]
        public bool Check { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object: outcome (updated, alreadyNewest, alreadyInstalled, available, refused, failed, stopped), channel, from, to, path, problem, installer. See docs/reference/json-output.md.")]
        public bool Json { get; init; }

        [CommandOption("--channel <NAME>")]
        [Description("Take the release from `stable` or `edge`, even an older one. Defaults to the track this version came from, and then never goes back.")]
        public string? Channel { get; init; }

        [CommandOption("--version <VERSION>")]
        [Description("Install exactly this release, such as 0.12.0, older or newer, after checking it as an update is checked. Asks first; --yes does not. A container image pins its version with the install script's --version instead (see the installation docs).")]
        public string? Version { get; init; }

        [CommandOption("-y|--yes")]
        [Description("Install the --version release without asking. Needed when input is not a terminal, and with --json. A plain update never asks.")]
        public bool Yes { get; init; }

        internal ReleaseChannel? Track => Channel switch { "stable" => ReleaseChannel.Stable, "edge" => ReleaseChannel.Edge, _ => null };

        internal ReleaseVersion? Pinned => ReleaseVersion.Parse(Version?.TrimStart('v'));

        public override ValidationResult Validate() =>
            Channel is not null && Track is null ? ValidationResult.Error("--channel must be stable or edge.")
            : Version is not null && Pinned is null ? ValidationResult.Error($"--version needs a release's version, such as 0.12.0, not \"{Version}\".")
            : Version is not null && Channel is not null ? ValidationResult.Error("--version names the release, so it cannot go with --channel.")
            : Version is not null && Json && !Check && !Yes ? ValidationResult.Error("--json cannot ask before installing: add --yes.")
            : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        using var ctrlC = new CtrlCCancellation(cancellation);
        var pinned = settings.Pinned;

        // A chosen version is found first, so the question names a release that exists and says whether it goes back.
        if (pinned is not null && !settings.Check && !settings.Yes)
        {
            var found = await UpdatePresenter.WithProgressAsync(progress => _update.RunAsync(null, pinned, checkOnly: true, progress, ctrlC.Token));
            if (found.Outcome != UpdateOutcome.Available)
                return UpdatePresenter.Render(found, null, check: false, pinned: true);
            if (UpdatePresenter.ConfirmPinned(found, Console.IsInputRedirected) is { } declined)
                return declined;
        }

        var result = await UpdatePresenter.WithProgressAsync(progress => _update.RunAsync(settings.Track, pinned, settings.Check, progress, ctrlC.Token), settings.Json);
        var exit = settings.Json ? UpdatePresenter.RenderJson(result) : UpdatePresenter.Render(result, settings.Track, settings.Check, pinned is not null);

        // The notes were just printed, so the first run of the new version need not print them again.
        if (result is { Outcome: UpdateOutcome.Updated, News: not null, To: { } installed })
            _whatsNew.Seen(installed);
        return exit;
    }
}
