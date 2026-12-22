using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Authentication;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Registry;

/// <summary>The connections every request to a registry is sent over, and the only ones that may use a remembered key (ADR 0007).</summary>
/// <remarks>
/// <para>
/// A request to an origin with no key in <see cref="TrustedKeys"/> goes over ordinary connections, which validate certificates as
/// the platform does and have no callback. One to an origin that has a key goes over connections made for that origin and key
/// alone. They must send that key, also when the certificate is one the machine trusts, and nothing else may be wrong with it.
/// </para>
/// <para>
/// The check runs inside the TLS handshake, so a refusal comes before any part of a request is sent: no URL, token or body.
/// Those connections follow no redirect, so what a remembered registry answers never leads anywhere else.
/// </para>
/// <para>
/// GitHub, telemetry and anything else that is not the registry use <see cref="UntracedHttp"/> alone and never come here;
/// <c>CertificateArchitectureTests</c> holds every <see cref="HttpClient"/> to one or the other.
/// </para>
/// </remarks>
internal sealed class RegistryConnections : HttpMessageHandler
{
    private readonly Func<SocketsHttpHandler> _connections;
    private readonly HttpMessageInvoker _ordinary;
    private readonly ConcurrentDictionary<(string Origin, string Key), Lazy<HttpMessageInvoker>> _pinned = new();

    private RegistryConnections(Func<SocketsHttpHandler> connections)
    {
        _connections = connections;
        _ordinary = new HttpMessageInvoker(connections());
    }

    /// <summary>For <see cref="RegistryApi"/>, whose requests carry the trace context (ADR 0006).</summary>
    public static HttpMessageHandler Traced() => new RegistryConnections(() => new SocketsHttpHandler());

    /// <summary>For sign-in and the first look at a registry, which are left out of traces (ADR 0006).</summary>
    public static HttpMessageHandler Untraced() => UntracedHttp.HandlerOwning(new RegistryConnections(UntracedHttp.Connections));

    /// <summary>Connects to <paramref name="registry"/> to read its certificate, and hangs up without sending a request.</summary>
    /// <returns>What the certificate is, or <c>null</c> when none was seen: the registry did not answer, or does not speak TLS.</returns>
    public static async Task<CertificateReading?> ExamineAsync(Uri registry, TimeSpan wait, CancellationToken cancellationToken)
    {
        // Every reading ends the handshake, a good one too: this connection is for looking.
        var connections = UntracedHttp.Connections();
        connections.SslOptions.RemoteCertificateValidationCallback = Judge(registry, reading => throw new Examined(reading));
        using var http = new HttpMessageInvoker(UntracedHttp.HandlerOwning(connections));
        using var request = new HttpRequestMessage(HttpMethod.Head, registry);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(wait);
        try
        {
            using var response = await http.SendAsync(request, limit.Token);
            return null;
        }
        catch (HttpRequestException ex)
        {
            return Inner<Examined>(ex)?.Reading;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return For(request.RequestUri!).Send(request, cancellationToken);
        }
        catch (HttpRequestException ex) when (Refusal(ex, request.RequestUri!) is { } refused)
        {
            throw refused;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await For(request.RequestUri!).SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex) when (Refusal(ex, request.RequestUri!) is { } refused)
        {
            throw refused;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ordinary.Dispose();
            foreach (var pinned in _pinned.Values)
                pinned.Value.Dispose();
        }
        base.Dispose(disposing);
    }

    private HttpMessageInvoker For(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || TrustedKeys.Find(uri) is not { } trusted)
            return _ordinary;
        return _pinned.GetOrAdd((TrustedKeys.Origin(uri), trusted.Key), _ => new Lazy<HttpMessageInvoker>(() => Pinned(uri, trusted.Key))).Value;
    }

    // Connections to one origin that go on only when it sends this key and nothing but the missing authority is wrong.
    private HttpMessageInvoker Pinned(Uri registry, string key)
    {
        var connections = _connections();
        connections.AllowAutoRedirect = false;
        connections.SslOptions.RemoteCertificateValidationCallback = Judge(registry, reading =>
            reading.Standing == CertificateStanding.Faulty ? throw RegistryCertificateException.Faulty(registry, reading.Fault!)
            : reading.Key != key ? throw RegistryCertificateException.OtherKey(registry, reading.Key!, key)
            : true);
        return new HttpMessageInvoker(connections);
    }

    // The callback for connections to one registry. An https proxy on the way shows a certificate of its own through the same
    // callback, and has to be trusted as any website is.
    private static RemoteCertificateValidationCallback Judge(Uri registry, Func<CertificateReading, bool> decide) => (sender, certificate, chain, errors) =>
        sender is SslStream stream && string.Equals(stream.TargetHostName.TrimEnd('.'), registry.IdnHost.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)
            ? decide(CertificateReading.Of(registry.IdnHost, certificate, chain, errors, DateTimeOffset.Now))
            : errors == SslPolicyErrors.None;

    // The refusal the callback threw, from inside what HttpClient made of it. An ordinary connection that failed in TLS stays the
    // failure it was, and is noted so the command can say what to try.
    private static RegistryCertificateException? Refusal(HttpRequestException error, Uri registry)
    {
        if (Inner<RegistryCertificateException>(error) is { } refused)
            return refused;
        if (Inner<AuthenticationException>(error) is not null)
            RegistryEndpoint.NoteUntrusted(registry);
        return null;
    }

    private static T? Inner<T>(Exception? error) where T : Exception
    {
        for (; error is not null; error = error.InnerException)
            if (error is T found)
                return found;
        return null;
    }

    private sealed class Examined(CertificateReading reading) : Exception
    {
        public CertificateReading Reading { get; } = reading;
    }
}
