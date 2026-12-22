using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Auth;

/// <summary>Thrown before anything is sent to a registry whose certificate is not the one a person vouched for (ADR 0007).</summary>
/// <remarks>
/// Every command stops with the message, as for any registry protostar will not use, and hooks do nothing, quietly. With
/// <c>--json</c>, the error code is <c>certificate_refused</c>.
/// </remarks>
internal sealed class RegistryCertificateException : RegistryRefusedException
{
    public RegistryCertificateException(string message, Uri registry) : base(message, registry)
    {
    }

    /// <inheritdoc />
    public override string Code => SessionsJson.CertificateRefused;

    /// <summary>The registry sent another key than the one remembered for it.</summary>
    public static RegistryCertificateException OtherKey(Uri registry, string sent, string remembered)
    {
        var origin = TrustedKeys.Origin(registry);
        return new RegistryCertificateException(
            $"The key of {origin} is not the one this machine trusts, so nothing was sent to it. Something else may be answering in its place, " +
            $"or its certificate was made again with a new key. It sent {sent}, and this machine trusts {remembered}. If you made a new certificate, " +
            $"get the new fingerprint from the server itself, then accept it with `protostar setup --registry {origin} --trust-certificate FINGERPRINT`.", registry);
    }

    /// <summary>The certificate has something wrong with it that no one can vouch for.</summary>
    /// <param name="registry">The registry.</param>
    /// <param name="fault">A <see cref="CertificateReading.Fault"/>.</param>
    public static RegistryCertificateException Faulty(Uri registry, string fault) =>
        new($"Nothing was sent to {TrustedKeys.Origin(registry)}, because its certificate {fault}. Trusting its key does not change that: the server needs another certificate.", registry);
}
