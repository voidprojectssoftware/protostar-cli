using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Machines;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Status;
using Protostar.Cli.Infrastructure;
using Spectre.Console;

namespace Protostar.Cli.Auth;

/// <summary>The console face of <see cref="ISignInService"/> for <c>auth login</c> and <c>auth status</c>.</summary>
internal static class SignInPresenter
{
    /// <summary>What every command that needs the registry says when this machine is not signed in to it, as plain text.</summary>
    /// <remarks>It points at <c>setup</c>, the one command that signs in and sets the machine up, as bare <c>protostar</c> does.</remarks>
    public static string NotSignedIn(string authority) => $"Not signed in to {authority}. Run `protostar setup` to sign in and set this machine up.";

    /// <summary>Renders a sign-in and returns the exit code (0 when signed in, otherwise 1).</summary>
    public static int RenderSignIn(SignInResult result)
    {
        if (!result.Succeeded)
        {
            foreach (var line in Problem(result))
                AnsiConsole.MarkupLine(line);
            return 1;
        }

        var who = result.Login is { Length: > 0 } login ? $" as [{Theme.Accent}]{Markup.Escape(login)}[/]" : string.Empty;
        AnsiConsole.MarkupLine($"{Theme.Done}[{Theme.Ok}]Signed in[/] to [{Theme.Muted}]{Markup.Escape(Authority(result.Registry))}[/]{who}.");
        return 0;
    }

    /// <summary>Renders a sign-in with an access token and returns the exit code (0 when signed in, otherwise 1).</summary>
    /// <remarks>Never prints the token: a refused value is not quoted back, and the problem comes from <see cref="IAccessTokenCheck"/>, which never quotes one.</remarks>
    /// <param name="result">The sign-in.</param>
    /// <param name="machineName">This machine's name in the registry: the host's, or the one <c>--machine-name</c> gave it; <c>null</c> names the token's.</param>
    public static int RenderTokenSignIn(SignInResult result, string? machineName = null)
    {
        var authority = Markup.Escape(Authority(result.Registry));
        if (result.Failure == SignInFailure.SaveFailed)
        {
            foreach (var line in Problem(result))
                AnsiConsole.MarkupLine(line);
            return 1;
        }

        if (!result.Succeeded)
        {
            var wayOut = result.Failure == SignInFailure.Rejected
                ? " Create a new one with `protostar auth token create --name NAME` on a machine that is signed in."
                : string.Empty;
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not signed in[/] to [{Theme.Muted}]{authority}[/], and nothing was saved. {Markup.Escape(result.Detail ?? string.Empty)}{wayOut}");
            return 1;
        }

        var token = result.Token!;
        var who = result.Login is { Length: > 0 } login ? $" as [{Theme.Accent}]{Markup.Escape(login)}[/]" : string.Empty;
        AnsiConsole.MarkupLine($"{Theme.Done}[{Theme.Ok}]Signed in[/] to [{Theme.Muted}]{authority}[/]{who} with the {Markup.Escape(AccessTokenPresenter.Describe(token))}.");
        AnsiConsole.MarkupLine($"[{Theme.Muted}]This machine is '{Markup.Escape(machineName ?? token.Name)}' in the registry. `protostar machines rename` changes it.{(token.ReadOnly ? " " + AccessTokenPresenter.ReadOnly : "")}[/]");
        return 0;
    }

    /// <summary>The <c>--json</c> error code of a credentials file that could not be read, or written.</summary>
    internal const string CredentialsUnusable = "credentials_unusable";

    /// <summary>Prints <c>auth login --json</c>, a sign-in with an access token, and returns the exit code: the <see cref="LoginRecord"/>, or the error object.</summary>
    /// <param name="result">The sign-in.</param>
    /// <param name="machineName">This machine's name in the registry, as <see cref="RenderTokenSignIn"/> takes it.</param>
    public static int RenderLoginJson(SignInResult result, string? machineName)
    {
        if (!result.Succeeded)
            return SessionsJson.Error(LoginCode(result.Failure), LoginProblem(result));
        SessionsJson.WriteObject(LoginRecord(result, machineName));
        return 0;
    }

    /// <summary>A sign-in as <c>auth login --json</c> prints it: <c>registry</c>, <c>login</c>, <c>machine</c> and <c>accessToken</c> (<c>name</c>, <c>readOnly</c>, <c>expiresAt</c>).</summary>
    internal static JsonObject LoginRecord(SignInResult result, string? machineName)
    {
        var record = new JsonObject { ["registry"] = Authority(result.Registry) };
        if (result.Login is { Length: > 0 } login)
            record["login"] = login;
        if ((machineName ?? result.Token?.Name) is { } machine)
            record["machine"] = machine;
        if (result.Token is { } token)
            record["accessToken"] = new JsonObject { ["name"] = token.Name, ["readOnly"] = token.ReadOnly, ["expiresAt"] = token.ExpiresAt };
        return record;
    }

