using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Administration;

/// <summary>The console face of <see cref="IAdministrationService"/>, and the words for administering a registry.</summary>
/// <remarks>
/// An invite's link and a recovery link sign someone in once. They are printed alone on standard output (or in the <c>--json</c>
/// object), never through a log, a span or a file, and the lines about them go to standard error, as <c>auth token create</c> does with
/// a token's value.
/// </remarks>
internal static class AdministrationPresenter
{
    /// <summary>Printed above the URL of the administrator's sign-in, so a second browser visit is not a surprise.</summary>
    public static string SignInReason =>
        $"[{Theme.Muted}]Administering the registry needs a sign-in of its own, with the right to administer. It is kept apart from your everyday sign-in and used only by `protostar registry`.[/]";

    /// <summary>Said when the administrator's sign-in worked but could not be written to the credentials file.</summary>
    public const string NotKept = "The administrator's sign-in could not be saved in the credentials file, so the next administration command signs in again.";

    /// <summary>Why the registry refuses to remove an administrator.</summary>
    public const string LastAdministratorWords =
        "That is the registry's last administrator, and a registry always keeps one. Make someone else an administrator first: `protostar registry admins add NAME`.";

    /// <summary>Why the registry refuses something for a closed account, a recovery link say.</summary>
    public const string AccountClosedWords =
        "That account is closed, so nothing signs in to it. Open it again first: `protostar registry accounts reopen NAME`.";

    /// <summary>Why the registry makes no recovery link.</summary>
    public const string RecoveryNotOffered =
        "This registry offers neither passkeys nor a password, so there is nothing a recovery link could set up. Its people sign in with GitHub, which recovers their account.";

    public static string AccessTokenCannot(string authority) =>
        $"An access token can never administer the registry, and this machine uses one for {authority}. Run this where you are signed in through the browser (`protostar auth login`).";

    public static string SignInNeeded(string authority) =>
        $"Administering {authority} needs the administrator's sign-in, made in a browser, and none is kept here. Run `protostar auth login --admin`, then this again.";

    public static string NotAnAdministrator(string authority) =>
        $"Your account is not an administrator of {authority}, so it cannot administer it. An administrator can make you one: `protostar registry admins add NAME`.";

    public static string OtherAccount(string authority, string? login) =>
        $"The browser signed in to {authority} as {(login is { Length: > 0 } ? $"'{login}'" : "another account")}, not as this machine's account, so nothing was kept. " +
        "Sign out of the registry in that browser, or sign this machine in as that account with `protostar auth login`, then try again.";

    /// <summary>After a sign-in: tells an administrator so, with what to do next. Says nothing otherwise, nor when the registry could not say.</summary>
    /// <param name="account">The signed-in account, or <c>null</c> when the registry has no administration API or did not answer.</param>
    public static void RenderSignedIn(RegistryAccount? account)
    {
        foreach (var line in SignedInLines(account is { IsAdministrator: true }))
            Theme.Line(line);
    }

    /// <summary>The lines of <see cref="RenderSignedIn"/>, for <c>setup</c>'s sign-in step; none when <paramref name="administrator"/> is false.</summary>
    public static IReadOnlyList<string> SignedInLines(bool administrator) => administrator
        ?
        [
            "[bold]You are this registry's administrator.[/] Next:",
            $"  invite someone:      [{Theme.Accent}]protostar registry invites create[/]",
            $"  see who has joined:  [{Theme.Accent}]protostar registry accounts[/]",
            $"  everything else:     [{Theme.Accent}]protostar registry --help[/]",
        ]
        : [];

    /// <summary>Renders <c>auth login --admin</c> and returns the exit code.</summary>
    public static int RenderAdministratorSignIn(AdministrationOutcome<RegistryAccount> outcome)
    {
        if (outcome.Value is not { } account)
            return Failed(outcome, json: false);

        Note(outcome.Note);
        AnsiConsole.MarkupLine($"{Theme.Done}[{Theme.Ok}]Signed in as the administrator[/] of [{Theme.Muted}]{Markup.Escape(Authority(outcome))}[/] as [{Theme.Accent}]{Markup.Escape(account.Name)}[/].");
        Theme.Line($"[{Theme.Muted}]Kept apart from your everyday sign-in and used only by[/] [{Theme.Accent}]protostar registry[/][{Theme.Muted}]. `protostar auth logout` removes both.[/]");
        return 0;
    }

