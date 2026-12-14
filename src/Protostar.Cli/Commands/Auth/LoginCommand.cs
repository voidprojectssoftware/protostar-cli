using System.ComponentModel;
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

    private readonly IEnvironmentToken _environment;
    private readonly IMachineService _machines;
    private readonly IHarnessCatalog _catalog;
    private readonly IMachineIdentity _identity;

    public LoginCommand(ISignInService signIn, IEnvironmentToken environment, IMachineService machines, IHarnessCatalog catalog, IMachineIdentity identity)
    {
        _identity = identity;
        _signIn = signIn;
        _environment = environment;
        _machines = machines;
        _catalog = catalog;
    }

    public sealed class Settings : AuthSettings
    {
        [CommandOption("--provider <NAME>")]
        [Description("Skip the registry's sign-in chooser and go straight to this provider (e.g. github).")]
        public string? Provider { get; init; }

        [CommandOption("--no-browser")]
        [Description("Print the sign-in URL instead of opening a browser automatically.")]
        public bool NoBrowser { get; init; }

        [CommandOption("--timeout <SECONDS>")]
        [Description("How long to wait for the browser sign-in to complete (default 300).")]
        public int TimeoutSeconds { get; init; } = 300;

        [CommandOption("--token <TOKEN>")]
        [Description("Sign this machine in with an access token instead of a browser (`protostar auth token create` makes one). " +
            "A value given here is kept in your shell history and shown to other users by ps; --token-stdin is not.")]
        public string? Token { get; init; }

        [CommandOption("--token-stdin")]
        [Description("Like --token, with the access token read from standard input, such as a pipe or a file.")]
        public bool TokenStdin { get; init; }

        [CommandOption("--machine-name <NAME>")]
        [Description("Name this machine in the registry once signed in, as history, sessions, search and every table show it. " +
            "Defaults to the host name; with an access token in PROTOSTAR_TOKEN, the token's name. `protostar machines rename` changes it later.")]
        public string? MachineName { get; init; }

        public override ValidationResult Validate() =>
            MachineName is not null && Machines.MachineName.Check(MachineName, "--machine-name") is { } badName ? ValidationResult.Error(badName) :
            Token is not null && TokenStdin ? ValidationResult.Error("Give the access token with --token or --token-stdin, not both.")
            : (Token is not null || TokenStdin) && (Provider is not null || NoBrowser) ? ValidationResult.Error("--provider and --no-browser are for the browser sign-in, not an access token.")
            : TokenStdin && !Terminal.InputRedirected ? ValidationResult.Error("--token-stdin reads the access token from a pipe or a file, such as `protostar auth login --token-stdin < token.txt`.")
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
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(ex.Message)}[/]");
            return 1;
        }

        // A sign-in would be stored and then ignored, so say so rather than open a browser.
        if (_environment.IsSet)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{AuthConstants.TokenEnvVar} is set[/], and its access token is used instead of any sign-in. Unset it to sign in here.");
            return 1;
        }

        if (settings.Token is not null || settings.TokenStdin)
        {
            // Console.In reads synchronously and ignores cancellation, so the read runs on the thread pool.
            var value = settings.Token ?? await Task.Run(Console.In.ReadToEnd, CancellationToken.None).WaitAsync(cancellation);
            var signedIn = await Waiting.ForAsync($"Signing in to {Waiting.Registry(settings.Registry)}", () => _signIn.SignInWithTokenAsync(registry, value.Trim(), cancellation));
            var named = signedIn.Succeeded ? await NameAsync(settings, cancellation) : null;
            var exit = SignInPresenter.RenderTokenSignIn(signedIn, named is { Renamed: true } ? named.Name : signedIn.Succeeded ? _identity.Get().Name : null);
            return exit != 0 || named is null or { Renamed: true } ? exit : MachinesPresenter.RenderRename(named, _catalog);
        }

        var options = new SignInOptions(settings.Provider, settings.NoBrowser, TimeSpan.FromSeconds(settings.TimeoutSeconds));
        var signIn = SignInPresenter.RenderSignIn(await Waiting.ForAsync($"Signing in to {Waiting.Registry(settings.Registry)}", () => _signIn.SignInAsync(registry, options, cancellation)));
        return signIn == 0 && await NameAsync(settings, cancellation) is { } renamed ? MachinesPresenter.RenderRename(renamed, _catalog) : signIn;
    }

    // Names this machine as --machine-name asks, once signed in; null without it.
    private async Task<MachineRenameResult?> NameAsync(Settings settings, CancellationToken cancellation) => settings.MachineName is { } name
        ? await Waiting.ForAsync($"Naming this machine on {Waiting.Registry(settings.Registry)}", () => _machines.RenameAsync(settings.Registry, name.Trim(), null, cancellation))
        : null;
}
