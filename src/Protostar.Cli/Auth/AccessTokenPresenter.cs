using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Auth;

/// <summary>The console face of <see cref="IAccessTokenManager"/>, and the words for an access token in use.</summary>
internal static class AccessTokenPresenter
{
    /// <summary>Why a push does nothing with a read-only token.</summary>
    public const string ReadOnly = "The access token in use is read-only, so nothing is backed up from here.";

    /// <summary>What to do about a read-only token's refusal: the command that makes one that can write, and where it runs.</summary>
    /// <remarks>
    /// An access token cannot manage access tokens (<c>access_token_in_use</c>), so it has to be made where the browser sign-in
    /// is. A container has no browser sign-in; its token comes from the environment (council wave 6).
    /// </remarks>
    public const string WriteAccess = "Create one with write access where you are signed in through the browser: `protostar auth token create --name NAME`. " +
        "In a container, set " + AuthConstants.TokenEnvVar + " to a token with write access.";

    /// <summary>Why a push is refused with a read-only token, and what to do.</summary>
    public const string ReadOnlyRefused = ReadOnly + " " + WriteAccess;

    /// <summary>Why a rename, delete or edit in the registry is refused with a read-only token.</summary>
    public const string ReadOnlyChange = "The access token in use is read-only, so it cannot change anything in the registry. " + WriteAccess;

    /// <summary>Prints the new token's value, alone on standard output, and everything about it on standard error.</summary>
    /// <remarks>
    /// So <c>$(protostar auth token create --name ci)</c> is the value and nothing else. The <c>auth login</c> command that signs another
    /// machine in with it, the value included, follows on standard error: the one other place the value is shown.
    /// </remarks>
    /// <param name="result">The token made, or why not.</param>
    /// <param name="json"><c>--json</c>: one object, <see cref="CreatedRecord"/>, on standard output and nothing on standard error.</param>
    public static int RenderCreated(TokenResult<CreatedAccessToken> result, bool json = false)
    {
        if (result.Value is not { } created)
            return json ? SessionsJson.Error(result.Code!, result.Error!) : Failed(result.Error);

        var token = created.AccessToken;
        var registry = RegistryEndpoint.CredentialKey(result.Registry!);
        if (json)
        {
            SessionsJson.WriteObject(CreatedRecord(created, registry));
            return 0;
        }

        Console.Error.WriteLine(
            $"Created the {(token.ReadOnly ? "read-only " : "")}access token '{token.Name}' for {registry}. It works until {Day(token.ExpiresAt)}.");
        Console.Error.WriteLine("This is the only time its value is shown:");
        Console.Out.WriteLine(created.Value);

        // The value is the registry's, letters and digits after the prefix, so a command can always carry it; the check is for a registry that sent otherwise.
        if (ShellWord.Line($"protostar auth login --registry {registry} --token {created.Value}") is { } login)
        {
            Console.Error.WriteLine("To sign another machine in with it, run this there:");
            Console.Error.WriteLine($"  {login}");
        }

        Console.Error.WriteLine($"In a container or CI, set these instead; nothing is stored, and `protostar --help --all` lists the other variables:");
        Console.Error.WriteLine($"  {AuthConstants.TokenEnvVar}=<the value above>");
        Console.Error.WriteLine($"  {AuthConstants.RegistryEnvVar}={registry}");
        return 0;
    }

    public static int RenderList(TokenResult<IReadOnlyList<AccessTokenInfo>> result, bool json)
    {
        if (result.Value is not { } tokens)
            return json ? SessionsJson.Error(result.Code!, result.Error!) : Failed(result.Error);

        if (json)
        {
            SessionsJson.WriteArray(tokens.Select(t => JsonSerializer.SerializeToNode(t, TranscriptJson.Options)!));
            return 0;
        }

        if (tokens.Count == 0)
        {
            AnsiConsole.MarkupLine($"No access tokens. Create one with [{Theme.Accent}]`protostar auth token create --name NAME`[/].");
            return 0;
        }

        var table = new CliTable().Column("Name").Column("Access").Column("Created", drop: 1).Column("Expires");
        foreach (var t in tokens)
        {
            table.AddRow(
                Markup.Escape(t.Name),
                t.ReadOnly ? "read-only" : "read and write",
                Day(t.CreatedAt),
                t.ExpiresAt <= DateTimeOffset.UtcNow ? $"[{Theme.Fail}]expired {Day(t.ExpiresAt)}[/]" : Day(t.ExpiresAt));
        }

        table.Write();
        return 0;
    }

    /// <summary>Says the token is revoked, or with <paramref name="json"/> prints its record, and returns the exit code.</summary>
    public static int RenderRevoked(TokenResult<AccessTokenInfo> result, bool json = false)
    {
        if (result.Value is not { } token)
            return json ? SessionsJson.Error(result.Code!, result.Error!) : Failed(result.Error);
        if (json)
        {
            SessionsJson.WriteObject(Record(token));
            return 0;
        }
        AnsiConsole.MarkupLine($"{Theme.Done}[{Theme.Ok}]Revoked[/] the access token [{Theme.Accent}]{Markup.Escape(token.Name)}[/]. Whatever still uses it is refused from now on.");
        return 0;
    }

    /// <summary>An access token as <c>auth token list --json</c> prints it: <c>id</c>, <c>name</c>, <c>readOnly</c>, <c>machineId</c>, <c>createdAt</c>, <c>expiresAt</c>.</summary>
    internal static JsonObject Record(AccessTokenInfo token) => JsonSerializer.SerializeToNode(token, TranscriptJson.Options)!.AsObject();

    /// <summary>What <c>auth token create --json</c> prints: the token's <see cref="Record"/>, then <c>value</c>, shown this once, and <c>registry</c>.</summary>
    /// <remarks>The value is in the object, as it is alone on standard output without <c>--json</c>: a script that asked for JSON reads it from there.</remarks>
    internal static JsonObject CreatedRecord(CreatedAccessToken created, string registry)
    {
        var record = Record(created.AccessToken);
        record["value"] = created.Value;
        record["registry"] = registry;
        return record;
    }

    /// <summary>"access token 'ci' (read-only, until 2027-03-12)", as plain text.</summary>
    public static string Describe(AccessTokenInfo token) => $"access token '{token.Name}' ({(token.ReadOnly ? "read-only, " : "")}until {Day(token.ExpiresAt)})";

    private static string Day(DateTimeOffset at) => at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    // On standard error, so a script that captures the value never captures a message as if it were one.
    private static int Failed(string? error)
    {
        Console.Error.WriteLine(error);
        return 1;
    }
}
