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

        StoredToken? stored;
        try
        {
            stored = _tokens.Load(registry);
        }
        catch (CredentialsUnreadableException ex)
        {
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not signed out[/] of [{Theme.Muted}]{Markup.Escape(authority)}[/]. {Markup.Escape(ex.Message)}");
            return 1;
        }

        if (stored is null)
        {
            AnsiConsole.MarkupLine($"Not signed in to [{Theme.Muted}]{Markup.Escape(authority)}[/].");
            return 0;
        }

        if (!_tokens.Delete(registry))
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not signed out[/] of [{Theme.Muted}]{Markup.Escape(authority)}[/]: could not remove the sign-in from [{Theme.Muted}]{Markup.Escape(ProtostarPaths.CredentialsFile())}[/], so this machine is still signed in.");
            AnsiConsole.MarkupLine($"[{Theme.Muted}]Check that you can write to it and that nothing else has it open, then run `protostar auth logout` again.[/]");
            return 1;
        }

        AnsiConsole.MarkupLine($"{Theme.Done}[{Theme.Ok}]Signed out[/] of [{Theme.Muted}]{Markup.Escape(authority)}[/].");
        // Removing it here does not stop it working anywhere else it was pasted.
        if (stored.IsAccessToken)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]The access token was removed from this machine and still works until it expires. `protostar auth token revoke NAME` on a machine signed in through the browser stops it.[/]");
        return 0;
    }
}