    /// <summary>The <c>--json</c> error code of a sign-in that failed, as <c>setup --json</c> gives it.</summary>
    internal static string LoginCode(SignInFailure failure) => failure switch
    {
        SignInFailure.RegistryUnreachable or SignInFailure.NotARegistry => SessionsJson.RegistryUnreachable,
        SignInFailure.Incompatible => SessionsJson.RegistryIncompatible,
        SignInFailure.Rejected => SessionsJson.InvalidToken,
        SignInFailure.SaveFailed => CredentialsUnusable,
        _ => "failed",
    };

    // Why a sign-in failed, in plain words, without the markup the text lines carry.
    private static string LoginProblem(SignInResult result) => result.Failure == SignInFailure.SaveFailed
        ? Markup.Remove(string.Join(" ", Problem(result)))
        : $"Not signed in to {Authority(result.Registry)}, and nothing was saved. {result.Detail}".TrimEnd();

    /// <summary>Prints <c>auth logout --json</c> and returns 0: <c>registry</c>, <c>outcome</c> (<c>signedOut</c> or <c>notSignedIn</c>), and the flags that matter.</summary>
    /// <param name="accessToken">The sign-in removed was an access token, which still works elsewhere until it expires.</param>
    /// <param name="environmentToken"><c>PROTOSTAR_TOKEN</c> is set, so its access token stays in use.</param>
    public static int RenderLogoutJson(string registry, bool signedOut, bool accessToken, bool environmentToken)
    {
        SessionsJson.WriteObject(LogoutRecord(registry, signedOut, accessToken, environmentToken));
        return 0;
    }

    /// <summary>What <see cref="RenderLogoutJson"/> prints.</summary>
    internal static JsonObject LogoutRecord(string registry, bool signedOut, bool accessToken, bool environmentToken)
    {
        var record = new JsonObject { ["registry"] = registry, ["outcome"] = signedOut ? "signedOut" : "notSignedIn" };
        if (accessToken)
            record["accessToken"] = true;
        if (environmentToken)
            record["environmentToken"] = true;
        return record;
    }

    /// <summary>The one line that tells a machine the browser cannot come back to how to sign in with an access token instead.</summary>
    public static string TokenRoute(Uri registry)
    {
        var url = Authority(registry);
        return $"[{Theme.Muted}]No browser can come back to this machine? Run[/] [{Theme.Accent}]{Markup.Escape(ShellWord.Inline($"protostar auth token create --registry {url} --name NAME"))}[/] " +
            $"[{Theme.Muted}]on one that is signed in, then[/] [{Theme.Accent}]{Markup.Escape(ShellWord.Inline($"protostar auth login --registry {url} --token-stdin"))}[/] [{Theme.Muted}]here.[/]";
    }

