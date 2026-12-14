using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Sessions;

/// <summary>Remembers, per registry, how much of each transcript has reached it.</summary>
/// <remarks>
/// One small file per transcript, so concurrent hooks for different sessions never contend, plus a lock
/// file per transcript so two processes never upload the same one at once. The ledger is what lets status
/// work offline and lets an unchanged transcript cost no network call.
/// </remarks>
internal interface ISessionLedger
{
    /// <summary>What was last recorded for a transcript, or <c>null</c> if nothing.</summary>
    SessionLedgerEntry? Get(Uri registry, string harness, string key);

    /// <summary>Records progress for a transcript. Never throws.</summary>
    void Save(Uri registry, string harness, string key, SessionLedgerEntry entry);

    /// <summary>Takes the transcript's upload lock, or returns <c>null</c> when another process holds it.</summary>
    IDisposable? TryLock(Uri registry, string harness, string key);

    /// <summary>Marks a session whose background backup failed, so a later hook retries it. Replaces an earlier mark. Never throws.</summary>
    void MarkFailed(Uri registry, FailedBackup backup);

    /// <summary>Every session marked failed for the registry, oldest failure first.</summary>
    IReadOnlyList<FailedBackup> FailedBackups(Uri registry);

    /// <summary>Removes a session's failure mark if it was made before <paramref name="before"/>. Never throws.</summary>
    /// <remarks>
    /// A mark made at or after <paramref name="before"/> records a failure the caller's run did not see (a concurrent
    /// hook push), so it stays.
    /// </remarks>
    void ClearFailed(Uri registry, string harness, string key, DateTimeOffset before);

    /// <summary>Records that a transcript's session ended and the registry has not been told yet. Never throws.</summary>
    /// <remarks>
    /// The <c>SessionEnd</c> push leaves it before it tries the transcript's lock, so when another push holds the lock, that
    /// push finds it once it lets go and tells the registry instead (registry#221).
    /// </remarks>
    void MarkEnded(Uri registry, string harness, string key);

    /// <summary>Whether <see cref="MarkEnded"/> recorded the transcript and nothing has cleared it since.</summary>
    bool IsMarkedEnded(Uri registry, string harness, string key);

    /// <summary>Removes the mark <see cref="MarkEnded"/> left, once the registry was told. Never throws.</summary>
    void ClearEnded(Uri registry, string harness, string key);
}

/// <summary>A session whose last background backup failed.</summary>
/// <param name="Harness">The harness id.</param>
/// <param name="Key">The session transcript's key; its subagents are retried with it.</param>
/// <param name="Path">The session transcript, as the hook named it.</param>
/// <param name="FailedAt">When the backup last failed.</param>
internal sealed record FailedBackup(string Harness, string Key, string Path, DateTimeOffset FailedAt);

/// <summary>What the registry holds of one transcript, as last confirmed.</summary>
/// <param name="Revision">The registry revision.</param>
/// <param name="Length">Bytes the registry has; the next chunk's offset.</param>
/// <param name="TailSha256">Hex SHA-256 of up to the last 4 KiB before <paramref name="Length"/>, to notice a rewritten file.</param>
/// <param name="Registered">Whether the transcript has been registered with the registry.</param>
/// <param name="LastSyncedAt">When the registry last confirmed this position.</param>
/// <param name="LastAttemptAt">When a sync last started for it, for throttling hooks.</param>
/// <param name="Project">Whether its project facts reached the registry; <c>null</c> for entries written before projects existed.</param>
/// <param name="Deleted">
/// Whether its session was deleted from the registry, by <c>sessions delete</c> here or as the registry answered a backup. Such a
/// transcript is never sent again, whatever its file does.
/// </param>
internal sealed record SessionLedgerEntry(
    int Revision, long Length, string? TailSha256, bool Registered, DateTimeOffset? LastSyncedAt, DateTimeOffset? LastAttemptAt,
    ProjectFiling? Project = null, bool Deleted = false);

/// <summary>Whether a registered transcript's project facts reached the registry.</summary>
internal enum ProjectFiling
{
    /// <summary>Registered before its file recorded a working directory, so without facts. Sent with its next upload.</summary>
    Pending,

    /// <summary>Registered with facts for its working directory.</summary>
    Sent,
}

