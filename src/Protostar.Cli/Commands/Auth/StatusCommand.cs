using System.ComponentModel;
using Protostar.Cli.Auth;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands.Auth;

/// <summary>
/// <c>protostar auth status</c>: reports which registry is in use and why, whether there is a stored session for it and,
/// if reachable, verifies it with the registry (refreshing an expired access token when possible).
/// Works offline: with no stored session it reports "Not signed in" and exits 1.
/// </summary>
internal sealed class StatusCommand : AsyncCommand<StatusCommand.Settings>
{
    private readonly ISignInService _signIn;

    public StatusCommand(ISignInService signIn) => _signIn = signIn;

    public sealed class Settings : AuthSettings
    {
        [CommandOption("--json")]
        [Description("Print one JSON object instead of the text: ok, registry, registrySource and signIn, as `protostar status --json` names them. See docs/reference/json-output.md.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        ResolvedRegistry registry;
        try
        {
            registry = RegistryEndpoint.ResolveWithSource(settings.Registry);
        }
        catch (FormatException ex)
        {
            if (settings.Json)
                return SessionsJson.Error(SessionsJson.InvalidRegistry, ex.Message);
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(ex.Message)}[/]");
            return 1;
        }

        return SignInPresenter.RenderStatus(await Waiting.ForAsync($"Checking your sign-in with {Waiting.Registry(settings.Registry)}", () => _signIn.CheckAsync(registry.Url, cancellation)), registry.Source, settings.Json);
    }
}