    /// <summary>Renders <c>auth status</c> and returns the exit code: 0 only when the registry accepted the sign-in, otherwise 1.</summary>
    /// <remarks>
    /// Not signed in, a refused sign-in, a registry that did not answer and an unreadable credentials file all exit 1, as
    /// <c>protostar status</c> does for the same states, so a script can test a sign-in with the exit code alone.
    /// </remarks>
    /// <param name="check">The session check.</param>
    /// <param name="source">Where the registry checked was chosen, shown so a surprising registry can be traced.</param>
    /// <param name="json">Print one JSON object, the sign-in as <c>protostar status --json</c> gives it, instead of the text.</param>
    /// <param name="machines">How many machines and connected apps the account has, said beside a verified sign-in; <c>null</c> when not known.</param>
    /// <param name="trusted">The key remembered for the registry; <c>null</c> when its certificate is checked as any website's.</param>
    public static int RenderStatus(SessionCheck check, RegistrySource source, bool json = false, AccountMachineCount? machines = null, TrustedKey? trusted = null)
    {
        var exit = check.Verification == SessionVerification.Verified ? 0 : 1;
        if (json)
        {
            var record = StatusJson(check, source);
            if (trusted is not null)
                record["certificate"] = CertificatePresenter.Record(trusted);
            SessionsJson.WriteObject(record);
            return exit;
        }

        var authority = Markup.Escape(Authority(check.Registry));
        var login = Markup.Escape(check.Login ?? "(unknown)");
        switch (check.Verification)
        {
            case SessionVerification.Verified when check.Token is { } token && check.FromEnvironment:
                Theme.Line($"{Theme.Done}[{Theme.Ok}]Using the {Markup.Escape(AccessTokenPresenter.Describe(token))}[/] for [{Theme.Muted}]{authority}[/] as [{Theme.Accent}]{login}[/].{Account(machines)}");
                AnsiConsole.MarkupLine($"[{Theme.Muted}]It comes from {AuthConstants.TokenEnvVar}, which is used instead of any stored sign-in.[/]");
                break;
            case SessionVerification.Verified when check.Token is { } token:
                Theme.Line($"{Theme.Done}[{Theme.Ok}]Signed in[/] to [{Theme.Muted}]{authority}[/] as [{Theme.Accent}]{login}[/] with the {Markup.Escape(AccessTokenPresenter.Describe(token))}.{Account(machines)}");
                AnsiConsole.MarkupLine($"[{Theme.Muted}]It was stored by `protostar auth login --token`; `protostar auth logout` removes it from this machine.[/]");
                break;
            case var verification when check.IsAccessToken && !check.FromEnvironment:
                Theme.Line(verification == SessionVerification.Unreachable
                    ? $"{Theme.Warning}[{Theme.Warn}]Signed in[/] to [{Theme.Muted}]{authority}[/] with an access token [{Theme.Muted}](could not verify it; the registry may be unreachable).[/]"
                    : $"{Theme.Failed}[{Theme.Fail}]The access token this machine signed in with does not work[/] for [{Theme.Muted}]{authority}[/]. {Markup.Escape(check.Problem ?? string.Empty)}");
                break;
            case var verification when check.FromEnvironment:
                Theme.Line(verification == SessionVerification.Unreachable
                    ? $"{Theme.Warning}[{Theme.Warn}]Using the access token in {AuthConstants.TokenEnvVar}[/] for [{Theme.Muted}]{authority}[/] [{Theme.Muted}](could not verify it; the registry may be unreachable).[/]"
                    : $"{Theme.Failed}[{Theme.Fail}]The access token in {AuthConstants.TokenEnvVar} does not work[/] for [{Theme.Muted}]{authority}[/]. {Markup.Escape(check.Problem ?? string.Empty)}");
                break;
            case SessionVerification.NoSession:
                AnsiConsole.MarkupLine($"Not signed in to [{Theme.Muted}]{authority}[/].");
                break;
            case SessionVerification.Unreadable:
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]Could not tell whether this machine is signed in[/] to [{Theme.Muted}]{authority}[/]. {Markup.Escape(check.Problem ?? string.Empty)}");
                Theme.Line($"[{Theme.Muted}]Registry from {Markup.Escape(Describe(source))}.[/]");
                return exit;
            case SessionVerification.Verified:
                AnsiConsole.MarkupLine($"{Theme.Done}[{Theme.Ok}]Signed in[/] to [{Theme.Muted}]{authority}[/] as [{Theme.Accent}]{login}[/].{Account(machines)}");
                break;
            default:
                Theme.Line($"{Theme.Warning}[{Theme.Warn}]Signed in[/] to [{Theme.Muted}]{authority}[/] as [{Theme.Accent}]{login}[/] " +
                    $"[{Theme.Muted}](could not verify with the registry; it may be unreachable or the session expired).[/]");
                break;
        }