/// <summary>Production <see cref="ISessionLedger"/> under <c>~/.protostar/sessions/</c>.</summary>
/// <remarks>
/// Failure marks live apart from the entries, under <c>failed/</c> in the registry's folder, so a hook finds the few
/// failed sessions by listing that folder rather than reading the entry of every transcript ever backed up.
/// </remarks>
internal sealed class SessionLedger : ISessionLedger
{
    /// <summary>How many bytes before the stored length are fingerprinted.</summary>
    public const int TailBytes = 4096;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    /// <inheritdoc />
    public SessionLedgerEntry? Get(Uri registry, string harness, string key)
    {
        try
        {
            var path = EntryPath(registry, harness, key);
            return File.Exists(path) ? JsonSerializer.Deserialize<SessionLedgerEntry>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void Save(Uri registry, string harness, string key, SessionLedgerEntry entry)
    {
        try
        {
            var path = EntryPath(registry, harness, key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(entry, Options));
            FileRetry.Replace(temp, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a lost entry only costs a re-check against the registry next time.
        }
    }

    /// <inheritdoc />
    public IDisposable? TryLock(Uri registry, string harness, string key)
    {
        try
        {
            var path = EntryPath(registry, harness, key) + ".lock";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw ProtostarPaths.Unwritable(ex);
        }
    }

    /// <inheritdoc />
    public void MarkFailed(Uri registry, FailedBackup backup)
    {
        try
        {
            var path = FailedPath(registry, backup.Harness, backup.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(backup, Options));
            FileRetry.Replace(temp, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a lost mark leaves the session to the next manual push, as before marks existed.
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<FailedBackup> FailedBackups(Uri registry)
    {
        var dir = Path.Combine(RegistryDir(registry), FailedDir);
        if (!Directory.Exists(dir))
            return [];

        var marks = new List<FailedBackup>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories))
            {
                try
                {
                    if (JsonSerializer.Deserialize<FailedBackup>(File.ReadAllText(file)) is { } mark)
                        marks.Add(mark);
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    // Being cleared or replaced as we read it, or unreadable: skip it this run.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder went away mid-listing; what was read is still good.
        }

        return [.. marks.OrderBy(m => m.FailedAt).ThenBy(m => m.Key, StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    public void ClearFailed(Uri registry, string harness, string key, DateTimeOffset before)
    {
        try
        {
            var path = FailedPath(registry, harness, key);
            if (!File.Exists(path))
                return;
            var mark = JsonSerializer.Deserialize<FailedBackup>(File.ReadAllText(path));
            if (mark is null || mark.FailedAt < before)
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Best effort: a mark that stays only costs one more retry, which finds the session up to date.
        }
    }

    /// <inheritdoc />
    public void MarkEnded(Uri registry, string harness, string key)
    {
        try
        {
            var path = EntryPath(registry, harness, key) + EndedSuffix;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a lost mark leaves the session to the registry's own compaction triggers.
        }
    }

    /// <inheritdoc />
    public bool IsMarkedEnded(Uri registry, string harness, string key) => File.Exists(EntryPath(registry, harness, key) + EndedSuffix);

    /// <inheritdoc />
    public void ClearEnded(Uri registry, string harness, string key)
    {
        try
        {
            File.Delete(EntryPath(registry, harness, key) + EndedSuffix);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a mark that stays only makes a later push of the transcript tell the registry again, which is harmless.
        }
    }

    private const string EndedSuffix = ".ended";

    /// <summary>The fingerprint of the bytes just before <paramref name="length"/> in <paramref name="path"/>, or <c>null</c> if unreadable.</summary>
    public static string? TailHash(string path, long length)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length < length)
                return null;
            var start = Math.Max(0, length - TailBytes);
            var buffer = new byte[length - start];
            file.Position = start;
            file.ReadExactly(buffer);
            return Convert.ToHexStringLower(SHA256.HashData(buffer));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private const string FailedDir = "failed";

    private static string EntryPath(Uri registry, string harness, string key) => Path.Combine(RegistryDir(registry), harness, key + ".json");

    private static string FailedPath(Uri registry, string harness, string key) => Path.Combine(RegistryDir(registry), FailedDir, harness, key + ".json");

    private static string RegistryDir(Uri registry)
    {
        var registryDir = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(RegistryEndpoint.CredentialKey(registry))))[..16];
        return Path.Combine(ProtostarPaths.ConfigDir(), "sessions", registryDir);
    }
}
