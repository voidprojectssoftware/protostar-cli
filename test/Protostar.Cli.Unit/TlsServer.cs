using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Protostar.Cli.Unit;

/// <summary>A real TLS server on a loopback port, with a certificate the test makes, that records what it was sent after the handshake.</summary>
internal sealed class TlsServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<string> _requests = new();
    private readonly ConcurrentQueue<Task> _connections = new();

    public TlsServer(X509Certificate2 certificate, string status = "200 OK", string? location = null)
    {
        Certificate = certificate;
        _listener.Start();
        _ = AcceptAsync(status, location);
    }

    /// <summary>The certificate it shows; a test may put another in its place, as a server restarted with a new one does.</summary>
    public X509Certificate2 Certificate { get; set; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public Uri ByAddress => new($"https://127.0.0.1:{Port}");

    public Uri ByName => new($"https://localhost:{Port}");

    /// <summary>Everything clients sent inside TLS, once every connection so far has ended.</summary>
    public async Task<IReadOnlyList<string>> ReceivedAsync()
    {
        await Task.WhenAll(_connections).WaitAsync(TimeSpan.FromSeconds(20));
        return [.. _requests];
    }

    /// <summary>How many connections were made, whatever came of them.</summary>
    public int Connections => _connections.Count;

    /// <summary>A certificate for <paramref name="names"/>, signed by itself, or by <paramref name="issuer"/>.</summary>
    public static X509Certificate2 Make(
        AsymmetricAlgorithm key, string[]? names = null, DateTimeOffset? from = null, DateTimeOffset? to = null, string usage = "1.3.6.1.5.5.7.3.1", X509Certificate2? issuer = null)
    {
        var subject = issuer is null ? "CN=protostar test" : "CN=protostar test, OU=signed";
        var request = key is ECDsa ec
            ? new CertificateRequest(subject, ec, HashAlgorithmName.SHA256)
            : new CertificateRequest(subject, (RSA)key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var alternatives = new SubjectAlternativeNameBuilder();
        foreach (var name in names ?? ["127.0.0.1", "localhost"])
        {
            if (IPAddress.TryParse(name, out var address))
                alternatives.AddIpAddress(address);
            else
                alternatives.AddDnsName(name);
        }
        request.CertificateExtensions.Add(alternatives.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(usage)], false));

        var (start, end) = (from ?? DateTimeOffset.UtcNow.AddDays(-1), to ?? DateTimeOffset.UtcNow.AddDays(30));
        X509Certificate2 made;
        if (issuer is null)
        {
            made = request.CreateSelfSigned(start, end);
        }
        else
        {
            using var signed = request.Create(issuer.SubjectName, X509SignatureGenerator.CreateForECDsa(issuer.GetECDsaPrivateKey()!), start, end, [1, 2, 3, 4]);
            made = signed.CopyWithPrivateKey((ECDsa)key);
        }

        // Windows serves TLS only with a key it has imported.
        using (made)
            return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    private async Task AcceptAsync(string status, string? location)
    {
        try
        {
            while (true)
                _connections.Enqueue(ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token), status, location));
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client, string status, string? location)
    {
        using var _ = client;
        try
        {
            await using var tls = new SslStream(client.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Certificate }, _stop.Token);
            var buffer = new byte[16 * 1024];
            var got = new StringBuilder();
            while (await tls.ReadAsync(buffer, _stop.Token) is > 0 and var read)
            {
                got.Append(Encoding.Latin1.GetString(buffer, 0, read));
                if (!got.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                    continue;
                _requests.Enqueue(got.ToString());
                var redirect = location is null ? "" : $"Location: {location}\r\n";
                await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{redirect}Content-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{{}}"), _stop.Token);
                return;
            }
            if (got.Length > 0)
                _requests.Enqueue(got.ToString());
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException or SocketException)
        {
            // The client hung up in the handshake, as it does on a certificate it refuses.
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
    }
}