        Theme.Line($"[{Theme.Muted}]Registry from {Markup.Escape(Describe(source))}.[/]");
        if (trusted is not null)
            Theme.Line(CertificatePresenter.StatusLine(trusted));
        return exit;
    }

    // How many other machines the account line names before it counts the rest.
    private const int NamedMachines = 3;

    /// <summary>What the account holds, after a sign-in line: " old-laptop already backs up here; 1 connected app (`protostar machines` explains it)."; empty when it is not known.</summary>
    /// <remarks>
    /// Council testers who all signed in "as dev" read each other's machines and items as strangers' (wave 3), and a count alone,
    /// "Everything on this account is yours: 1 machine", read as this one while setup talked about old-laptop (wave 6). So the
    /// line names the machines that back up to the account. Machines are computers: an MCP client the registry registered as a
    /// machine is counted apart, so one laptop never reads as 2 (cli#331). When this machine is in the registry under another
    /// name than the one it now registers with, as an access token's machine is between `auth login --token` (the host's name)
    /// and <c>PROTOSTAR_TOKEN</c> (the token's name), the line says so: it is one machine, renamed (cli#352).
    /// </remarks>
    internal static string Account(AccountMachineCount? count)
    {
        if (count is null)
            return "";
        var others = count.Others.Count > NamedMachines
            ? [.. count.Others.Take(NamedMachines - 1).Select(Markup.Escape), $"{count.Others.Count - NamedMachines + 1} more machines"]
            : count.Others.Select(Markup.Escape).ToList();
        // A machine's name keeps its case, so only "this machine" opens with a capital.
        List<string> backers = [.. count.RecordedAs is null ? [] : new[] { "This machine" }, .. others];
        var who = backers.Count == 0 ? "No machine backs up here yet" : $"{Joined(backers)} already {(backers.Count == 1 ? "backs" : "back")} up here";
        var apps = count.ConnectedApps == 0 ? "" : $"; {SessionsPresenter.Count(count.ConnectedApps, "connected app")} (`protostar machines` explains {(count.ConnectedApps == 1 ? "it" : "them")})";
        return $" {who}{apps}.{Renamed(count)}";
    }

    // One machine under two names: what the registry has, and what this run registers it as from now on.
    private static string Renamed(AccountMachineCount count)
    {
        if (count is not { RecordedAs: { } recorded, NamedHere: { } here } || recorded == here)
            return "";
        var why = count.NamedByEnvironmentToken ? $", the name of the access token in {AuthConstants.TokenEnvVar}" : "";
        return $" This machine is '{Markup.Escape(recorded)}' in the registry, and backs up from here as '{Markup.Escape(here)}'{why}. Pass the same `--machine-name NAME` both ways to keep one name.";
    }

    private static string Joined(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    /// <summary>The <c>auth status --json</c> object: <c>ok</c>, <c>registry</c>, <c>registrySource</c> and <c>signIn</c>, named as in <c>protostar status --json</c>.</summary>
    internal static JsonObject StatusJson(SessionCheck check, RegistrySource source) => new()
    {
        ["ok"] = check.Verification == SessionVerification.Verified,
        ["registry"] = Authority(check.Registry),
        ["registrySource"] = Node(source),
        ["signIn"] = Node(new
        {
            state = check.Verification switch
            {
                SessionVerification.Verified => SignInState.SignedIn,
                SessionVerification.NoSession => SignInState.SignedOut,
                SessionVerification.Rejected => SignInState.Rejected,
                SessionVerification.Unreachable => SignInState.Unreachable,
                _ => SignInState.Unreadable,
            },
            login = check.Verification == SessionVerification.NoSession ? null : check.Login,
            problem = check.Verification == SessionVerification.Unreadable ? check.Problem : null,
            accessToken = check.IsAccessToken
                ? new
                {
                    name = check.Token?.Name, readOnly = check.Token?.ReadOnly, expiresAt = check.Token?.ExpiresAt,
                    problem = check.Verification == SessionVerification.Unreadable ? null : check.Problem,
                    source = check.FromEnvironment ? "environment" : "stored",
                }
                : null,
        }),
    };

    private static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, TranscriptJson.Options);

    internal static string Describe(RegistrySource source) => source switch
    {
        RegistrySource.Flag => "--registry",
        RegistrySource.Environment => AuthConstants.RegistryEnvVar,
        RegistrySource.ConfigFile => $"{CliTable.FromHome(ProtostarPaths.ConfigFile())} (saved by setup or auth login)",
        _ => "the built-in default",
    };

    /// <summary>Why a sign-in failed, as markup lines; also used by <c>setup</c>.</summary>
    internal static IEnumerable<string> Problem(SignInResult result)
    {
        var registry = Markup.Escape(result.Registry.ToString());
        var detail = Markup.Escape(result.Detail ?? string.Empty);
        switch (result.Failure)
        {
            case SignInFailure.RegistryUnreachable:
                yield return $"[{Theme.Fail}]Could not reach the registry at[/] [{Theme.Muted}]{registry}[/]: {detail}";
                break;
            case SignInFailure.NotARegistry:
                yield return $"[{Theme.Fail}]{Markup.Escape(Authority(result.Registry))} is not a protostar registry[/] (no valid /v1/meta response).";
                yield return $"[{Theme.Muted}]If the registry runs under .NET Aspire, use the 'api' resource URL from the dashboard, not the dashboard URL.[/]";
                break;
            case SignInFailure.Incompatible:
                yield return $"[{Theme.Fail}]{detail}[/]";
                break;
            case SignInFailure.TimedOut:
                yield return $"[{Theme.Fail}]Timed out waiting for the browser sign-in.[/]{(Waiting.Shown ? " Run the command again for a new link." : "")}";
                break;
            case SignInFailure.Rejected:
                yield return $"[{Theme.Fail}]Sign-in failed:[/] {detail}";
                break;
            case SignInFailure.SaveFailed:
                yield return $"[{Theme.Fail}]Signed in, but could not save the session to[/] [{Theme.Muted}]{Markup.Escape(ProtostarPaths.ConfigDir())}[/]. Set {ProtostarPaths.ConfigDirEnvVar} to the full path of a folder you can write to.";
                break;
        }
    }

    private static string Authority(Uri registry) => registry.GetLeftPart(UriPartial.Authority);
}
