using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Protostar.Cli.Auth;

/// <summary>What is wrong with a registry's certificate, if anything.</summary>
internal enum CertificateStanding
{
    /// <summary>This machine trusts it already, as it trusts any website's.</summary>
    Trusted,

    /// <summary>The only thing wrong is that no authority this machine trusts signed it. A person may vouch for its key.</summary>
    OnlyUntrusted,

    /// <summary>Anything else: another name, expired, a broken signature, or something not recognised. Never accepted.</summary>
    Faulty,
}

/// <summary>A registry's certificate, as judged from what the platform's own validation said about it.</summary>
/// <param name="Standing">Whether it is trusted, could be vouched for, or is refused whatever anyone says.</param>
/// <param name="Key">The <see cref="KeyFingerprint"/> of its key; <c>null</c> only when it is <see cref="CertificateStanding.Faulty"/>.</param>
/// <param name="Fault">What is wrong with one that is <see cref="CertificateStanding.Faulty"/>, as a clause after "its certificate"; otherwise <c>null</c>.</param>
/// <remarks>
/// The one place a certificate that the platform refused can be found acceptable, so it lists what it lets through and refuses the
/// rest (ADR 0007): <see cref="SslPolicyErrors.RemoteCertificateChainErrors"/> alone, with no chain status but
/// <see cref="X509ChainStatusFlags.UntrustedRoot"/> and <see cref="X509ChainStatusFlags.PartialChain"/>. The dates and the name are
/// then checked again here, because platforms differ in what else they report about a chain they could not finish.
/// </remarks>
internal sealed record CertificateReading(CertificateStanding Standing, string? Key, string? Fault)
{
    // A self-signed certificate is its own untrusted root; one signed by an authority the server did not send is a partial chain.
    private const X509ChainStatusFlags NoTrustedAuthority = X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain;

    /// <summary>Judges what the platform handed a certificate validation callback.</summary>
    /// <param name="host">The host the registry's URL names, without brackets for an IPv6 address.</param>
    /// <param name="certificate">The certificate the server sent.</param>
    /// <param name="chain">The chain the platform built for it.</param>
    /// <param name="errors">What the platform found wrong.</param>
    /// <param name="now">The time to check its dates against.</param>
    public static CertificateReading Of(string host, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors, DateTimeOffset now)
    {
        if (certificate is not X509Certificate2 sent)
            return Faulty(null, "is missing: it sent none");

        string key;
        bool named;
        try
        {
            key = KeyFingerprint.Of(sent);
            named = !errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) && (errors == SslPolicyErrors.None || sent.MatchesHostname(host));
        }
        catch (CryptographicException)
        {
            return Faulty(null, "cannot be read");
        }

        if (errors == SslPolicyErrors.None)
            return new CertificateReading(CertificateStanding.Trusted, key, null);
        if (!named)
            return Faulty(key, $"is for another name than {host}");
        if (now > sent.NotAfter)
            return Faulty(key, $"expired on {sent.NotAfter:yyyy-MM-dd}");
        if (now < sent.NotBefore)
            return Faulty(key, $"is not valid until {sent.NotBefore:yyyy-MM-dd}");
        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || chain is null)
            return Faulty(key, $"was refused ({errors})");

        var found = chain.ChainStatus.Concat(chain.ChainElements.SelectMany(e => e.ChainElementStatus))
            .Aggregate(X509ChainStatusFlags.NoError, (all, status) => all | status.Status);
        return found == X509ChainStatusFlags.NoError || (found & ~NoTrustedAuthority) != X509ChainStatusFlags.NoError
            ? Faulty(key, $"was refused ({(found == X509ChainStatusFlags.NoError ? errors : found & ~NoTrustedAuthority)})")
            : new CertificateReading(CertificateStanding.OnlyUntrusted, key, null);
    }

    private static CertificateReading Faulty(string? key, string fault) => new(CertificateStanding.Faulty, key, fault);
}