    /// <summary>Renders <c>registry status</c> and returns the exit code.</summary>
    public static int RenderStatus(AdministrationOutcome<AccountStanding> outcome, bool json)
    {
        if (outcome.Value is not { } standing)
            return Failed(outcome, json);

        var registry = Authority(outcome);
        if (json)
        {
            var record = new JsonObject { ["registry"] = registry };
            if (standing.Version is { } served)
                record["version"] = served;
            record["account"] = AccountRecord(standing.Account);
            record["administratorSignIn"] = standing.AdministratorSignIn;
            SessionsJson.WriteObject(record);
            return 0;
        }

        var account = standing.Account;
        var version = standing.Version is { } v ? $" [{Theme.Muted}]({Markup.Escape(v)})[/]" : "";
        Theme.Line($"Registry [{Theme.Muted}]{Markup.Escape(registry)}[/]{version}");
        Theme.Line($"Signed in as [{Theme.Accent}]{Markup.Escape(account.Name)}[/]{GitHub(account)}, joined {Day(account.JoinedAt)}.");
        if (!account.IsAdministrator)
        {
            AnsiConsole.MarkupLine("You are not an administrator of this registry. An administrator can make you one.");
            return 0;
        }

        foreach (var line in SignedInLines(administrator: true))
            Theme.Line(line);
        Theme.Line(standing.AdministratorSignIn
            ? $"[{Theme.Muted}]This machine keeps your administrator's sign-in.[/]"
            : $"[{Theme.Muted}]The first administration command opens your browser for the administrator's sign-in; `protostar auth login --admin` makes it now.[/]");
        return 0;
    }

    public static int RenderInvites(AdministrationOutcome<IReadOnlyList<RegistryInvite>> outcome, bool json)
    {
        if (outcome.Value is not { } invites)
            return Failed(outcome, json);
        if (json)
        {
            SessionsJson.WriteArray(invites.Select(i => (JsonNode)InviteRecord(i)));
            return 0;
        }

        Note(outcome.Note);
        if (invites.Count == 0)
        {
            AnsiConsole.MarkupLine($"No invites. Make one with [{Theme.Accent}]`protostar registry invites create`[/].");
            return 0;
        }

        var table = new CliTable().Column("Id").Column("For").Column("State").Column("Made by", drop: 2).Column("Created", drop: 1).Column("Expires");
        foreach (var invite in invites)
        {
            table.AddRow(
                invite.Id.ToString()[..8],
                invite.ForAdministrator ? "an administrator" : "anyone",
                invite.State == "used" && invite.UsedBy is { } used ? $"used by {Markup.Escape(used)}" : Markup.Escape(invite.State),
                Markup.Escape(invite.CreatedBy ?? "the server"),
                Day(invite.CreatedAt),
                Day(invite.ExpiresAt));
        }

        table.Write();
        Theme.Line($"[{Theme.Muted}]An invite's link is shown only when it is made. Revoke an open one with[/] [{Theme.Accent}]protostar registry invites revoke ID[/][{Theme.Muted}].[/]");
        return 0;
    }

