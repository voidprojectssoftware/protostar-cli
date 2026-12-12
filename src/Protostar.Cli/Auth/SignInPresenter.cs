using Spectre.Console;

namespace Protostar.Cli.Auth;

/// <summary>The console face of <see cref="ISignInService"/> for <c>auth login</c> and <c>auth status</c>.</summary>
internal static class SignInPresenter
{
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

    /// <summary>Renders <c>auth status</c>; always exits 0, since "not logged in" is an answer, not an error.</summary>
    /// <param name="check">The session check.</param>
    /// <param name="source">Where the registry checked was chosen, shown so a surprising registry can be traced.</param>
    public static int RenderStatus(SessionCheck check, RegistrySource source)
    {
        var authority = Markup.Escape(Authority(check.Registry));
        var login = Markup.Escape(check.Login ?? "(unknown)");
        switch (check.Verification)
        {
            case SessionVerification.Verified when check.Token is { } token:
                Theme.Line($"{Theme.Done}[{Theme.Ok}]Using the {Markup.Escape(AccessTokenPresenter.Describe(token))}[/] for [{Theme.Muted}]{authority}[/] as [{Theme.Accent}]{login}[/].");
                AnsiConsole.MarkupLine($"[{Theme.Muted}]It comes from {AuthConstants.TokenEnvVar}, which is used instead of any stored sign-in.[/]");
                break;
            case var verification when check.FromEnvironment:
                Theme.Line(verification == SessionVerification.Unreachable
                    ? $"{Theme.Warning}[{Theme.Warn}]Using the access token in {AuthConstants.TokenEnvVar}[/] for [{Theme.Muted}]{authority}[/] [{Theme.Muted}](could not verify it; the registry may be unreachable).[/]"
                    : $"{Theme.Failed}[{Theme.Fail}]The access token in {AuthConstants.TokenEnvVar} does not work[/] for [{Theme.Muted}]{authority}[/]. {Markup.Escape(check.Problem ?? string.Empty)}");
                break;
            case SessionVerification.NoSession:
                AnsiConsole.MarkupLine($"Not logged in to [{Theme.Muted}]{authority}[/].");
                break;
            case SessionVerification.Verified:
                AnsiConsole.MarkupLine($"{Theme.Done}[{Theme.Ok}]Logged in[/] to [{Theme.Muted}]{authority}[/] as [{Theme.Accent}]{login}[/].");
                break;
            default:
                Theme.Line($"{Theme.Warning}[{Theme.Warn}]Logged in[/] to [{Theme.Muted}]{authority}[/] as [{Theme.Accent}]{login}[/] " +
                    $"[{Theme.Muted}](could not verify with the registry; it may be unreachable or the session expired).[/]");
                break;
        }

        AnsiConsole.MarkupLine($"[{Theme.Muted}]Registry from {Markup.Escape(Describe(source))}.[/]");
        return 0;
    }

    internal static string Describe(RegistrySource source) => source switch
    {
        RegistrySource.Flag => "--registry",
        RegistrySource.Environment => AuthConstants.RegistryEnvVar,
        RegistrySource.ConfigFile => $"{ProtostarPaths.ConfigFile()} (saved by setup or auth login)",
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
