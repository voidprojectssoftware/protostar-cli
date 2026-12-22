using Protostar.Cli.Registry;

namespace Protostar.Cli.Auth;

/// <summary>Settles, before a sign-in, whether a registry's certificate can be used (ADR 0007).</summary>
internal interface IRegistryTrust
{
    /// <summary>Reads the certificate of <paramref name="registry"/> and, when only a trusted authority is missing, has a person or <paramref name="expected"/> vouch for its key.</summary>
    /// <param name="registry">The registry about to be signed in to.</param>
    /// <param name="expected">The <see cref="KeyFingerprint"/> given with <c>--trust-certificate</c>: the key must be this one, and is then remembered.</param>
    /// <param name="ask">Shows the fingerprint and asks whether to trust it; <c>null</c> when nobody can be asked.</param>
    /// <param name="whyNotAsked">Why <paramref name="ask"/> is <c>null</c>, as a clause such as "--json asks nothing".</param>
    /// <param name="cancellationToken">Cancels the connection.</param>
    /// <returns>The key newly remembered, or <c>null</c> when nothing was. A registry that did not answer is left for the sign-in to report.</returns>
    /// <exception cref="RegistryCertificateException">The certificate is refused. No request was sent.</exception>
    Task<string?> SettleAsync(Uri registry, string? expected, Func<string, bool>? ask, string whyNotAsked, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="IRegistryTrust"/>.</summary>
internal sealed class RegistryTrust : IRegistryTrust
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time;

    public RegistryTrust(TimeProvider time) => _time = time;

    /// <inheritdoc />
    public async Task<string?> SettleAsync(Uri registry, string? expected, Func<string, bool>? ask, string whyNotAsked, CancellationToken cancellationToken)
    {
        var origin = TrustedKeys.Origin(registry);
        if (registry.Scheme != Uri.UriSchemeHttps)
        {
            return expected is null
                ? null
                : throw new RegistryCertificateException($"--trust-certificate is for an https:// registry, and {origin} has no certificate. Nothing was sent.", registry);
        }

        var remembered = TrustedKeys.Find(registry)?.Key;
        if (await RegistryConnections.ExamineAsync(registry, Wait, cancellationToken) is not { } reading)
            return null;
        if (reading.Standing == CertificateStanding.Faulty)
            throw RegistryCertificateException.Faulty(registry, reading.Fault!);

        var key = reading.Key!;
        if (expected is not null && expected != key)
        {
            throw new RegistryCertificateException(
                $"The key of {origin} is {key}, not the one given with --trust-certificate. Nothing was sent, and nothing was saved. " +
                "Get the fingerprint from the server itself. If it is the one you gave, something else is answering in its place.", registry);
        }

        if (remembered == key)
            return null;
        if (expected is null)
        {
            // A key that changed is refused, never asked about: a yes given in passing would undo the first one.
            if (remembered is not null)
                throw RegistryCertificateException.OtherKey(registry, key, remembered);
            if (reading.Standing == CertificateStanding.Trusted)
                return null;
            if (ask is null)
            {
                throw new RegistryCertificateException(
                    $"No authority this machine trusts signed the certificate of {origin}, and {whyNotAsked}. Nothing was sent. Its key is {key}. " +
                    "Compare that with the fingerprint the server printed, then run this again with `--trust-certificate FINGERPRINT`.", registry);
            }

            if (!ask(key))
                throw new RegistryCertificateException($"The key of {origin} was not trusted, so nothing was sent and nothing was saved.", registry);
        }

        TrustedKeys.Remember(registry, key, _time.GetUtcNow());
        return key;
    }
}
