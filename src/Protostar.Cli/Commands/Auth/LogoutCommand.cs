using System.ComponentModel;
using Protostar.Cli.Auth;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands.Auth;

/// <summary>
/// <c>protostar auth logout</c>: removes the stored session for the registry from the credential store, and with it the
/// administrator's sign-in kept beside it.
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

    public sealed class Settings : AuthSettings
    {
        [CommandOption("--json")]
        [Description("Print one JSON object instead of text.")]
        public bool Json { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellation)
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

        var authority = registry.GetLeftPart(UriPartial.Authority);
        if (_environment.IsSet && !settings.Json)
            AnsiConsole.MarkupLine($"[{Theme.Warn}]{AuthConstants.TokenEnvVar} is set[/], and its access token stays in use until you unset it.");

        StoredToken? stored;
        try
        {
            stored = _tokens.Load(registry);
        }
        catch (CredentialsUnreadableException ex)
        {
            if (settings.Json)
                return SessionsJson.Error(SignInPresenter.CredentialsUnusable, $"Not signed out of {authority}. {ex.Message}");
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not signed out[/] of [{Theme.Muted}]{Markup.Escape(authority)}[/]. {Markup.Escape(ex.Message)}");
            return 1;
        }

        if (stored is null)
        {
            if (settings.Json)
                return SignInPresenter.RenderLogoutJson(authority, signedOut: false, accessToken: false, _environment.IsSet);
            AnsiConsole.MarkupLine($"Not signed in to [{Theme.Muted}]{Markup.Escape(authority)}[/].");
            return 0;
        }

        if (!_tokens.Delete(registry))
        {
            if (settings.Json)
                return SessionsJson.Error(SignInPresenter.CredentialsUnusable, $"Not signed out of {authority}: could not remove the sign-in from {ProtostarPaths.CredentialsFile()}, so this machine is still signed in. Check that you can write to it and that nothing else has it open.");
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not signed out[/] of [{Theme.Muted}]{Markup.Escape(authority)}[/]: could not remove the sign-in from [{Theme.Muted}]{Markup.Escape(ProtostarPaths.CredentialsFile())}[/], so this machine is still signed in.");
            AnsiConsole.MarkupLine($"[{Theme.Muted}]Check that you can write to it and that nothing else has it open, then run `protostar auth logout` again.[/]");
            return 1;
        }

        if (settings.Json)
            return SignInPresenter.RenderLogoutJson(authority, signedOut: true, stored.IsAccessToken, _environment.IsSet);
        // The administrator's sign-in is kept in the same record, so it went with it (registry ADR 0021).
        var administrator = stored.Administrator is not null ? ", the administrator's sign-in included" : "";
        AnsiConsole.MarkupLine($"{Theme.Done}[{Theme.Ok}]Signed out[/] of [{Theme.Muted}]{Markup.Escape(authority)}[/]{administrator}.");
        // Removing it here does not stop it working anywhere else it was pasted.
        if (stored.IsAccessToken)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]The access token was removed from this machine and still works until it expires. `protostar auth token revoke NAME` on a machine signed in through the browser stops it.[/]");
        return 0;
    }
}
