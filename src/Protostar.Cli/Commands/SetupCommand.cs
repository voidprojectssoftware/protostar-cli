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
    private readonly IRegistryTrust _trust;
    private readonly IHarnessCatalog _catalog;

    public SetupCommand(ISetupService setup, IHarnessCatalog catalog, IRegistryTrust trust)
    {
        _setup = setup;
        _catalog = catalog;
        _trust = trust;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--registry <URL>")]
        [Description("The registry's URL, instead of the one setup saved.")]
        public string? Registry { get; init; }

        [CommandOption("-y|--yes")]
        [Description("Go ahead without asking. See GOING AHEAD below.")]
        public bool Yes { get; init; }

        [CommandOption("--no-browser")]
        [Description("Print the sign-in URL instead of opening a browser.")]
        public bool NoBrowser { get; init; }

        [CommandOption("--provider <NAME>")]
        [Description("Sign in with this provider, such as github.")]
        public string? Provider { get; init; }

        [CommandOption("--token <TOKEN>")]
        [Description("Sign in with an access token instead of a browser.")]
        public string? Token { get; init; }

        [CommandOption("--token-stdin")]
        [Description("Read the access token from standard input.")]
        public bool TokenStdin { get; init; }

        [CommandOption("--trust-certificate <KEY>")]
        [Description("Trust the registry's certificate if its key is this.")]
        public string? TrustCertificate { get; init; }

        [CommandOption("--projects <DIR>")]
        [Description("Also look for checkouts in this folder. Repeatable.")]
        public string[] Projects { get; init; } = [];

        [CommandOption("--settings-from <MACHINE>")]
        [Description("Also bring this other machine's settings.")]
        public string? SettingsFrom { get; init; }

        [CommandOption("--machine-name <NAME>")]
        [Description("This machine's name in the registry.")]
        public string? MachineName { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Claude Code's config folder, instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of the steps. Asks nothing.")]
        public bool Json { get; init; }

        [CommandOption("--verbose")]
        [Description("Show settings by their keys and full values.")]
        public bool Verbose { get; init; }

        public override ValidationResult Validate() =>
            Token is not null && TokenStdin ? ValidationResult.Error("Give the access token with --token or --token-stdin, not both.")
            : (Token is not null || TokenStdin) && (Provider is not null || NoBrowser) ? ValidationResult.Error("--provider and --no-browser are for the browser sign-in, not an access token.")
            : TokenStdin && !TokenInput.Available ? ValidationResult.Error("--token-stdin reads the access token from a pipe or a file, such as `protostar setup --token-stdin < token.txt`.")
            : SettingsFrom is { } from && string.IsNullOrWhiteSpace(from) ? ValidationResult.Error("--settings-from names one of your machines, as `protostar machines` lists them.")
            : MachineName is not null && Machines.MachineName.Check(MachineName, "--machine-name") is { } badName ? ValidationResult.Error(badName)
            : Projects.FirstOrDefault(p => !Directory.Exists(p)) is { } missing ? ValidationResult.Error($"--projects names a folder that does not exist: {missing}")
            : CertificatePresenter.Problem(TrustCertificate) is { } badKey ? ValidationResult.Error(badKey)
            : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        // Ctrl+C during the session backup stops it cleanly, with the ledger intact, rather than killing the process.
        using var ctrlC = new CtrlCCancellation(cancellation);
        // Before the token is read, let alone sent.
        await CertificatePresenter.SettleAsync(_trust, settings.Registry, settings.TrustCertificate, settings.Yes, settings.Json, ctrlC.Token);
        var token = settings.TokenStdin ? await TokenInput.ReadAsync(cancellation) : settings.Token;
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
                ConfirmConfiguration = ConfigurationPresenter.AskForCluster(settings.Yes, !request.CanAsk, settings.Json, settings.Verbose),
                ShowPlan = settings.Json ? (_, _) => PlanAnswer.Yes : SetupPresenter.ShowPlan(settings.Yes, settings.Verbose),
            };
            result = await _setup.RunAsync(request, interaction, ctrlC.Token);
        }
        return settings.Json ? SetupJson.Render(result, _catalog, pushCommand) : SetupPresenter.Render(result);
    }
}
