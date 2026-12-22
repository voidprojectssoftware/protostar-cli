using System.ComponentModel;
using Protostar.Cli.Administration;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Machines;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands.Auth;

/// <summary>
/// <c>protostar auth login</c>: signs in to the registry through the browser, or with an access token, and stores the session.
/// </summary>
/// <remarks>The flows live in <see cref="SignInService"/>; the browser one is shared with <c>protostar setup</c>.</remarks>
internal sealed class LoginCommand : AsyncCommand<LoginCommand.Settings>
{
    private readonly ISignInService _signIn;
    private readonly IRegistryTrust _trust;

    private readonly IEnvironmentToken _environment;
    private readonly IMachineService _machines;
    private readonly IHarnessCatalog _catalog;
    private readonly IMachineIdentity _identity;
    private readonly IAdministrationService _administration;

    public LoginCommand(
        ISignInService signIn, IEnvironmentToken environment, IMachineService machines, IHarnessCatalog catalog, IMachineIdentity identity, IRegistryTrust trust,
        IAdministrationService administration)
    {
        _administration = administration;
        _trust = trust;
        _identity = identity;
        _signIn = signIn;
        _environment = environment;
        _machines = machines;
        _catalog = catalog;
    }

    public sealed class Settings : AuthSettings
    {
        [CommandOption("--provider <NAME>")]
        [Description("Sign in with this provider, such as github.")]
        public string? Provider { get; init; }

        [CommandOption("--no-browser")]
        [Description("Print the sign-in URL instead of opening a browser.")]
        public bool NoBrowser { get; init; }

        [CommandOption("--timeout <SECONDS>")]
        [Description("Seconds to wait for the browser sign-in (300).")]
        public int TimeoutSeconds { get; init; } = 300;

        [CommandOption("--token <TOKEN>")]
        [Description("Sign in with an access token instead of a browser.")]
        public string? Token { get; init; }

        [CommandOption("--token-stdin")]
        [Description("Read the access token from standard input.")]
        public bool TokenStdin { get; init; }

        [CommandOption("--trust-certificate <KEY>")]
        [Description("Trust the registry's certificate if its key is this.")]
        public string? TrustCertificate { get; init; }

        [CommandOption("--machine-name <NAME>")]
        [Description("This machine's name in the registry.")]
        public string? MachineName { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of text. Needs --token or --token-stdin.")]
        public bool Json { get; init; }

        [CommandOption("--admin")]
        [Description("Sign in as the registry's administrator, for `protostar registry`.")]
        public bool Admin { get; init; }

        public override ValidationResult Validate() =>
            Admin && (Token is not null || TokenStdin || Json || MachineName is not null)
                ? ValidationResult.Error("--admin signs in as the administrator in a browser, beside the sign-in this machine has. It takes --provider, --no-browser and --timeout only.") :
            Json && Token is null && !TokenStdin ? ValidationResult.Error("--json signs in with an access token, given with --token or --token-stdin: the browser sign-in needs a person.") :
            MachineName is not null && Machines.MachineName.Check(MachineName, "--machine-name") is { } badName ? ValidationResult.Error(badName) :
            Token is not null && TokenStdin ? ValidationResult.Error("Give the access token with --token or --token-stdin, not both.")
            : (Token is not null || TokenStdin) && (Provider is not null || NoBrowser) ? ValidationResult.Error("--provider and --no-browser are for the browser sign-in, not an access token.")
            : TokenStdin && !TokenInput.Available ? ValidationResult.Error("--token-stdin reads the access token from a pipe or a file, such as `protostar auth login --token-stdin < token.txt`.")
            : CertificatePresenter.Problem(TrustCertificate) is { } badKey ? ValidationResult.Error(badKey)
            : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(settings.Registry);
        }
        catch (FormatException ex)
        {
            if (settings.Json)
                return SessionsJson.Error(SessionsJson.InvalidRegistry, ex.Message);
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(ex.Message)}[/]");
            return 1;
        }

        // A sign-in would be stored and then ignored, so say so rather than open a browser.
        if (_environment.IsSet)
        {
            if (settings.Json)
                return SessionsJson.Error(SessionsJson.AccessTokenInUse, $"{AuthConstants.TokenEnvVar} is set, and its access token is used instead of any sign-in. Unset it to sign in here.");
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{AuthConstants.TokenEnvVar} is set[/], and its access token is used instead of any sign-in. Unset it to sign in here.");
            return 1;
        }

        // Before the token is read, let alone sent.
        await CertificatePresenter.SettleAsync(_trust, settings.Registry, settings.TrustCertificate, yes: false, settings.Json, cancellation);

        if (settings.Token is not null || settings.TokenStdin)
        {
            var value = settings.Token ?? await TokenInput.ReadAsync(cancellation);
            var signedIn = await Waiting.ForAsync($"Signing in to {Waiting.Registry(settings.Registry)}", () => _signIn.SignInWithTokenAsync(registry, value.Trim(), cancellation));
            var named = signedIn.Succeeded ? await NameAsync(settings, cancellation) : null;
            if (settings.Json)
            {
                // Signed in, but not named as --machine-name asked: the rename's error object says why.
                if (named is { Renamed: false })
                    return MachinesPresenter.RenderRenameJson(named, _catalog);
                return SignInPresenter.RenderLoginJson(signedIn, named?.Name ?? (signedIn.Succeeded ? _identity.Get().Name : null));
            }

            var exit = SignInPresenter.RenderTokenSignIn(signedIn, named is { Renamed: true } ? named.Name : signedIn.Succeeded ? _identity.Get().Name : null);
            return exit != 0 || named is null or { Renamed: true } ? exit : MachinesPresenter.RenderRename(named, _catalog);
        }

        var options = new SignInOptions(settings.Provider, settings.NoBrowser, TimeSpan.FromSeconds(settings.TimeoutSeconds));
        if (settings.Admin)
        {
            return AdministrationPresenter.RenderAdministratorSignIn(await Waiting.ForAsync(
                $"Signing in to {Waiting.Registry(settings.Registry)} as the administrator", () => _administration.SignInAsync(settings.Registry, options, cancellation)));
        }

        var signIn = SignInPresenter.RenderSignIn(await Waiting.ForAsync($"Signing in to {Waiting.Registry(settings.Registry)}", () => _signIn.SignInAsync(registry, options, cancellation)));
        // Registry ADR 0020: the first account on a new registry administers it. Said here, where the person first connects, with what to do next;
        // nothing at all from a registry too old to say.
        if (signIn == 0)
            AdministrationPresenter.RenderSignedIn(await _administration.SignedInAccountAsync(registry, cancellation));
        return signIn == 0 && await NameAsync(settings, cancellation) is { } renamed ? MachinesPresenter.RenderRename(renamed, _catalog) : signIn;
    }

    // Names this machine as --machine-name asks, once signed in; null without it.
    private async Task<MachineRenameResult?> NameAsync(Settings settings, CancellationToken cancellation) => settings.MachineName is { } name
        ? await Waiting.ForAsync($"Naming this machine on {Waiting.Registry(settings.Registry)}", () => _machines.RenameAsync(settings.Registry, name.Trim(), null, cancellation))
        : null;
}
