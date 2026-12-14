using System.Net;
using System.Net.Http.Headers;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Protostar.Cli.Auth;

namespace Protostar.Cli.Registry;

internal sealed partial class RegistryApi
{
    /// <summary>Connects an MCP client to the registry's <c>/mcp</c> endpoint over Streamable HTTP, signed in with <paramref name="tokens"/>.</summary>
    /// <remarks>
    /// <para>
    /// Its own <see cref="HttpClient"/>, made here so it carries <c>traceparent</c> as every registry call does (ADR 0006): each
    /// forwarded request is a client span under the MCP server span of the call that made it, and the registry's spans join that
    /// trace. No timeout of its own, since a tool call takes as long as the registry takes; cancellation comes from the caller.
    /// </para>
    /// <para>
    /// The token is asked for when there is none yet, when the browser sign-in's token has expired, and after a <c>401</c>, so a
    /// server that runs all day renews it with <c>resource=&lt;registry&gt;/mcp</c> instead of failing an hour in.
    /// </para>
    /// </remarks>
    public async Task<McpClient> ConnectMcpAsync(Uri registry, IMcpTokenProvider tokens, CancellationToken cancellationToken)
    {
        var http = McpHttp(registry, tokens);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(registry, AuthConstants.McpPath),
                TransportMode = HttpTransportMode.StreamableHttp,
                Name = "protostar-registry",
            },
            http,
            loggerFactory: null,
            ownsHttpClient: true);

        return await McpClient.CreateAsync(
            transport,
            new McpClientOptions { ClientInfo = new Implementation { Name = "protostar", Version = CliInfo.Version } },
            loggerFactory: null,
            cancellationToken);
    }

    // Made here, not in the async method, so the architecture test sees RegistryApi make it (an async body is a nested type).
    private static HttpClient McpHttp(Uri registry, IMcpTokenProvider tokens) =>
        new(new McpBearer(registry, tokens, new HttpClientHandler())) { Timeout = Timeout.InfiniteTimeSpan };

    // Puts the MCP endpoint's bearer token on each request, asking for it again when it has expired or was refused.
    private sealed class McpBearer : DelegatingHandler
    {
        private readonly Uri _registry;
        private readonly IMcpTokenProvider _tokens;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private McpTokenLookup? _current;

        public McpBearer(Uri registry, IMcpTokenProvider tokens, HttpMessageHandler inner)
            : base(inner)
        {
            _registry = registry;
            _tokens = tokens;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = await TokenAsync(cancellationToken);
            if (token is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var response = await base.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                _current = null;
            return response;
        }

        private async Task<string?> TokenAsync(CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (_current is not { Token: not null } current || current.ExpiresAtUtc is { } expires && DateTimeOffset.UtcNow >= expires.AddSeconds(-30))
                    _current = current = await _tokens.GetAsync(_registry, cancellationToken);
                return current.Token;
            }
            finally
            {
                _gate.Release();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _gate.Dispose();
            base.Dispose(disposing);
        }
    }
}
