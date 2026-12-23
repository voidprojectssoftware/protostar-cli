using System.ComponentModel;
using Protostar.Cli.Administration;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>Options shared by every <c>protostar registry</c> command.</summary>
internal class RegistrySettings : CommandSettings
{
    [CommandOption("--registry <URL>")]
    [Description("The registry's URL, instead of the one setup saved.")]
    public string? Registry { get; init; }

    [CommandOption("--json")]
    [Description("Print JSON instead of text.")]
    public bool Json { get; init; }

    /// <summary>How an administration command signs in as the administrator when it must: in the browser, unless no one is there to.</summary>
    /// <remarks>Never with <c>--json</c>, which asks nothing (cli#337), nor where nothing may be asked; <c>auth login --admin</c> does it then.</remarks>
    internal AdministrationRequest Request() =>
        new(Registry, !Json && Terminal.CanAsk ? new SignInOptions(null, NoBrowser: false, TimeSpan.FromMinutes(5)) : null);
}

/// <summary><c>protostar registry status</c>: who this machine is signed in as, and whether that account administers the registry.</summary>
internal sealed class RegistryStatusCommand : AsyncCommand<RegistrySettings>
{
    private readonly IAdministrationService _administration;

    public RegistryStatusCommand(IAdministrationService administration) => _administration = administration;

    protected override async Task<int> ExecuteAsync(CommandContext context, RegistrySettings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderStatus(
            await Waiting.ForAsync($"Asking {Waiting.Registry(settings.Registry)} who you are", () => _administration.StatusAsync(settings.Registry, cancellation)),
            settings.Json);
}

/// <summary><c>protostar registry invites list</c>.</summary>
internal sealed class InvitesListCommand : AsyncCommand<RegistrySettings>
{
    private readonly IAdministrationService _administration;

    public InvitesListCommand(IAdministrationService administration) => _administration = administration;

    protected override async Task<int> ExecuteAsync(CommandContext context, RegistrySettings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderInvites(
            await Waiting.ForAsync($"Looking for invites on {Waiting.Registry(settings.Registry)}", () => _administration.ListInvitesAsync(settings.Request(), cancellation)),
            settings.Json);
}

/// <summary><c>protostar registry invites create [--admin]</c>: makes an invite and shows its link once.</summary>
internal sealed class InvitesCreateCommand : AsyncCommand<InvitesCreateCommand.Settings>
{
    private readonly IAdministrationService _administration;

    public InvitesCreateCommand(IAdministrationService administration) => _administration = administration;

    public sealed class Settings : RegistrySettings
    {
        [CommandOption("--admin")]
        [Description("The account it makes is an administrator's.")]
        public bool Admin { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderCreatedInvite(
            await Waiting.ForAsync($"Making an invite on {Waiting.Registry(settings.Registry)}", () => _administration.CreateInviteAsync(settings.Request(), settings.Admin, cancellation)),
            settings.Json);
}

/// <summary><c>protostar registry invites revoke ID</c>.</summary>
internal sealed class InvitesRevokeCommand : AsyncCommand<InvitesRevokeCommand.Settings>
{
    private readonly IAdministrationService _administration;

    public InvitesRevokeCommand(IAdministrationService administration) => _administration = administration;

    public sealed class Settings : RegistrySettings
    {
        [CommandArgument(0, "<ID>")]
        [Description("The invite's id, or its start, as `protostar registry invites list` shows it.")]
        public string Id { get; init; } = "";
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderRevokedInvite(
            await Waiting.ForAsync($"Revoking the invite on {Waiting.Registry(settings.Registry)}", () => _administration.RevokeInviteAsync(settings.Request(), settings.Id, cancellation)),
            settings.Json);
}

/// <summary><c>protostar registry accounts list</c>: every account, oldest first.</summary>
internal sealed class AccountsListCommand : AsyncCommand<RegistrySettings>
{
    private readonly IAdministrationService _administration;

    public AccountsListCommand(IAdministrationService administration) => _administration = administration;

    protected override async Task<int> ExecuteAsync(CommandContext context, RegistrySettings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderAccounts(
            await Waiting.ForAsync($"Looking for accounts on {Waiting.Registry(settings.Registry)}", () => _administration.ListAccountsAsync(settings.Request(), cancellation)),
            settings.Json);
}

/// <summary><c>protostar registry admins list</c>: the accounts that administer the registry.</summary>
internal sealed class AdminsListCommand : AsyncCommand<RegistrySettings>
{
    private readonly IAdministrationService _administration;

