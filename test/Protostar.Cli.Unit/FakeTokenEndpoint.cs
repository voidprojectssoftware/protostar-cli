using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Protostar.Cli.Unit;

/// <summary>A registry's OIDC endpoints on a loopback port: its discovery document, and a token endpoint that rotates refresh tokens as the registry does.</summary>
/// <remarks>
/// A refresh token is good for one use, as with OpenIddict: the endpoint marks it used when the request arrives, before it waits
/// <see cref="Delay"/>, so a client that gives up while it waits has burned it. A used one is refused with <c>invalid_grant</c>.
/// </remarks>
internal sealed class FakeTokenEndpoint : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly ConcurrentDictionary<string, bool> _used = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _requests = new();
    private int _issued;

    public FakeTokenEndpoint(params string[] valid)
    {
        Port = FreePort();
        foreach (var token in valid)
            _used[token] = false;
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _ = ServeAsync();
    }

    public int Port { get; }

    public Uri Registry => new($"http://127.0.0.1:{Port}");

    /// <summary>How long the token endpoint takes to answer, after it has marked the refresh token used.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Every request, as <c>METHOD /path</c>.</summary>
    public IReadOnlyList<string> Requests => [.. _requests];

    /// <summary>How many token requests arrived.</summary>
    public int TokenRequests => _requests.Count(r => r.StartsWith("POST /connect/token", StringComparison.Ordinal));

    /// <summary>The last refresh token handed out, which is the only one still good.</summary>
    public string? Issued { get; private set; }

    public void Dispose() => _listener.Close();

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            _ = AnswerAsync(context);
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var path = request.Url!.AbsolutePath;
        _requests.Enqueue($"{request.HttpMethod} {path}");
        var authority = $"http://127.0.0.1:{Port}";
        try
        {
            switch (path)
            {
                case "/.well-known/openid-configuration":
                    await WriteAsync(context, 200, $$"""
                        {"issuer":"{{authority}}/","authorization_endpoint":"{{authority}}/connect/authorize","token_endpoint":"{{authority}}/connect/token","jwks_uri":"{{authority}}/.well-known/jwks","response_types_supported":["code"],"subject_types_supported":["public"],"id_token_signing_alg_values_supported":["RS256"]}
                        """);
                    break;
                case "/.well-known/jwks":
                    await WriteAsync(context, 200, """{"keys":[]}""");
                    break;
                case "/connect/token":
                    using (var reader = new StreamReader(request.InputStream))
                    {
                        var form = (await reader.ReadToEndAsync()).Split('&')
                            .Select(p => p.Split('=', 2))
                            .ToDictionary(p => WebUtility.UrlDecode(p[0]), p => WebUtility.UrlDecode(p.Length > 1 ? p[1] : string.Empty));
                        var presented = form.GetValueOrDefault("refresh_token") ?? string.Empty;

                        // Redeemed as it arrives: a client that stops waiting after this has lost it.
                        if (!_used.TryUpdate(presented, true, false))
                        {
                            await WriteAsync(context, 400, """{"error":"invalid_grant","error_description":"The specified refresh token has already been redeemed."}""");
                            break;
                        }

                        var next = $"refresh-{Interlocked.Increment(ref _issued)}";
                        _used[next] = false;
                        Issued = next;
                        await Task.Delay(Delay);
                        await WriteAsync(context, 200, $$"""{"access_token":"access-{{_issued}}","refresh_token":"{{next}}","token_type":"Bearer","expires_in":3600}""");
                    }

                    break;
                default:
                    await WriteAsync(context, 404, "{}");
                    break;
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException)
        {
            // The client hung up, as one that gave up waiting does.
        }
    }

    private static async Task WriteAsync(HttpListenerContext context, int status, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = body.Length;
        await context.Response.OutputStream.WriteAsync(body);
        context.Response.Close();
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
