using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Protostar.Cli.Auth;

/// <summary>The fingerprint of a certificate's public key: <c>sha256/</c> and the base64 of SHA-256 over its SubjectPublicKeyInfo.</summary>
/// <remarks>
/// Of the key rather than the certificate, so a certificate renewed with the same key keeps its fingerprint. The registry prints
/// the same form for its own certificate, which is what a person compares (ADR 0007).
/// </remarks>
internal static class KeyFingerprint
{
    private const string Prefix = "sha256/";

    /// <summary>The fingerprint of <paramref name="certificate"/>'s key.</summary>
    /// <exception cref="CryptographicException">The certificate's key cannot be read.</exception>
    public static string Of(X509Certificate2 certificate) =>
        Prefix + Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    /// <summary><paramref name="text"/> as a fingerprint in the one form <see cref="Of"/> gives, or <c>null</c> when it is not one.</summary>
    /// <remarks>Decoded and encoded again, so two fingerprints are the same exactly when their text is.</remarks>
    public static string? Parse(string? text)
    {
        var trimmed = text?.Trim();
        if (trimmed is null || !trimmed.StartsWith(Prefix, StringComparison.Ordinal))
            return null;
        var hash = new byte[SHA256.HashSizeInBytes];
        return Convert.TryFromBase64String(trimmed[Prefix.Length..], hash, out var written) && written == hash.Length
            ? Prefix + Convert.ToBase64String(hash)
            : null;
    }
}