    public AdminsListCommand(IAdministrationService administration) => _administration = administration;

    protected override async Task<int> ExecuteAsync(CommandContext context, RegistrySettings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderAccounts(
            await Waiting.ForAsync($"Looking for administrators on {Waiting.Registry(settings.Registry)}", () => _administration.ListAccountsAsync(settings.Request(), cancellation)),
            settings.Json,
            administratorsOnly: true);
}

/// <summary>Settings of a command that names one account.</summary>
internal class AccountSettings : RegistrySettings
{
    [CommandArgument(0, "<ACCOUNT>")]
    [Description("The account's name, GitHub login or id, as `protostar registry accounts` shows them.")]
    public string Account { get; init; } = "";
}

/// <summary><c>protostar registry admins add ACCOUNT</c>: makes the account an administrator.</summary>
internal sealed class AdminsAddCommand : AsyncCommand<AccountSettings>
{
    private readonly IAdministrationService _administration;

    public AdminsAddCommand(IAdministrationService administration) => _administration = administration;

    protected override async Task<int> ExecuteAsync(CommandContext context, AccountSettings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderAdministrator(
            await Waiting.ForAsync($"Making {settings.Account} an administrator on {Waiting.Registry(settings.Registry)}",
                () => _administration.SetAdministratorAsync(settings.Request(), settings.Account, administrator: true, cancellation)),
            settings.Json,
            administrator: true);
}

/// <summary><c>protostar registry admins remove ACCOUNT</c>: the account no longer administers the registry. Refused for the last administrator.</summary>
internal sealed class AdminsRemoveCommand : AsyncCommand<AccountSettings>
{
    private readonly IAdministrationService _administration;

    public AdminsRemoveCommand(IAdministrationService administration) => _administration = administration;

    protected override async Task<int> ExecuteAsync(CommandContext context, AccountSettings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderAdministrator(
            await Waiting.ForAsync($"Removing {settings.Account} as an administrator on {Waiting.Registry(settings.Registry)}",
                () => _administration.SetAdministratorAsync(settings.Request(), settings.Account, administrator: false, cancellation)),
            settings.Json,
            administrator: false);
}

/// <summary><c>protostar registry accounts close ACCOUNT</c>: nothing signs in to the account any more, and what it holds stops working. Its data stays.</summary>
internal sealed class AccountsCloseCommand : AsyncCommand<AccountSettings>
{
    private readonly IAdministrationService _administration;

    public AccountsCloseCommand(IAdministrationService administration) => _administration = administration;

    protected override async Task<int> ExecuteAsync(CommandContext context, AccountSettings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderClosed(
            await Waiting.ForAsync($"Closing {settings.Account} on {Waiting.Registry(settings.Registry)}",
                () => _administration.SetClosedAsync(settings.Request(), settings.Account, closed: true, cancellation)),
            settings.Json,
            closed: true);
}

/// <summary><c>protostar registry accounts reopen ACCOUNT</c>: opens a closed account again.</summary>
internal sealed class AccountsReopenCommand : AsyncCommand<AccountSettings>
{
    private readonly IAdministrationService _administration;

    public AccountsReopenCommand(IAdministrationService administration) => _administration = administration;

    protected override async Task<int> ExecuteAsync(CommandContext context, AccountSettings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderClosed(
            await Waiting.ForAsync($"Opening {settings.Account} again on {Waiting.Registry(settings.Registry)}",
                () => _administration.SetClosedAsync(settings.Request(), settings.Account, closed: false, cancellation)),
            settings.Json,
            closed: false);
}

/// <summary><c>protostar registry recovery-link ACCOUNT</c>: a link that signs in to the account once, shown once.</summary>
internal sealed class RecoveryLinkCommand : AsyncCommand<RecoveryLinkCommand.Settings>
{
    private readonly IAdministrationService _administration;

    public RecoveryLinkCommand(IAdministrationService administration) => _administration = administration;

    public sealed class Settings : AccountSettings
    {
        [CommandOption("--sign-out-everywhere")]
        [Description("Also end every sign-in and access token the account has.")]
        public bool SignOutEverywhere { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        AdministrationPresenter.RenderRecoveryLink(
            await Waiting.ForAsync($"Making a recovery link on {Waiting.Registry(settings.Registry)}",
                () => _administration.RecoveryLinkAsync(settings.Request(), settings.Account, settings.SignOutEverywhere, cancellation)),
            settings.Json);
}
