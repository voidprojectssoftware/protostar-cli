using System.Text;
using Spectre.Console;

namespace Protostar.Cli.Auth;

/// <summary>The page the loopback listener shows the browser after a sign-in: the CLI's lines in a dark terminal panel.</summary>
/// <remarks>
/// Self-contained, because the listener has no network to offer: inline CSS, no script, no font, no image, and a
/// <see cref="ContentSecurityPolicy"/> that allows nothing else. Nothing from the callback URL reaches it: the page is
/// chosen by outcome alone, and the registry's name is the CLI's own and HTML-encoded. The lines are Spectre markup in
/// <see cref="Theme"/>'s styles, made HTML by <see cref="MarkupHtml"/>, so they read as the terminal does. A sign-in that
/// came back gets the mark (docs/process/cli-style.md, The mark), drawn by <see cref="Mark.Draw"/> from a fresh seed.
/// </remarks>
internal static class SignInPage
{
    /// <summary>The <c>Content-Security-Policy</c> header sent with every page: inline style, and nothing else.</summary>
    public const string ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>The panel's background. Every text colour in <see cref="Colours"/> is at least 4.5:1 on it (WCAG AA).</summary>
    internal const string Background = "#000000";

    /// <summary>The CSS colour of each text class: the terminal's foreground, and <see cref="Theme"/>'s colours as a dark terminal shows them.</summary>
    /// <remarks>
    /// The accent is <see cref="Theme"/>'s violet itself. Spectre's <c>green</c> and <c>red</c> are the terminal's own, and
    /// the dark ones of the 256-colour table fail AA on black, so the page takes the lighter ones a dark theme shows.
    /// </remarks>
    internal static readonly IReadOnlyDictionary<string, string> Colours = new Dictionary<string, string>
    {
        ["text"] = "#d0d0d0",
        ["accent"] = "#875fd7",
        ["ok"] = "#5faf5f",
        ["fail"] = "#ff5f5f",
        ["muted"] = "#949494",
    };

    private const string Back = "You can close this tab and return to the terminal.";

    /// <summary>The page for a sign-in that came back with a code, the mark drawn from <paramref name="seed"/>.</summary>
    public static string Success(Uri registry, int seed) =>
        Page("Signed in", Mark.Draw(seed, glyphs: true),
            $"[{Theme.Accent}]✦[/] [bold]Signed in to [{Theme.Accent}]{Markup.Escape(registry.Authority)}[/].[/]",
            $"  {Back}");

    /// <summary>The page for a sign-in the registry refused or the person cancelled.</summary>
    public static string Failure() =>
        Page("Sign-in failed", [],
            $"[{Theme.Fail}]✗[/] [bold]Sign-in failed.[/]",
            "  Return to the terminal, which says what went wrong. You can close this tab.");

    /// <summary>The page for any path but the callback.</summary>
    public static string NotFound() =>
        Page("Not found", [],
            $"[{Theme.Fail}]✗[/] [bold]Nothing here.[/]",
            "  This address only answers protostar's sign-in.");

    private static string Page(string title, string[] mark, params string[] lines)
    {
        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
            .Append("<meta name=\"color-scheme\" content=\"dark\">")
            .Append("<title>protostar: ").Append(title).Append("</title><style>").Append(Style()).Append("</style></head><body>")
            .Append("<main class=\"terminal\"><div class=\"bar\"><i></i><i></i><i></i><span class=\"muted\">protostar</span></div>")
            .Append("<div class=\"screen\">");
        if (mark.Length > 0)
            html.Append("<pre class=\"mark\" aria-hidden=\"true\">").AppendJoin('\n', mark.Select(MarkupHtml.ToHtml)).Append("</pre>");
        html.Append("<pre class=\"lines\">").AppendJoin('\n', lines.Select(MarkupHtml.ToHtml)).Append("</pre>")
            .Append("</div></main></body></html>");
        return html.ToString();
    }

    private static string Style() =>
        "*{box-sizing:border-box;margin:0}" +
        "html,body{height:100%}" +
        "body{display:flex;align-items:center;justify-content:center;padding:1.5rem;background:#16141f}" +
        $".terminal{{background:{Background};color:{Colours["text"]};border:1px solid #3a3550;border-radius:10px;" +
        "box-shadow:0 20px 60px rgba(0,0,0,.5);max-width:100%;overflow:hidden}" +
        ".bar{display:flex;align-items:center;gap:6px;padding:9px 14px;border-bottom:1px solid #26232f;" +
        "font:12px ui-monospace,'Cascadia Mono','DejaVu Sans Mono',Menlo,Consolas,monospace}" +
        ".bar i{width:11px;height:11px;border-radius:50%;background:#3a3550}" +
        ".bar span{margin-left:8px}" +
        ".screen{display:flex;flex-wrap:wrap;align-items:center;gap:1.5rem 2.5rem;padding:1.75rem 2.25rem}" +
        "pre{font:15px/1.35 ui-monospace,'Cascadia Mono','DejaVu Sans Mono',Menlo,Consolas,monospace;white-space:pre}" +
        ".lines{white-space:pre-wrap}" +
        ".mark{font-size:20px;line-height:1.2}" +
        // Each cell one column wide, whichever font has the braille.
        ".mark span{display:inline-block;width:1ch;text-align:center}" +
        ".bold{font-weight:bold}" +
        string.Concat(Colours.Where(c => c.Key != "text").Select(c => $".{c.Key}{{color:{c.Value}}}"));
}
