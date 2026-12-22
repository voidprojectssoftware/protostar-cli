using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>What a remembered key lets through and what it does not (ADR 0007), against real TLS servers.</summary>
/// <remarks>Every refusal also asserts that the server was connected to and got nothing inside TLS: no URL, token or body.</remarks>
[Collection("ProtostarConfigDir")]
public sealed class RegistryCertificateTests : IDisposable
{
    private const string Token = "protostar_pat_CANARY";

    private readonly string _dir = Directory.CreateTempSubdirectory("protostar-trust-").FullName;
    private readonly string? _previous = Environment.GetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar);
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public RegistryCertificateTests() => Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _dir);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ProtostarPaths.ConfigDirEnvVar, _previous);
        Directory.Delete(_dir, recursive: true);
        _key.Dispose();
        _otherKey.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_yes_is_enough_for_every_client_by_address_and_by_name(bool byName)
    {
        using var server = new TlsServer(TlsServer.Make(_key));
        var registry = byName ? server.ByName : server.ByAddress;
        string? shown = null;

        var remembered = await Settle(registry, ask: key => { shown = key; return true; });

        Assert.Equal(KeyFingerprint.Of(server.Certificate), shown);
        Assert.Equal(shown, remembered);
        Assert.Empty(await server.ReceivedAsync());
        Assert.Equal(HttpStatusCode.OK, await PostAsync(RegistryConnections.Traced(), registry));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(RegistryConnections.Untraced(), registry));
        Assert.All(await server.ReceivedAsync(), r => Assert.Contains(Token, r));
        // Asked once, and never again.
        Assert.Null(await Settle(registry, ask: _ => throw new InvalidOperationException("asked twice")));
    }

    [Fact]
    public async Task A_certificate_signed_by_a_private_authority_can_be_vouched_for_too()
    {
        using var issuer = TlsServer.Make(_otherKey);
        using var server = new TlsServer(TlsServer.Make(_key, issuer: issuer));

        Assert.NotNull(await Settle(server.ByAddress, ask: _ => true));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(RegistryConnections.Traced(), server.ByAddress));
    }

    [Fact]
    public async Task A_no_remembers_nothing_and_sends_nothing()
    {
        using var server = new TlsServer(TlsServer.Make(_key));

        await Assert.ThrowsAsync<RegistryCertificateException>(() => Settle(server.ByAddress, ask: _ => false));

        Assert.False(File.Exists(TrustedKeys.FilePath()));
        await RefusedAsync<HttpRequestException>(server, server.ByAddress);
    }

    [Fact]
    public async Task With_no_one_to_ask_nothing_is_trusted_and_the_message_has_the_fingerprint()
    {
        using var server = new TlsServer(TlsServer.Make(_key));

        var refused = await Assert.ThrowsAsync<RegistryCertificateException>(() => Settle(server.ByAddress));

        Assert.Equal("certificate_refused", refused.Code);
        Assert.Contains(KeyFingerprint.Of(server.Certificate), refused.Message);
        Assert.Contains("there is no terminal to ask on", refused.Message);
        Assert.Null(TrustedKeys.Find(server.ByAddress));
        Assert.Empty(await server.ReceivedAsync());
    }

    [Fact]
    public async Task The_expected_fingerprint_is_trusted_without_asking_and_another_is_not()
    {
        using var server = new TlsServer(TlsServer.Make(_key));
        using var other = TlsServer.Make(_otherKey);

        await Assert.ThrowsAsync<RegistryCertificateException>(() => Settle(server.ByAddress, expected: KeyFingerprint.Of(other), ask: _ => true));
        Assert.Null(TrustedKeys.Find(server.ByAddress));

        Assert.NotNull(await Settle(server.ByAddress, expected: KeyFingerprint.Of(server.Certificate)));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(RegistryConnections.Traced(), server.ByAddress));
    }

    [Fact]
    public async Task A_certificate_renewed_with_the_same_key_is_accepted_without_asking()
    {
        using var server = new TlsServer(TlsServer.Make(_key));
        await Settle(server.ByAddress, ask: _ => true);

        server.Certificate = TlsServer.Make(_key, to: DateTimeOffset.UtcNow.AddDays(400));

        Assert.Null(await Settle(server.ByAddress, ask: _ => throw new InvalidOperationException("asked again")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(RegistryConnections.Traced(), server.ByAddress));
    }

    [Fact]
    public async Task A_key_that_changed_is_refused_never_asked_about_and_accepted_only_on_purpose()
    {
        using var server = new TlsServer(TlsServer.Make(_key));
        await Settle(server.ByAddress, ask: _ => true);
        var first = KeyFingerprint.Of(server.Certificate);
        server.Certificate = TlsServer.Make(_otherKey);
        var second = KeyFingerprint.Of(server.Certificate);

        var refused = await RefusedAsync<RegistryCertificateException>(server, server.ByAddress);
        Assert.Contains(first, refused.Message);
        Assert.Contains(second, refused.Message);
        Assert.Contains("--trust-certificate", refused.Message);
        await Assert.ThrowsAsync<RegistryCertificateException>(() => Settle(server.ByAddress, ask: _ => throw new InvalidOperationException("asked")));
        Assert.Equal(first, TrustedKeys.Find(server.ByAddress)!.Key);

        Assert.Equal(second, await Settle(server.ByAddress, expected: second));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(RegistryConnections.Traced(), server.ByAddress));
    }

    public static TheoryData<string> Faults => ["name", "expired", "early", "usage"];

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task Any_other_fault_is_refused_for_a_remembered_key_and_cannot_be_vouched_for(string fault)
    {
        var now = DateTimeOffset.UtcNow;
        using var server = new TlsServer(fault switch
        {
            "name" => TlsServer.Make(_key, names: ["registry.example", "10.9.8.7"]),
            "expired" => TlsServer.Make(_key, from: now.AddDays(-30), to: now.AddHours(-1)),
            "early" => TlsServer.Make(_key, from: now.AddDays(1), to: now.AddDays(30)),
            _ => TlsServer.Make(_key, usage: "1.3.6.1.5.5.7.3.2"),
        });
        var key = KeyFingerprint.Of(server.Certificate);

        foreach (var registry in new[] { server.ByAddress, server.ByName })
        {
            await Assert.ThrowsAsync<RegistryCertificateException>(() => Settle(registry, expected: key, ask: _ => true));
            Assert.Null(TrustedKeys.Find(registry));

            TrustedKeys.Remember(registry, key, now);
            await RefusedAsync<RegistryCertificateException>(server, registry);
        }
    }

    // A platform that says only that no trusted authority signed the certificate, whatever else is wrong with it. OpenSSL reports the
    // name and the dates too, so against a real server on Linux it refuses before the checks of our own that this holds.
    [Theory]
    [InlineData("good", false, null)]
    [InlineData("good", true, null)]
    [InlineData("expired", false, "expired on")]
    [InlineData("expired", true, "expired on")]
    [InlineData("early", false, "is not valid until")]
    [InlineData("early", true, "is not valid until")]
    [InlineData("name", false, "is for another name")]
    [InlineData("name", true, "is for another name")]
    public void The_name_and_the_dates_are_checked_even_when_the_platform_reports_only_the_missing_authority(string certificate, bool signedByAnother, string? fault)
    {
        var now = DateTimeOffset.UtcNow;
        var (from, to) = certificate switch
        {
            "expired" => (now.AddDays(-30), now.AddHours(-1)),
            "early" => (now.AddDays(1), now.AddDays(30)),
            _ => (now.AddDays(-1), now.AddDays(30)),
        };
        using var issuer = signedByAnother ? TlsServer.Make(_otherKey) : null;
        using var sent = TlsServer.Make(_key, certificate == "name" ? ["registry.example", "10.9.8.7"] : null, from, to, issuer: issuer);
        using var chain = new X509Chain();
        // Built as of a day it was valid, so its dates are not among what the chain reports.
        chain.ChainPolicy.VerificationTime = from.AddMinutes(30).LocalDateTime;
        chain.ChainPolicy.VerificationTimeIgnored = false;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        Assert.False(chain.Build(sent));
        Assert.All(chain.ChainStatus, s => Assert.True(s.Status is X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.PartialChain, $"{s.Status}"));

        foreach (var host in new[] { "127.0.0.1", "localhost" })
        {
            var reading = CertificateReading.Of(host, sent, chain, SslPolicyErrors.RemoteCertificateChainErrors, now);

            Assert.Equal(fault is null ? CertificateStanding.OnlyUntrusted : CertificateStanding.Faulty, reading.Standing);
            if (fault is null)
                Assert.Null(reading.Fault);
            else
                Assert.StartsWith(fault, reading.Fault);
        }
    }

    [Fact]
    public async Task A_key_is_for_one_origin_not_another_port_or_name_of_the_same_server()
    {
        using var server = new TlsServer(TlsServer.Make(_key));
        using var elsewhere = new TlsServer(TlsServer.Make(_key));
        await Settle(server.ByAddress, ask: _ => true);

        await RefusedAsync<HttpRequestException>(elsewhere, elsewhere.ByAddress);
        await RefusedAsync<HttpRequestException>(server, server.ByName);
    }

    [Fact]
    public async Task A_redirect_from_a_remembered_registry_is_never_followed()
    {
        using var elsewhere = new TlsServer(TlsServer.Make(_key));
        using var server = new TlsServer(TlsServer.Make(_key), "307 Temporary Redirect", $"{elsewhere.ByAddress}v1/skills");
        await Settle(server.ByAddress, ask: _ => true);
        await Settle(elsewhere.ByAddress, ask: _ => true);
        var before = elsewhere.Connections;

        Assert.Equal(HttpStatusCode.TemporaryRedirect, await PostAsync(RegistryConnections.Traced(), server.ByAddress));

        Assert.Equal(before, elsewhere.Connections);
    }

    [Fact]
    public async Task The_connections_GitHub_and_telemetry_use_never_accept_a_remembered_key()
    {
        using var server = new TlsServer(TlsServer.Make(_key));
        await Settle(server.ByAddress, ask: _ => true);

        await Assert.ThrowsAsync<HttpRequestException>(() => PostAsync(UntracedHttp.Handler(), server.ByAddress));
        using var telemetry = new OtlpConnections(TimeSpan.FromSeconds(20));
        using var exporter = telemetry.Client();
        await Assert.ThrowsAsync<HttpRequestException>(() => exporter.PostAsync(server.ByAddress, new StringContent("span")));

        Assert.Empty(await server.ReceivedAsync());
    }

    [Fact]
    public async Task A_forgotten_key_stops_counting_at_once_in_a_client_that_used_it()
    {
        using var server = new TlsServer(TlsServer.Make(_key));
        await Settle(server.ByAddress, ask: _ => true);
        using var http = new HttpClient(RegistryConnections.Traced());
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(server.ByAddress)).StatusCode);

        Assert.NotNull(TrustedKeys.Forget(server.ByAddress));

        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(server.ByAddress));
        Assert.Null(TrustedKeys.Forget(server.ByAddress));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("""{"https://127.0.0.1":{"key":"sha256/short","trustedAt":"2026-12-21T00:00:00Z"}}""")]
    public async Task A_file_that_cannot_be_read_stops_the_request_and_is_never_written_over(string text)
    {
        using var server = new TlsServer(TlsServer.Make(_key));
        await File.WriteAllTextAsync(TrustedKeys.FilePath(), text);

        await Assert.ThrowsAsync<RegistryCertificateException>(() => PostAsync(RegistryConnections.Traced(), server.ByAddress));
        await Assert.ThrowsAsync<RegistryCertificateException>(() => Settle(server.ByAddress, ask: _ => true));

        Assert.Equal(text, await File.ReadAllTextAsync(TrustedKeys.FilePath()));
        Assert.Equal(0, server.Connections);
    }

    [Fact]
    public async Task A_registry_that_does_not_answer_is_left_for_the_sign_in_to_report() =>
        Assert.Null(await Settle(new Uri("https://127.0.0.1:1"), ask: _ => throw new InvalidOperationException("asked")));

    [Fact]
    public async Task Plain_http_has_no_certificate_to_trust()
    {
        Assert.Null(await Settle(new Uri("http://127.0.0.1:1"), ask: _ => throw new InvalidOperationException("asked")));
        await Assert.ThrowsAsync<RegistryCertificateException>(() => Settle(new Uri("http://127.0.0.1:1"), expected: $"sha256/{new string('A', 43)}="));
    }

    [Theory]
    [InlineData("https://Registry.LAN:443/path?q", "https://registry.lan")]
    [InlineData("https://user:secret@registry.lan:7443", "https://registry.lan:7443")]
    [InlineData("https://[fe80::1]:7443/", "https://[fe80::1]:7443")]
    public void An_origin_is_scheme_host_and_port(string url, string origin) => Assert.Equal(origin, TrustedKeys.Origin(new Uri(url)));

    // openssl x509 -in file.crt -pubkey -noout | openssl pkey -pubin -outform der | openssl dgst -sha256 -binary | base64
    [Theory]
    [InlineData(EcCertificate, "sha256/5Wv+0xXwH6tpA8A7A0oL/44JNhULFlTIT20p1dbrjec=")]
    [InlineData(RsaCertificate, "sha256/3BGpLFAk11QD82YBvwLCaRSCCzgnc2fxyxeL9Dih2Gc=")]
    public void The_fingerprint_is_the_one_openssl_gives(string pem, string expected)
    {
        using var certificate = X509Certificate2.CreateFromPem(pem);
        Assert.Equal(expected, KeyFingerprint.Of(certificate));
        Assert.Equal(expected, KeyFingerprint.Parse($" {expected}\n"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sha256/")]
    [InlineData("sha256/AAAA")]
    [InlineData("SHA256/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("sha1/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("sha256/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void Anything_else_is_no_fingerprint(string? text) => Assert.Null(KeyFingerprint.Parse(text));

    private static Task<string?> Settle(Uri registry, string? expected = null, Func<string, bool>? ask = null) =>
        new RegistryTrust(TimeProvider.System).SettleAsync(registry, expected, ask, "there is no terminal to ask on", CancellationToken.None);

    private static async Task<HttpStatusCode> PostAsync(HttpMessageHandler connections, Uri registry)
    {
        using var http = new HttpClient(connections);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(registry, "/v1/skills")) { Content = new StringContent("BODYCANARY") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }

    // Both kinds of client are refused after connecting, and what the server had read inside TLS does not grow.
    private static async Task<T> RefusedAsync<T>(TlsServer server, Uri registry) where T : Exception
    {
        var (connections, received) = (server.Connections, (await server.ReceivedAsync()).Count);
        await Assert.ThrowsAsync<T>(() => PostAsync(RegistryConnections.Untraced(), registry));
        var refused = await Assert.ThrowsAsync<T>(() => PostAsync(RegistryConnections.Traced(), registry));
        Assert.True(server.Connections > connections);
        Assert.Equal(received, (await server.ReceivedAsync()).Count);
        return refused;
    }

    private const string EcCertificate = """
        -----BEGIN CERTIFICATE-----
        MIIBezCCASGgAwIBAgIUH084It4mVs1xXvL63/9sBbJ8U2cwCgYIKoZIzj0EAwIw
        EjEQMA4GA1UEAwwHZml4dHVyZTAgFw0yNjEyMjIwMzU5NTdaGA8yMTI2MTEyODAz
        NTk1N1owEjEQMA4GA1UEAwwHZml4dHVyZTBZMBMGByqGSM49AgEGCCqGSM49AwEH
        A0IABORWc7dP4izH79cg1emp11rD0NjYFABh09gzDKsy65IoX7wyhW8ZRsLYafBI
        xgUcu1cthlh4Ii691InuZumRLa2jUzBRMB0GA1UdDgQWBBTVSgid7HgArXgdSgtI
        lR50NzNzHzAfBgNVHSMEGDAWgBTVSgid7HgArXgdSgtIlR50NzNzHzAPBgNVHRMB
        Af8EBTADAQH/MAoGCCqGSM49BAMCA0gAMEUCICx5Hc9z+1qK4+DrPBStbslkK41G
        +MPJDGvaC+ZqcX7EAiEA1R3N0+OOPYZoQFtxti9kQIw+BNhnK2okGvajgUye4fw=
        -----END CERTIFICATE-----
        """;

    private const string RsaCertificate = """
        -----BEGIN CERTIFICATE-----
        MIIDBzCCAe+gAwIBAgIUINybwBQhMhS7EF9B4lfKwQrF1tYwDQYJKoZIhvcNAQEL
        BQAwEjEQMA4GA1UEAwwHZml4dHVyZTAgFw0yNjEyMjIwMzU5NTdaGA8yMTI2MTEy
        ODAzNTk1N1owEjEQMA4GA1UEAwwHZml4dHVyZTCCASIwDQYJKoZIhvcNAQEBBQAD
        ggEPADCCAQoCggEBALi/me9Fcig6SFUxZEhbbtBHF7fFCYcd5RmRlwoxS6pd5FTB
        nzK8+N3brFayPvgVmbS8DraxBaXGvzgIg9tn/DPY0rHYHiK5yaaFmLecubdQQfDp
        EHeFBuPjWeNrFVVF/6ME8UHPMHJYt+fCCE9CXxC6oZm96fgd8+tRzm5l97MS1FPc
        Mhk5OlxpL56DLJG+OY45rO6PwCsgSPKCrdOzmysStY+haxGMfHHqqz3+OsZmqkMs
        R67wWW/8o3iAzTdNJRR8GE86EblkF9+dulwzQgJfMTMXn5SydhFMBomxN2GCrQqY
        cxLbrkhBx6p8Rgz8rh+f0n5j2Y/H0MX58WLV9I0CAwEAAaNTMFEwHQYDVR0OBBYE
        FCUeah2RbrdegKKrKZtQ7Vx00VGBMB8GA1UdIwQYMBaAFCUeah2RbrdegKKrKZtQ
        7Vx00VGBMA8GA1UdEwEB/wQFMAMBAf8wDQYJKoZIhvcNAQELBQADggEBAKljnqrH
        /j6BdVV7Xk3OU+kQ78o50aLEsc84sfzq1wwc23pDgYutrBRbWNwvu1KuG8fENQaB
        xc1N+KsOVtXby+68xeR8KEjlAyQoG0TWyp/RfdboOTxQUMRQN4t136APKO3omFwO
        rIL02pQ4RjZ4aptZz94XxiobKEkZpXE3+0wiW3Lyhz3uAxCAKLnUfMwtmL3O2LO4
        ebXBKYf0kpkI2uGSq3h5hczS9q1spLNy5p5zNZQEp0wbOFakFuTaG2ZGWr+1KOAZ
        48SQpqwoRiGEe5h9YFV8tTwY/YKFr/C+QB19nm1W9++UHlEPcuvp6ZX84nG1cxwr
        4tDPEFQeWg6YKxQ=
        -----END CERTIFICATE-----
        """;
}
