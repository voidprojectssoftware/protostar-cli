using System.ComponentModel;
using Protostar.Cli.Auth;
using Protostar.Cli.Machines;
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
    private readonly IAccountMachines _machines;

    public StatusCommand(ISignInService signIn, IAccountMachines machines)
    {
        _signIn = signIn;
        _machines = machines;
    }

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

        var (check, machines) = await Waiting.ForAsync($"Checking your sign-in with {Waiting.Registry(settings.Registry)}", async () =>
        {
            var check = await _signIn.CheckAsync(registry.Url, cancellation);
            // Only text says whose the account is; --json keeps its shape.
            int? machines = check.Verification == SessionVerification.Verified && !settings.Json ? await _machines.CountAsync(registry.Url, cancellation) : null;
            return (check, machines);
        });
        return SignInPresenter.RenderStatus(check, registry.Source, settings.Json, machines);
    }
}