    /// <summary>Prints the new invite's link, alone on standard output, and everything about it on standard error.</summary>
    public static int RenderCreatedInvite(AdministrationOutcome<CreatedInvite> outcome, bool json)
    {
        if (outcome.Value is not { } invite)
            return Failed(outcome, json);

        var registry = Authority(outcome);
        if (json)
        {
            var record = new JsonObject
            {
                ["id"] = invite.Id,
                ["forAdministrator"] = invite.ForAdministrator,
                ["expiresAt"] = invite.ExpiresAt,
                ["link"] = invite.Link,
                ["registry"] = registry,
            };
            SessionsJson.WriteObject(record);
            return 0;
        }

        Note(outcome.Note);
        Console.Error.WriteLine(
            $"Made an invite to {registry} for one {(invite.ForAdministrator ? "administrator's " : "")}account. It works once, until {Day(invite.ExpiresAt)}.");
        Console.Error.WriteLine("This is the only time its link is shown:");
        Console.Out.WriteLine(invite.Link);
        Console.Error.WriteLine("The link is a secret that signs someone up: send it only to the person it is for, by a private channel. protostar keeps no copy of it.");
        Console.Error.WriteLine($"To stop it: protostar registry invites revoke {invite.Id.ToString()[..8]}");
        return 0;
    }

    public static int RenderRevokedInvite(AdministrationOutcome<RegistryInvite> outcome, bool json)
    {
        if (outcome.Value is not { } invite)
            return Failed(outcome, json);
        if (json)
        {
            SessionsJson.WriteObject(InviteRecord(invite));
            return 0;
        }

        Note(outcome.Note);
        AnsiConsole.MarkupLine($"{Theme.Done}[{Theme.Ok}]Revoked[/] the invite [{Theme.Accent}]{invite.Id.ToString()[..8]}[/]. Its link no longer works.");
        return 0;
    }

    /// <summary>Renders <c>registry accounts list</c>, or with <paramref name="administratorsOnly"/> <c>registry admins list</c>.</summary>
    public static int RenderAccounts(AdministrationOutcome<IReadOnlyList<RegistryAccount>> outcome, bool json, bool administratorsOnly = false)
    {
        if (outcome.Value is not { } all)
            return Failed(outcome, json);
        // A closed account administers nothing (registry ADR 0022), so it is not among the administrators.
        var accounts = administratorsOnly ? all.Where(a => a.IsAdministrator && !a.IsClosed).ToList() : all;
        if (json)
        {
            SessionsJson.WriteArray(accounts.Select(a => (JsonNode)AccountRecord(a)));
            return 0;
        }

        Note(outcome.Note);
        var table = new CliTable().Column("Name").Column("GitHub", drop: 1).Column("Administrator").Column("Joined");
        foreach (var account in accounts)
        {
            table.AddRow(
                account.IsClosed ? $"{Markup.Escape(account.Name)} [{Theme.Muted}](closed {Day(account.ClosedAt!.Value)})[/]" : Markup.Escape(account.Name),
                Markup.Escape(account.GitHubLogin ?? "-"),
                account.IsAdministrator ? $"[{Theme.Ok}]yes[/]" : "no",
                Day(account.JoinedAt));
        }

        table.Write();
        return 0;
    }

    /// <summary>Renders <c>registry admins add</c> (<paramref name="administrator"/>) or <c>remove</c>.</summary>
    public static int RenderAdministrator(AdministrationOutcome<RegistryAccount> outcome, bool json, bool administrator)
    {
        if (outcome.Value is not { } account)
            return Failed(outcome, json);
        if (json)
        {
            SessionsJson.WriteObject(AccountRecord(account));
            return 0;
        }

        Note(outcome.Note);
        var name = $"[{Theme.Accent}]{Markup.Escape(account.Name)}[/]";
        AnsiConsole.MarkupLine(administrator
            ? $"{Theme.Done}[{Theme.Ok}]{name} is an administrator[/] of [{Theme.Muted}]{Markup.Escape(Authority(outcome))}[/]. They administer from protostar after their next sign-in."
            : $"{Theme.Done}{name} [{Theme.Ok}]is no longer an administrator[/] of [{Theme.Muted}]{Markup.Escape(Authority(outcome))}[/], from their next request on.");
        return 0;
    }

    /// <summary>Renders <c>registry accounts close</c> (<paramref name="closed"/>) or <c>reopen</c>.</summary>
    public static int RenderClosed(AdministrationOutcome<RegistryAccount> outcome, bool json, bool closed)
    {
        if (outcome.Value is not { } account)
            return Failed(outcome, json);
        if (json)
        {
            SessionsJson.WriteObject(AccountRecord(account));
            return 0;
        }

        Note(outcome.Note);
        var name = $"[{Theme.Accent}]{Markup.Escape(account.Name)}[/]";
        var registry = $"[{Theme.Muted}]{Markup.Escape(Authority(outcome))}[/]";
        if (closed)
        {
            AnsiConsole.MarkupLine($"{Theme.Done}{name} [{Theme.Ok}]is closed[/] on {registry}. Every sign-in and token it had stopped working, and nothing signs in to it now.");
            Theme.Line($"[{Theme.Muted}]Everything it holds is kept. To open it again:[/] [{Theme.Accent}]protostar registry accounts reopen {Markup.Escape(account.Name)}[/]");
        }
        else
        {
            AnsiConsole.MarkupLine($"{Theme.Done}{name} [{Theme.Ok}]is open again[/] on {registry}. They sign in as before, with what they held kept.");
        }

        return 0;
    }

    /// <summary>Prints the recovery link, alone on standard output, and everything about it on standard error.</summary>
    public static int RenderRecoveryLink(AdministrationOutcome<AccountRecovery> outcome, bool json)
    {
        if (outcome.Value is not { } recovery)
            return Failed(outcome, json);

        var link = recovery.Link;
        if (json)
        {
            var record = new JsonObject
            {
                ["accountId"] = link.AccountId,
                ["account"] = recovery.Account.Name,
                ["link"] = link.Link,
                ["expiresAt"] = link.ExpiresAt,
            };
            if (link.SignedOut is { } signedOut)
                record["signedOut"] = JsonSerializer.SerializeToNode(signedOut, TranscriptJson.Options);
            SessionsJson.WriteObject(record);
            return 0;
        }

        Note(outcome.Note);
        Console.Error.WriteLine($"Made a recovery link for '{recovery.Account.Name}'. It signs in to their account once, until {Day(link.ExpiresAt)}, and asks for a new passkey or password.");
        Console.Error.WriteLine("This is the only time it is shown:");
        Console.Out.WriteLine(link.Link);
        Console.Error.WriteLine("The link is a secret that opens their account: give it only to them, by a private channel. protostar keeps no copy of it. A newer link replaces it.");
        if (link.SignedOut is { } ended)
            Console.Error.WriteLine($"Signed them out everywhere: {ended.AccessTokens} access tokens, {ended.ClientSignIns} client sign-ins and {ended.ClientTokens} client tokens ended.");
        return 0;
    }

    /// <summary>An account as the <c>--json</c> output gives it: <c>id</c>, <c>name</c>, <c>gitHubLogin</c>, <c>isAdministrator</c>, <c>joinedAt</c>, and <c>closedAt</c> once closed.</summary>
    internal static JsonObject AccountRecord(RegistryAccount account) => JsonSerializer.SerializeToNode(account, TranscriptJson.Options)!.AsObject();

    /// <summary>An invite as <c>invites list --json</c> gives it, never with a link.</summary>
    internal static JsonObject InviteRecord(RegistryInvite invite) => JsonSerializer.SerializeToNode(invite, TranscriptJson.Options)!.AsObject();

    private static int Failed<T>(AdministrationOutcome<T> outcome, bool json)
        where T : class
    {
        if (json)
            return SessionsJson.Error(outcome.Code!, outcome.Error!, extra: outcome.Extra);
        Theme.Line($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(outcome.Error!)}[/]");
        return 1;
    }

    private static void Note(string? note)
    {
        if (note is not null)
            Theme.Line($"{Theme.Warning}[{Theme.Warn}]{Markup.Escape(note)}[/]");
    }

    private static string Authority<T>(AdministrationOutcome<T> outcome)
        where T : class => RegistryEndpoint.CredentialKey(outcome.Registry!);

    private static string GitHub(RegistryAccount account) =>
        account.GitHubLogin is { } login && !string.Equals(login, account.Name, StringComparison.Ordinal) ? $" [{Theme.Muted}](GitHub {Markup.Escape(login)})[/]" : "";

    private static string Day(DateTimeOffset at) => at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
