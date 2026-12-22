using System.Globalization;
using System.Net;
using Duende.IdentityModel.OidcClient.Browser;
using Protostar.Cli.Auth;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The page the loopback listener shows after a browser sign-in (issue #405), and the markup-to-HTML converter it is drawn with.</summary>
public sealed class SignInPageTests
{
    private static readonly Uri Registry = new("https://registry.example:8443");

    [Fact]
    public void Markup_becomes_spans_with_the_theme_classes_and_its_text_is_html_encoded()
    {
        Assert.Equal(
            "<span class=\"bold\">a &lt;b&gt; &amp; &quot;c&quot; &#39;d&#39;</span>",
            MarkupHtml.ToHtml("[bold]a <b> & \"c\" 'd'[/]"));
        Assert.Equal("<span class=\"accent\">x</span>", MarkupHtml.ToHtml("[#875fd7]x[/]"));
        Assert.Equal("<span class=\"accent\">x</span>", MarkupHtml.ToHtml("[purple]x[/]"));
        Assert.Equal("<span class=\"muted\">·</span> <span class=\"ok\">✓</span><span class=\"fail\">✗</span>",
            MarkupHtml.ToHtml("[grey]·[/] [green]✓[/][red]✗[/]"));
        Assert.Equal("<span class=\"bold accent\">n</span>", MarkupHtml.ToHtml("[bold #875fd7]n[/]"));
    }

    [Fact]
    public void Escaped_brackets_unknown_styles_and_unclosed_tags_stay_balanced_text()
    {
        Assert.Equal("[x] a]", MarkupHtml.ToHtml("[[x]] a]"));
        Assert.Equal("<span>u</span>", MarkupHtml.ToHtml("[underline]u[/]"));
        Assert.Equal("<span class=\"bold\">open</span>", MarkupHtml.ToHtml("[bold]open"));
        Assert.Equal("&lt;script&gt;[", MarkupHtml.ToHtml("<script>["));
    }

    [Fact]
    public void The_success_page_has_the_mark_as_spans_and_the_success_line()
    {
        var page = SignInPage.Success(Registry, seed: 155);

        var mark = string.Join('\n', Mark.Draw(155, glyphs: true).Select(MarkupHtml.ToHtml));
        Assert.Contains($"<pre class=\"mark\" aria-hidden=\"true\">{mark}</pre>", page);
        Assert.Contains("<span class=\"bold\">✦</span>", page);
        Assert.Contains("<span class=\"accent\">", page);
        Assert.Contains("Signed in to <span class=\"accent\">registry.example:8443</span>.", page);
        Assert.Contains("You can close this tab and return to the terminal.", page);
        Assert.DoesNotContain("<script", page, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_failure_and_not_found_pages_say_so_without_the_mark()
    {
        var failure = SignInPage.Failure();
        Assert.Contains("<span class=\"fail\">✗</span> <span class=\"bold\">Sign-in failed.</span>", failure);
        Assert.Contains("Return to the terminal, which says what went wrong. You can close this tab.", failure);
        Assert.DoesNotContain("class=\"mark\"", failure);

        Assert.Contains("Nothing here.", SignInPage.NotFound());
        Assert.DoesNotContain("class=\"mark\"", SignInPage.NotFound());
    }

    [Fact]
    public void Every_text_colour_passes_wcag_aa_on_the_panel()
    {
        foreach (var (name, colour) in SignInPage.Colours)
            Assert.True(Contrast(colour, SignInPage.Background) >= 4.5, $"{name} {colour}: {Contrast(colour, SignInPage.Background):F2}");
    }

    [Fact]
    public async Task The_listener_serves_the_pages_with_their_status_and_policy_and_never_echoes_the_callback()
    {
        var (status, headers, body, result) = await SignIn("/callback?code=SECRETCODE123&state=STATE456&iss=https%3A%2F%2Fregistry.example");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(SignInPage.ContentSecurityPolicy, headers.GetValues("Content-Security-Policy").Single());
        Assert.StartsWith("default-src 'none'; style-src 'unsafe-inline'", SignInPage.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.Contains("class=\"mark\"", body);
        Assert.Contains("Signed in to", body);
        Assert.DoesNotContain("SECRETCODE123", body);
        Assert.DoesNotContain("STATE456", body);
        Assert.Contains("SECRETCODE123", result.Response);

        (status, headers, body, _) = await SignIn("/callback?error=access_denied&error_description=%3Cscript%3Ealert(1)%3C%2Fscript%3E&state=STATE456");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(SignInPage.ContentSecurityPolicy, headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("Sign-in failed.", body);
        Assert.DoesNotContain("access_denied", body);
        Assert.DoesNotContain("alert(1)", body);
        Assert.DoesNotContain("STATE456", body);
    }

    [Fact]
    public async Task Any_other_path_is_a_404_with_the_policy()
    {
        var browser = new LoopbackBrowser(openBrowser: false, Registry);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var signIn = browser.InvokeAsync(new BrowserOptions("https://registry.example/authorize", browser.RedirectUri), cancel.Token);
        using var http = new HttpClient();

        using var other = await Get(http, $"http://127.0.0.1:{browser.Port}/favicon.ico?code=SECRETCODE123");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(SignInPage.ContentSecurityPolicy, other.Headers.GetValues("Content-Security-Policy").Single());
        Assert.DoesNotContain("SECRETCODE123", await other.Content.ReadAsStringAsync());

        using var callback = await Get(http, $"http://127.0.0.1:{browser.Port}/callback?code=c");
        Assert.Equal(BrowserResultType.Success, (await signIn).ResultType);
    }

    private static async Task<(HttpStatusCode, System.Net.Http.Headers.HttpResponseHeaders, string, BrowserResult)> SignIn(string pathAndQuery)
    {
        var browser = new LoopbackBrowser(openBrowser: false, Registry);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var signIn = browser.InvokeAsync(new BrowserOptions("https://registry.example/authorize", browser.RedirectUri), cancel.Token);
        using var http = new HttpClient();
        using var response = await Get(http, $"http://127.0.0.1:{browser.Port}{pathAndQuery}");
        var body = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, response.Headers, body, await signIn);
    }

    // The listener starts on its own task, so the first request may come before it binds.
    private static async Task<HttpResponseMessage> Get(HttpClient http, string url)
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                return await http.GetAsync(url);
            }
            catch (HttpRequestException) when (tries < 50)
            {
                await Task.Delay(100);
            }
        }
    }

    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int i)
        {
            var c = int.Parse(hex.AsSpan(1 + 2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(1) + 0.0722 * Channel(2);
    }
}
