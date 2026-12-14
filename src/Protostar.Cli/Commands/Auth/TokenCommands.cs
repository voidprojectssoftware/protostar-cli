using System.ComponentModel;
using System.Globalization;
using Protostar.Cli.Auth;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands.Auth;

/// <summary><c>protostar auth token create</c>: makes an access token for a machine without a browser and shows its value once.</summary>
internal sealed class TokenCreateCommand : AsyncCommand<TokenCreateCommand.Settings>
{
    private readonly IAccessTokenManager _tokens;

    public TokenCreateCommand(IAccessTokenManager tokens) => _tokens = tokens;

    public sealed class Settings : AuthSettings
    {
        private const double MaxDays = 365;

        [CommandOption("--name <NAME>")]
        [Description("What to call the token. Everything that uses it reports as one machine with this name.")]
        public string? Name { get; init; }

        [CommandOption("--read-only")]
        [Description("Make a token that can pull but never change anything: the registry refuses every write with it.")]
        public bool ReadOnly { get; init; }

        [CommandOption("--expires <TIME>")]
        [Description("How long it works, such as 30d, 12h or 45m. At most 365d.")]
        [DefaultValue("90d")]
        public string Expires { get; init; } = "90d";

        /// <summary><see cref="Expires"/> as a time; <c>null</c> when it is not one the registry would take.</summary>
        internal TimeSpan? Lifetime
        {
            get
            {
                if (Expires.Length < 2 || !int.TryParse(Expires[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                    return null;
                // Compared as days before it is a TimeSpan, which overflows on a large number.
                double? days = Expires[^1] switch { 'd' => number, 'h' => number / 24d, 'm' => number / 1440d, _ => null };
                return days is > 0 and <= MaxDays ? TimeSpan.FromMinutes(Math.Round(days.Value * 1440)) : null;
            }
        }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Name) ? ValidationResult.Error("--name is required.")
            : Lifetime is null ? ValidationResult.Error($"--expires takes a time such as 30d, 12h or 45m, at most {MaxDays}d. There are no tokens that never expire.")
            : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        AccessTokenPresenter.RenderCreated(await Waiting.ForAsync($"Creating the access token on {Waiting.Registry(settings.Registry)}", () => _tokens.CreateAsync(settings.Registry, settings.Name!, settings.ReadOnly, settings.Lifetime!.Value, cancellation)));
}

/// <summary><c>protostar auth token list</c>: the user's access tokens, never with their values.</summary>
internal sealed class TokenListCommand : AsyncCommand<TokenListCommand.Settings>
{
    private readonly IAccessTokenManager _tokens;

    public TokenListCommand(IAccessTokenManager tokens) => _tokens = tokens;

    public sealed class Settings : AuthSettings
    {
        [CommandOption("--json")]
        [Description("Print one JSON array, a record per token, instead of a table, for agents and scripts.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        AccessTokenPresenter.RenderList(await Waiting.ForAsync($"Looking for access tokens on {Waiting.Registry(settings.Registry)}", () => _tokens.ListAsync(settings.Registry, cancellation)), settings.Json);
}

/// <summary><c>protostar auth token revoke NAME</c>: stops a token working, from its next request on.</summary>
internal sealed class TokenRevokeCommand : AsyncCommand<TokenRevokeCommand.Settings>
{
    private readonly IAccessTokenManager _tokens;

    public TokenRevokeCommand(IAccessTokenManager tokens) => _tokens = tokens;

    public sealed class Settings : AuthSettings
    {
        [CommandArgument(0, "<NAME>")]
        [Description("The token's name, as `protostar auth token list` shows it.")]
        public string Name { get; init; } = "";
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        AccessTokenPresenter.RenderRevoked(await Waiting.ForAsync($"Revoking the access token on {Waiting.Registry(settings.Registry)}", () => _tokens.RevokeAsync(settings.Registry, settings.Name, cancellation)));
}
