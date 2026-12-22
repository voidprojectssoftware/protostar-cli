using System.ComponentModel;
using Protostar.Cli.Auth;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands.Auth;

/// <summary><c>protostar auth forget-certificate</c>: forgets the key this machine trusts for a registry.</summary>
/// <remarks>Works offline. The sign-in stays: this is about which server may get it, not who is signed in.</remarks>
internal sealed class ForgetCertificateCommand : Command<ForgetCertificateCommand.Settings>
{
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

        return CertificatePresenter.RenderForgotten(registry, TrustedKeys.Forget(registry), settings.Json);
    }
}
