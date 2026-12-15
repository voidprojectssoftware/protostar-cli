using Protostar.Cli.Auth;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>
/// Runs when <c>protostar</c> is invoked with no command: the mark, what protostar is, and the one command to run next.
/// </summary>
/// <remarks>
/// On a machine with no sign-in, the next command is <c>protostar setup</c>, so the first thing a new user runs points at the
/// one step that sets everything up. Once signed in, it is <c>protostar sync</c>. The check reads only this machine's files.
/// </remarks>
internal sealed class DefaultCommand : Command<DefaultCommand.Settings>
{
    private readonly ITokenStore _tokens;
    private readonly IEnvironmentToken _environment;

    public DefaultCommand(ITokenStore tokens, IEnvironmentToken environment)
    {
        _tokens = tokens;
        _environment = environment;
    }

    public sealed class Settings : CommandSettings;

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        Mark.Print(Lines(SignedIn()));
        return 0;
    }

    /// <summary>The lines beside the mark: the version, the tagline, then the command to start with or to run next.</summary>
    internal static string[] Lines(bool signedIn) =>
    [
        $"[{Theme.Accent}]protostar[/] [{Theme.Muted}]v{CliInfo.Version}[/]",
        .. Mark.Fit(CliInfo.Tagline).Select(Markup.Escape),
        "",
        .. signedIn
            ? new[] { $"[{Theme.Accent}]`protostar sync`[/] catches this machine up.", $"[{Theme.Accent}]`protostar --help`[/] lists everything else." }
            : [$"Start here: [{Theme.Accent}]`protostar setup --registry URL`[/]", "It signs you in there and sets this machine up."],
    ];

    // Whether this machine has a sign-in for the registry in use. When that cannot be told, it is treated as signed in, so
    // a broken credentials file is never greeted as a new machine.
    private bool SignedIn()
    {
        try
        {
            return _environment.IsSet || _tokens.Load(RegistryEndpoint.Resolve(null)) is not null;
        }
        catch (Exception e) when (e is FormatException or NoConfigDirException or CredentialsUnreadableException)
        {
            return true;
        }
    }
}
