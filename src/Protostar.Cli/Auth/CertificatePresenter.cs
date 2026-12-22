using System.Text.Json.Nodes;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Auth;

/// <summary>The console face of <see cref="IRegistryTrust"/> and of the keys this machine remembers.</summary>
internal static class CertificatePresenter
{
    /// <summary>Settles the certificate of the registry <paramref name="option"/> names, asking on a terminal, before <c>setup</c> or <c>auth login</c> signs in.</summary>
    /// <param name="trust">The service.</param>
    /// <param name="option">The command's <c>--registry</c>.</param>
    /// <param name="expected">The command's <c>--trust-certificate</c>.</param>
    /// <param name="yes">The command's <c>--yes</c>, which answers a plan and never this question.</param>
    /// <param name="json">The command's <c>--json</c>.</param>
    /// <param name="cancellationToken">Cancels the connection.</param>
    /// <remarks>A URL that is not one is left for the command to refuse.</remarks>
    public static async Task SettleAsync(IRegistryTrust trust, string? option, string? expected, bool yes, bool json, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(option);
        }
        catch (FormatException)
        {
            return;
        }

        var mayAsk = Terminal.CanAsk && !yes && !json;
        var why = json ? "--json asks nothing" : yes ? "--yes does not answer for it" : Terminal.WhyNotAsked;
        var remembered = await Waiting.ForAsync(
            $"Checking the certificate of {Waiting.Registry(option)}",
            () => trust.SettleAsync(registry, KeyFingerprint.Parse(expected), mayAsk ? key => Ask(registry, key) : null, why, cancellationToken));
        if (remembered is not null && !json)
            Theme.Line($"{Theme.Done}This machine now trusts the key of [{Theme.Muted}]{Markup.Escape(TrustedKeys.Origin(registry))}[/]. [{Theme.Muted}]`protostar auth forget-certificate` undoes it.[/]");
    }

    /// <summary>What a <c>--trust-certificate</c> value that is no fingerprint is refused with, or <c>null</c> when it is fine.</summary>
    public static string? Problem(string? expected) => expected is null || KeyFingerprint.Parse(expected) is not null
        ? null
        : "--trust-certificate takes a key's fingerprint as the server prints it: sha256/ and 44 characters.";

    // Everything a person needs to answer, then the question, with no as what Enter gives.
    private static bool Ask(Uri registry, string key)
    {
        using (Waiting.Pause())
        {
            var origin = Markup.Escape(TrustedKeys.Origin(registry));
            Theme.Line($"No authority this machine trusts signed the certificate of [{Theme.Accent}]{origin}[/].");
            Theme.Line("That is normal for a registry on a home network. Its key's fingerprint is:");
            Theme.Line("");
            Theme.Line($"  [{Theme.Accent}]{Markup.Escape(key)}[/]");
            Theme.Line("");
            Theme.Line("Compare it with the one the server printed. If they differ, something else is answering: say no.");
            Theme.Line($"[{Theme.Muted}]Your browser still warns at sign-in, because it does its own check. That is expected.[/]");
            return Terminal.Confirm($"{Theme.Decision}Is it the same? Yes trusts this key for {origin} from now on.", safeDefault: false);
        }
    }

    /// <summary>The line <c>auth status</c> adds when a remembered key is in use.</summary>
    public static string StatusLine(TrustedKey trusted) =>
        $"[{Theme.Muted}]Certificate trusted by its key, {Markup.Escape(trusted.Key)}, since {trusted.TrustedAt.ToLocalTime():yyyy-MM-dd}. `protostar auth forget-certificate` forgets it.[/]";

    /// <summary>A remembered key as <c>--json</c> gives it: <c>fingerprint</c> and <c>trustedAt</c>.</summary>
    public static JsonObject Record(TrustedKey trusted) => new() { ["fingerprint"] = trusted.Key, ["trustedAt"] = trusted.TrustedAt };

    /// <summary>Renders <c>auth forget-certificate</c> and returns 0: there being nothing to forget is what was asked for.</summary>
    public static int RenderForgotten(Uri registry, TrustedKey? forgotten, bool json)
    {
        var origin = TrustedKeys.Origin(registry);
        if (json)
        {
            var record = new JsonObject { ["registry"] = origin, ["outcome"] = forgotten is null ? "notRemembered" : "forgotten" };
            if (forgotten is not null)
                record["certificate"] = Record(forgotten);
            SessionsJson.WriteObject(record);
            return 0;
        }

        Theme.Line(forgotten is null
            ? $"No key is remembered for [{Theme.Muted}]{Markup.Escape(origin)}[/], so its certificate is checked as any website's."
            : $"{Theme.Done}[{Theme.Ok}]Forgot the key[/] of [{Theme.Muted}]{Markup.Escape(origin)}[/]. [{Theme.Muted}]`protostar setup` asks about it again.[/]");
        return 0;
    }
}
