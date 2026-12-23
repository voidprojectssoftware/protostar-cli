using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Auth;

/// <summary>
/// Builds the <see cref="OidcClient"/> the auth commands drive against a registry. The client speaks
/// OIDC against the registry's discovery document (<c>/.well-known/openid-configuration</c>), so the
/// authorize/token/userinfo endpoints are discovered rather than hand-built.
/// </summary>
internal static class OidcClientFactory
{
    /// <summary>How long loading the discovery document may take, the first wait and the one request again included.</summary>
    public static readonly TimeSpan DiscoveryWait = RegistryWakeUp.Patience;

    // A test's own wake-up handler, on its flow only; null outside a test.
    private static readonly AsyncLocal<Func<HttpMessageHandler>?> TestHandler = new();

    /// <summary>For tests: clients made on the calling flow send through <paramref name="handler"/> until the result is disposed.</summary>
    /// <remarks>Lets a test give <see cref="RegistryWakeUp"/> its own state and a short first wait over plain loopback connections.</remarks>
    internal static IDisposable SendingThrough(Func<HttpMessageHandler> handler)
    {
        var previous = TestHandler.Value;
        TestHandler.Value = handler;
        return new Restore(() => TestHandler.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    /// <summary>
    /// Loads the registry's discovery document and creates a client for it. Pass a <paramref name="browser"/>
    /// for interactive login (it supplies the loopback redirect URI); omit it for refresh/userinfo-only use.
    /// </summary>
    /// <param name="scope">The scopes to ask for; <see cref="AuthConstants.Scopes"/>, the everyday sign-in's, when <c>null</c>.</param>
    /// <returns>The client, or <c>null</c> with the reason when the discovery document could not be loaded.</returns>
    /// <remarks>
    /// Left to itself, <see cref="OidcClient"/> loads the document on first use and throws
    /// <see cref="InvalidOperationException"/> when it cannot, which is how an unreachable registry used to surface as a
    /// raw "Error loading discovery document". Loading it here first makes that an ordinary result for callers.
    /// </remarks>
    public static async Task<(OidcClient? Client, string? Error)> CreateAsync(
        Uri registry, LoopbackBrowser? browser, CancellationToken cancellationToken, bool loadProfile = true, string? scope = null)
    {
        var options = new OidcClientOptions
        {
            Authority = registry.GetLeftPart(UriPartial.Authority),
            ClientId = AuthConstants.ClientId,

            // Sign-in is not part of a command's trace: only RegistryApi's client propagates (ADR 0006).
            // A registry waking up (registry ADR 0015) is asked again once.
            BackchannelHandler = TestHandler.Value?.Invoke() ?? new RegistryWakeUp(RegistryConnections.Untraced()),

            // The token request, a refresh above all, waits as long as a waking registry may take: one abandoned while the
            // registry goes on doing it burns the refresh token (cli#415). RegistryWakeUp never sends it again after a timeout.
            BackchannelTimeout = TokenRefresh.Current,
            Scope = scope ?? AuthConstants.Scopes,
            Browser = browser,
            RedirectUri = browser?.RedirectUri ?? string.Empty,

            // The registry advertises a plain authorize endpoint (no PAR), and a userinfo call after
            // login keeps the profile claims (incl. github_login) on the returned principal.
            DisablePushedAuthorization = true,
            // The MCP endpoint's sign-in skips it: its token is for /mcp, not for userinfo.
            LoadProfile = loadProfile,

            // The document was loaded just below; login would otherwise fetch it again.
            RefreshDiscoveryDocumentForLogin = false,
        };

        // The document is a GET: a registry still asleep after RegistryWakeUp's first wait is asked again within this.
        using var http = new HttpClient(TestHandler.Value?.Invoke() ?? new RegistryWakeUp(RegistryConnections.Untraced())) { Timeout = DiscoveryWait };
        DiscoveryDocumentResponse discovery;
        try
        {
            discovery = await http.GetDiscoveryDocumentAsync(
                new DiscoveryDocumentRequest { Address = options.Authority, Policy = options.Policy.Discovery }, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // A timeout is thrown, not returned as an error, and uncaught it ended the command without a word.
            RegistryEndpoint.NoteTimeout(ex, registry);
            return (null, ex.Message);
        }
        // The document's own load catches everything. A certificate that is refused must stop the command and say why.
        if (discovery.Exception is RegistryRefusedException refused)
            throw refused;
        if (discovery.IsError)
            return (null, discovery.Error);

        // The same fields OidcClient copies when it loads the document itself.
        options.ProviderInformation = new ProviderInformation
        {
            IssuerName = discovery.Issuer,
            KeySet = discovery.KeySet,
            AuthorizeEndpoint = discovery.AuthorizeEndpoint,
            TokenEndpoint = discovery.TokenEndpoint,
            EndSessionEndpoint = discovery.EndSessionEndpoint,
            UserInfoEndpoint = discovery.UserInfoEndpoint,
            PushedAuthorizationRequestEndpoint = discovery.PushedAuthorizationRequestEndpoint,
            TokenEndPointAuthenticationMethods = discovery.TokenEndpointAuthenticationMethodsSupported,
        };
        return (new OidcClient(options), null);
    }

    /// <summary>The MCP endpoint's resource identifier (RFC 8707) for the registry whose client <paramref name="oidc"/> is.</summary>
    /// <remarks>The registry names it from its issuer, so it is made from the issuer the discovery document gave, not from the URL typed.</remarks>
    public static string McpResource(OidcClient oidc) =>
        oidc.Options.ProviderInformation.IssuerName.TrimEnd('/') + AuthConstants.McpPath;
}
