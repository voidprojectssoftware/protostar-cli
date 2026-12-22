using System.Net;
using System.Text;
using Duende.IdentityModel.OidcClient.Browser;
using Spectre.Console;

namespace Protostar.Cli.Auth;

/// <summary>
/// The <see cref="IBrowser"/> OidcClient drives for the native-app loopback flow (RFC 8252). It binds
/// the ephemeral 127.0.0.1 port chosen at construction, opens the system browser at the authorize URL
/// (or prints it when <c>--no-browser</c> was passed), waits for the OAuth redirect to
/// <c>/callback</c>, serves the "you can close this tab" page (<see cref="SignInPage"/>), and hands the full callback URL back to
/// OidcClient for the PKCE code exchange. OpenIddict ignores the port when matching the registered
/// loopback redirect URI, so any free port works.
/// </summary>
internal sealed class LoopbackBrowser : IBrowser
{
    private readonly bool _openBrowser;
    private readonly Uri _registry;
    private readonly string? _reason;

    /// <param name="openBrowser">Whether to try to open the system browser; the URL is printed either way.</param>
    /// <param name="registry">The registry signed in to.</param>
    /// <param name="reason">A line of markup printed before the URL, saying why this sign-in is asked for; <c>null</c> for none.</param>
    public LoopbackBrowser(bool openBrowser, Uri registry, string? reason = null)
    {
        _openBrowser = openBrowser;
        _registry = registry;
        _reason = reason;
        Port = FreeLoopbackPort();
        RedirectUri = $"http://127.0.0.1:{Port}{AuthConstants.CallbackPath}";
    }

    public int Port { get; }

    /// <summary>The redirect URI OidcClient must advertise; the listener answers on the same port.</summary>
    public string RedirectUri { get; }

    public async Task<BrowserResult> InvokeAsync(BrowserOptions options, CancellationToken cancellationToken = default)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        listener.Start();

        // Skip the launch attempt on a display-less session: xdg-open can "succeed" with no browser
        // actually shown, which would otherwise hide the URL and strand a headless user.
        // The launcher shares the terminal and may print to it, so no waiting line runs under it.
        using (Waiting.Pause())
        {
            if (_reason is not null)
                AnsiConsole.MarkupLine(_reason);

            // The redirect comes back to 127.0.0.1 here, which a browser on another machine, or none at all, cannot reach.
            if (CannotComeBack())
                Theme.Line(SignInPresenter.TokenRoute(_registry));

            var opened = _openBrowser && !IsHeadless() && BrowserLauncher.TryOpen(options.StartUrl);

            AnsiConsole.MarkupLine(opened
                ? "Opening your browser to sign in. If it doesn't open, use the URL below, then return here."
                : "Open this URL to sign in:");

            // Always print the URL raw (not through Spectre) so it is never word-wrapped, stays
            // copy-pasteable, and is available even when we did open a browser.
            Console.WriteLine(options.StartUrl);
        }

        using var waiting = Waiting.Start("Waiting for your browser, Ctrl+C stops");

        await using var registration = cancellationToken.Register(() =>
        {
            try { listener.Stop(); } catch { /* already stopped */ }
        });

        string? first = null;
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = first is null
                    ? await listener.GetContextAsync()
                    : await listener.GetContextAsync().WaitAsync(FollowUpWait, cancellationToken);
            }
            catch (TimeoutException)
            {
                // The follow-up sign-in did not come back; the first one stands on its own.
                return Success(first!);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                if (first is not null)
                    return Success(first);
                return new BrowserResult
                {
                    ResultType = BrowserResultType.Timeout,
                    Error = "Timed out waiting for the browser sign-in.",
                };
            }

            if (!string.Equals(context.Request.Url!.AbsolutePath, AuthConstants.CallbackPath, StringComparison.Ordinal))
            {
                await RespondAsync(context, 404, SignInPage.NotFound());
                continue;
            }

            var callback = context.Request.Url!.AbsoluteUri;
            var failed = context.Request.Url!.Query.Contains("error=", StringComparison.Ordinal);
            if (first is null && !failed && _then is { } then)
            {
                // The same visit goes on to sign in for /mcp: the registry's own sign-in cookie is set now, so it answers at once.
                first = callback;
                Redirect(context, then);
                continue;
            }

            if (first is not null)
                FollowUpCallback = callback;

            await RespondAsync(context, 200, failed && first is null
                ? SignInPage.Failure()
                : SignInPage.Success(_registry, Random.Shared.Next()));

            return Success(first ?? callback);
        }
    }

    /// <summary>Sends the browser on to <paramref name="startUrl"/> after the first successful callback, in the same tab.</summary>
    /// <remarks>
    /// The browser sign-in for <c>/mcp</c> (registry ADR 0007): the API refuses a token issued for a resource, so the CLI needs two,
    /// and the second authorize request needs no one to click anything. Its callback is <see cref="FollowUpCallback"/>; one that does
    /// not come back within 30 seconds is given up on, and the first sign-in is returned on its own.
    /// </remarks>
    public void ThenSignIn(string startUrl) => _then = startUrl;

    /// <summary>The callback URL of the sign-in started by <see cref="ThenSignIn"/>, once it came back; <c>null</c> otherwise.</summary>
    public string? FollowUpCallback { get; private set; }

    private static readonly TimeSpan FollowUpWait = TimeSpan.FromSeconds(30);

    private string? _then;

    private static BrowserResult Success(string callback) => new() { ResultType = BrowserResultType.Success, Response = callback };

    private static void Redirect(HttpListenerContext context, string location)
    {
        context.Response.StatusCode = 302;
        context.Response.RedirectLocation = location;
        context.Response.ContentLength64 = 0;
        context.Response.Close();
    }

    // True when no GUI session is available to open a browser. Only the xdg-open family (anything
    // that isn't Windows or macOS) depends on an X11/Wayland display; on Windows/macOS the system
    // launcher works without these variables, so they are never treated as headless here.
    private static bool IsHeadless()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return false;

        return string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
    }

    // An SSH session's browser, if it has one, runs on the machine the user sits at.
    private static bool CannotComeBack() =>
        IsHeadless()
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_CONNECTION"))
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_TTY"));

    // The page is the CLI's own (SignInPage); nothing from the request is echoed into it.
    private static async Task RespondAsync(HttpListenerContext context, int status, string page)
    {
        var body = Encoding.UTF8.GetBytes(page);
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers["Content-Security-Policy"] = SignInPage.ContentSecurityPolicy;
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.ContentLength64 = body.Length;
        await context.Response.OutputStream.WriteAsync(body);
        context.Response.Close();
    }

    private static int FreeLoopbackPort()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
