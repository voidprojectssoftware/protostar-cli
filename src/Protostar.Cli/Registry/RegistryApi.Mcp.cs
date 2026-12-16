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
    /// <para>
    /// With <paramref name="machine"/>, every request names it in <see cref="McpMachineHeader"/> (registry#206), so what the registry
    /// writes is that machine's rather than the browser sign-in client's. Without it the requests are as they were before the header.
    /// </para>
    /// </remarks>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="tokens">Where the bearer token for <c>/mcp</c> comes from.</param>
    /// <param name="machine">This machine's id, only when the registry lists <c>mcp-machine</c> and this machine is registered there; otherwise <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels connecting.</param>
    public async Task<McpClient> ConnectMcpAsync(Uri registry, IMcpTokenProvider tokens, Guid? machine, CancellationToken cancellationToken)
    {
        var http = McpHttp(registry, tokens, machine, new HttpClientHandler());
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

    /// <summary>The header a request to <c>/mcp</c> names its machine in, for a registry that lists <c>mcp-machine</c> (registry#206).</summary>
    internal const string McpMachineHeader = "Protostar-Machine";

    // Made here, not in the async method, so the architecture test sees RegistryApi make it (an async body is a nested type).
    // Tests pass a stub handler for inner.
    internal static HttpClient McpHttp(Uri registry, IMcpTokenProvider tokens, Guid? machine, HttpMessageHandler inner) =>
        new(new McpBearer(registry, tokens, machine, inner)) { Timeout = Timeout.InfiniteTimeSpan };

    // Puts the MCP endpoint's bearer token on each request, asking for it again when it has expired or was refused, and names the
    // machine when there is one to name.
    private sealed class McpBearer : DelegatingHandler
    {
        private readonly Uri _registry;
        private readonly IMcpTokenProvider _tokens;
        private readonly string? _machine;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private McpTokenLookup? _current;

        public McpBearer(Uri registry, IMcpTokenProvider tokens, Guid? machine, HttpMessageHandler inner)
            : base(inner)
        {
            _registry = registry;
            _tokens = tokens;
            _machine = machine?.ToString();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = await TokenAsync(cancellationToken);
            if (token is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (_machine is not null)
                request.Headers.TryAddWithoutValidation(McpMachineHeader, _machine);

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
