using System.Text.Json;
using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Auth;

/// <summary>The keys a person vouched for, one per registry, in <c>trusted-keys.json</c> in protostar's folder (ADR 0007).</summary>
/// <remarks>
/// <para>
/// Each is kept for one origin (scheme, host and port), so it is never used for another host, or another port of the same one. The
/// file is read for every request rather than kept, so what is forgotten stops counting at once, also in a running
/// <c>protostar mcp</c>. Most machines have no such file.
/// </para>
/// <para>
/// A file that is there and cannot be read stops every request to an <c>https</c> registry rather than counting as empty: it may
/// hold a key that this registry's certificate no longer matches.
/// </para>
/// </remarks>
internal static class TrustedKeys
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The file. It need not exist.</summary>
    /// <exception cref="NoConfigDirException">There is no folder to keep it in.</exception>
    public static string FilePath() => Path.Combine(ProtostarPaths.ConfigDir(), "trusted-keys.json");

    /// <summary>What a key is kept for: scheme, host and port, without the user or path a URL may also have.</summary>
    public static string Origin(Uri registry) => registry.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);

    /// <summary>The key remembered for <paramref name="registry"/>, or <c>null</c> when there is none.</summary>
    /// <exception cref="RegistryCertificateException">The file is there but cannot be read.</exception>
    public static TrustedKey? Find(Uri registry)
    {
        try
        {
            return Read(registry).GetValueOrDefault(Origin(registry));
        }
        catch (NoConfigDirException)
        {
            // Nowhere to keep one, so none is kept; the certificate is then judged as any website's.
            return null;
        }
    }

    /// <summary>Remembers <paramref name="key"/> for <paramref name="registry"/>, in place of any other.</summary>
    /// <exception cref="RegistryCertificateException">The file cannot be read or written.</exception>
    public static void Remember(Uri registry, string key, DateTimeOffset now)
    {
        var keys = Read(registry);
        keys[Origin(registry)] = new TrustedKey(key, now);
        Write(registry, keys);
    }

    /// <summary>Forgets the key remembered for <paramref name="registry"/> and returns it; <c>null</c> when there was none.</summary>
    /// <exception cref="RegistryCertificateException">The file cannot be read or written.</exception>
    public static TrustedKey? Forget(Uri registry)
    {
        var keys = Read(registry);
        if (keys.Remove(Origin(registry), out var forgotten))
            Write(registry, keys);
        return forgotten;
    }

    private static Dictionary<string, TrustedKey> Read(Uri registry)
    {
        var path = FilePath();
        if (!File.Exists(path))
            return [];
        try
        {
            var json = string.Empty;
            FileRetry.Run(path, () => json = CredentialFile.ReadText(path));
            var keys = JsonSerializer.Deserialize<Dictionary<string, TrustedKey>>(json, Json) ?? throw new JsonException("The file holds null.");
            return keys.Values.All(k => k is not null && KeyFingerprint.Parse(k.Key) == k.Key) ? keys : throw new JsonException("The file holds something that is not a fingerprint.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new RegistryCertificateException(
                $"The keys trusted on this machine, in {path}, could not be read, so nothing was sent to {Origin(registry)}. {ex.Message} " +
                "Check that you can read the file, or delete it and run `protostar setup` again.", registry);
        }
    }

    private static void Write(Uri registry, Dictionary<string, TrustedKey> keys)
    {
        var path = FilePath();
        try
        {
            var folder = ProtostarPaths.ConfigDir();
            Directory.CreateDirectory(folder);
            OwnerOnly.Restrict(folder, isDirectory: true);
            var temp = $"{path}.tmp-{Guid.NewGuid():N}";
            File.WriteAllText(temp, JsonSerializer.Serialize(keys, Json));
            // Not a secret, but whoever can change it can choose which server gets this machine's sessions.
            OwnerOnly.Restrict(temp, isDirectory: false);
            FileRetry.Replace(temp, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RegistryCertificateException($"Could not write {path}, where the keys trusted on this machine are kept, so nothing was changed. {ex.Message}", registry);
        }
    }
}

/// <summary>A key a person vouched for.</summary>
/// <param name="Key">Its <see cref="KeyFingerprint"/>.</param>
/// <param name="TrustedAt">When they did.</param>
internal sealed record TrustedKey(string Key, DateTimeOffset TrustedAt);
