using Protostar.Cli.Auth;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands.Auth;

/// <summary>
/// <c>protostar auth logout</c>: removes the stored session for the registry from the credential store.
/// </summary>
/// <remarks>
/// The saved default registry is kept: it says which registry to use, not who is signed in, so after a logout
/// the next <c>auth login</c> and every hook still go to the same registry.
/// </remarks>
internal sealed class LogoutCommand : Command<LogoutCommand.Settings>
{
    private readonly ITokenStore _tokens;

    private readonly IEnvironmentToken _environment;

    public LogoutCommand(ITokenStore tokens, IEnvironmentToken environment)
    {
        _tokens = tokens;
        _environment = environment;
    }

    public sealed class Settings : AuthSettings;

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellation)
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

        var authority = registry.GetLeftPart(UriPartial.Authority);
        if (_environment.IsSet)
            AnsiConsole.MarkupLine($"[{Theme.Warn}]{AuthConstants.TokenEnvVar} is set[/], and its access token stays in use until you unset it.");

        if (_tokens.Load(registry) is not { } stored)
        {
            AnsiConsole.MarkupLine($"Not logged in to [{Theme.Muted}]{Markup.Escape(authority)}[/].");
            return 0;
        }

        _tokens.Delete(registry);
        AnsiConsole.MarkupLine($"{Theme.Done}[{Theme.Ok}]Signed out[/] of [{Theme.Muted}]{Markup.Escape(authority)}[/].");
        // Removing it here does not stop it working anywhere else it was pasted.
        if (stored.IsAccessToken)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]The access token was removed from this machine and still works until it expires. `protostar auth token revoke NAME` on a machine signed in through the browser stops it.[/]");
        return 0;
    }
}
