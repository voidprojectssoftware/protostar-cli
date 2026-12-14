using System.ComponentModel;
using Protostar.Cli.Update;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar changelog</c>: prints the release notes this build carries.</summary>
internal sealed class ChangelogCommand : Command<ChangelogCommand.Settings>
{
    private readonly ReleaseNotes _notes;
    private readonly RunningBuild _build;

    public ChangelogCommand(ReleaseNotes notes, RunningBuild build)
    {
        _notes = notes;
        _build = build;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--since <VERSION>")]
        [Description("Print every release after VERSION up to this one, newest first, instead of this version's notes.")]
        public string? Since { get; init; }

        [CommandOption("--json")]
        [Description("Print the notes as one JSON object (docs/reference/json-output.md).")]
        public bool Json { get; init; }

        internal ReleaseVersion? SinceVersion => ReleaseVersion.Parse(Since?.TrimStart('v'));

        public override ValidationResult Validate() =>
            Since is not null && SinceVersion is null
                ? ValidationResult.Error($"--since must be a version, such as 0.9.0, not \"{Since}\".")
                : ValidationResult.Success();
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ReleaseNotesPresenter.Render(_notes, _build.Version, settings.SinceVersion, settings.Json);
}
