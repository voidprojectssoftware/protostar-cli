using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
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
    /// <para>
    /// A registry that answers <c>400 unknown-machine</c> no longer knows the machine (it was removed there, say). The first such
    /// answer in the process registers the machine again, once: when that works the request is sent again with the header, and when
    /// it does not, it is sent again without, and no request names the machine for the rest of the process. A request is sent at
    /// most twice, and a later <c>unknown-machine</c> is answered as it came.
    /// </para>
    /// </remarks>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="tokens">Where the bearer token for <c>/mcp</c> comes from.</param>
    /// <param name="machine">This machine, only when the registry lists <c>mcp-machine</c> and this machine is registered there; otherwise <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels connecting.</param>
    public async Task<McpClient> ConnectMcpAsync(Uri registry, IMcpTokenProvider tokens, McpMachineName? machine, CancellationToken cancellationToken)
    {
        var http = McpHttp(registry, tokens, machine, RegistryConnections.Traced());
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
    internal static HttpClient McpHttp(Uri registry, IMcpTokenProvider tokens, McpMachineName? machine, HttpMessageHandler inner) =>
        new(new McpBearer(registry, tokens, machine, inner)) { Timeout = Timeout.InfiniteTimeSpan };

    // Puts the MCP endpoint's bearer token on each request, asking for it again when it has expired or was refused, and names the
    // machine while there is one to name.
    private sealed class McpBearer : DelegatingHandler
    {
        private readonly Uri _registry;
        private readonly IMcpTokenProvider _tokens;
        private readonly Func<CancellationToken, Task<bool>>? _registerAgain;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly SemaphoreSlim _recovering = new(1, 1);
        private readonly Lock _state = new();
        private McpTokenLookup? _current;

        // The machine named, until the registry refuses it and it cannot be registered again; and how many times that was settled
        // (zero or one), so a request sent before it is sent again once and one sent after is not.
        private string? _machine;
        private int _settled;

        public McpBearer(Uri registry, IMcpTokenProvider tokens, McpMachineName? machine, HttpMessageHandler inner)
            : base(inner)
        {
            _registry = registry;
            _tokens = tokens;
            _machine = machine?.Id.ToString();
            _registerAgain = machine?.RegisterAgainAsync;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = await TokenAsync(cancellationToken);
            if (token is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            string? named;
            int settled;
            lock (_state)
            {
                named = _machine;
                settled = _settled;
            }

            if (named is not null)
            {
                // Buffered, so the request can be sent again if the registry does not know the machine.
                if (request.Content is not null)
                    await request.Content.LoadIntoBufferAsync(cancellationToken);
                request.Headers.TryAddWithoutValidation(McpMachineHeader, named);
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                _current = null;
            if (named is null || !await IsUnknownMachineAsync(response, cancellationToken))
                return response;

            if (await SettleAsync(settled, cancellationToken) is not { } again)
                return response;

            response.Dispose();
            request.Headers.Remove(McpMachineHeader);
            if (again.Machine is not null)
                request.Headers.TryAddWithoutValidation(McpMachineHeader, again.Machine);
            return await base.SendAsync(request, cancellationToken);
        }

        // Registers the machine again the first time the registry does not know it, and says how to send a request again that was
        // sent before that: with the machine, or without it. Null for a request sent after it, which is not sent again.
        private async Task<Resend?> SettleAsync(int sentAt, CancellationToken cancellationToken)
        {
            await _recovering.WaitAsync(cancellationToken);
            try
            {
                lock (_state)
                {
                    if (_settled != sentAt)
                        return new Resend(_machine);
                    if (_settled > 0)
                        return null;
                }

                var registered = false;
                try
                {
                    registered = await _registerAgain!(cancellationToken);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // A registration that failed is as one refused: the machine is not named again.
                }
                finally
                {
                    lock (_state)
                    {
                        if (!registered)
                            _machine = null;
                        _settled++;
                    }
                }

                lock (_state)
                    return new Resend(_machine);
            }
            finally
            {
                _recovering.Release();
            }
        }

        private static async Task<bool> IsUnknownMachineAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            if (response.StatusCode != HttpStatusCode.BadRequest ||
                response.Content.Headers.ContentType?.MediaType is not ("application/json" or "application/problem+json"))
                return false;

            // Read from a buffer, so the MCP client can still read the answer when it is passed on.
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            try
            {
                return JsonSerializer.Deserialize<ProblemBody>(body, TranscriptJson.Options)?.Type == UnknownMachineType;
            }
            catch (JsonException)
            {
                return false;
            }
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
            {
                _gate.Dispose();
                _recovering.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed record Resend(string? Machine);
    }
}

/// <summary>The machine <c>protostar mcp</c> names on its requests to <c>/mcp</c>, and how to register it again.</summary>
/// <param name="Id">The machine's id, registered with the registry.</param>
/// <param name="RegisterAgainAsync">
/// Forgets the registration and registers the machine again, for a registry that answered <c>unknown-machine</c>; whether it is
/// registered now. Called at most once per process.
/// </param>
internal sealed record McpMachineName(Guid Id, Func<CancellationToken, Task<bool>> RegisterAgainAsync);
