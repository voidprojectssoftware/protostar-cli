using System.ComponentModel;
using Protostar.Cli.Configurations;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Setup;
using Protostar.Cli.Sync;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary><c>protostar setup</c>: signs in, installs hooks, pushes and pulls skills, agents and memory (into checkouts it finds too), backs up this machine's setup, registers the MCP server, and backs up sessions, idempotently.</summary>
/// <remarks>The steps are in <see cref="SetupService"/> and the output in <see cref="SetupPresenter"/>.</remarks>
internal sealed class SetupCommand : AsyncCommand<SetupCommand.Settings>
{
    private readonly ISetupService _setup;
    private readonly IHarnessCatalog _catalog;

    public SetupCommand(ISetupService setup, IHarnessCatalog catalog)
    {
        _setup = setup;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--registry <URL>")]
        [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
        public string? Registry { get; init; }

        [CommandOption("-y|--yes")]
        [Description("Go ahead without asking: setup still prints its plan first, then backs up this machine's sessions, installs what another machine added since the last sync, " +
            "and writes the settings a cluster made with `protostar clusters` shares, if this machine keeps to one. " +
            "Without it, setup shows its plan and asks once on a terminal; with no terminal it goes ahead but leaves the session backup and the cluster's settings. " +
            "Setup never applies another machine's settings on its own. To bring another machine's settings too, add `--settings-from NAME`. " +
            "Without --yes, on a terminal, the plan lists the one other machine's settings, off, and answering s to its question brings them.")]
        public bool Yes { get; init; }

        [CommandOption("--no-browser")]
        [Description("Print the sign-in URL instead of opening a browser automatically.")]
        public bool NoBrowser { get; init; }

        [CommandOption("--provider <NAME>")]
        [Description("Skip the registry's sign-in chooser and go straight to this provider (e.g. github).")]
        public string? Provider { get; init; }

        [CommandOption("--token <TOKEN>")]
        [Description("Sign this machine in with an access token instead of a browser (`protostar auth token create` makes one). " +
            "A value given here is kept in your shell history and shown to other users by ps; --token-stdin is not.")]
        public string? Token { get; init; }

        [CommandOption("--token-stdin")]
        [Description("Like --token, with the access token read from standard input, such as a pipe or a file.")]
        public bool TokenStdin { get; init; }

        [CommandOption("--projects <DIR>")]
        [Description("Also look for checkouts of your registry's projects in this folder, and two levels below it, and bring each one its project's skills, agents and memory. " +
            "Setup always looks in the folder it runs in the same way. Give it more than once for several folders.")]
        public string[] Projects { get; init; } = [];

        [CommandOption("--settings-from <MACHINE>")]
        [Description("Also apply this machine's Claude Code settings from another of your machines, by its name or id, as `protostar configs pull --machine NAME` does. " +
            "Setup shows what would change in its plan first, and writes it on a yes, or with --yes.")]
        public string? SettingsFrom { get; init; }

        [CommandOption("--machine-name <NAME>")]
        [Description("Name this machine in the registry, as history, sessions, search and every table show it. " +
            "Defaults to the host name; with an access token in PROTOSTAR_TOKEN, the token's name. `protostar machines rename` changes it later.")]
        public string? MachineName { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root (testing or a non-default location).")]
        public string? HarnessHome { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object at the end instead of the steps: ok, one record per step, decisions, kept and new. " +
            "Nothing is asked; --yes decides. For agents and scripts; see docs/reference/json-output.md.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            Token is not null && TokenStdin ? ValidationResult.Error("Give the access token with --token or --token-stdin, not both.")
            : (Token is not null || TokenStdin) && (Provider is not null || NoBrowser) ? ValidationResult.Error("--provider and --no-browser are for the browser sign-in, not an access token.")
            : TokenStdin && !Terminal.InputRedirected ? ValidationResult.Error("--token-stdin reads the access token from a pipe or a file, such as `protostar setup --token-stdin < token.txt`.")
            : SettingsFrom is { } from && string.IsNullOrWhiteSpace(from) ? ValidationResult.Error("--settings-from names one of your machines, as `protostar machines` lists them.")
            : MachineName is not null && Machines.MachineName.Check(MachineName, "--machine-name") is { } badName ? ValidationResult.Error(badName)
            : Projects.FirstOrDefault(p => !Directory.Exists(p)) is { } missing ? ValidationResult.Error($"--projects names a folder that does not exist: {missing}")
            : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        // Ctrl+C during the session backup stops it cleanly, with the ledger intact, rather than killing the process.
        using var ctrlC = new CtrlCCancellation(cancellation);
        // Console.In reads synchronously and ignores cancellation, so the read runs on the thread pool, as in `auth login`.
        var token = settings.TokenStdin ? await Task.Run(Console.In.ReadToEnd, CancellationToken.None).WaitAsync(cancellation) : settings.Token;
        var request = new SetupRequest(
            settings.Registry,
            settings.HarnessHome,
            new SignInOptions(settings.Provider, settings.NoBrowser, TimeSpan.FromMinutes(5)),
            settings.Yes,
            CanAsk: !settings.Json && Terminal.CanAsk,
            ProjectStart: Directory.GetCurrentDirectory())
        {
            Token = token?.Trim(),
            Projects = [.. settings.Projects.Select(Path.GetFullPath)],
            MachineName = settings.MachineName?.Trim(),
            SettingsFrom = settings.SettingsFrom?.Trim(),
        };
        var registry = Waiting.Registry(settings.Registry);
        var pushCommand = SetupPresenter.PushCommand(settings.Registry, settings.HarnessHome);
        SetupResult result;
        using (var waiting = Waiting.Start(SetupPresenter.Doing(SetupStep.SignIn, registry)))
        {
            var interaction = (settings.Json
                ? SetupPresenter.Quiet(CaptureRecords.Append)
                : SetupPresenter.Interaction(_catalog, pushCommand, settings.Registry, CaptureRecords.Append)) with
            {
                StepStarted = step => waiting.Say(SetupPresenter.Doing(step, registry)),
                ConfirmConfiguration = ConfigurationPresenter.AskForCluster(settings.Yes, !request.CanAsk, settings.Json),
                ShowPlan = settings.Json ? (_, _) => PlanAnswer.Yes : SetupPresenter.ShowPlan(settings.Yes),
            };
            result = await _setup.RunAsync(request, interaction, ctrlC.Token);
        }
        return settings.Json ? SetupJson.Render(result, _catalog, pushCommand) : SetupPresenter.Render(result);
    }
}
