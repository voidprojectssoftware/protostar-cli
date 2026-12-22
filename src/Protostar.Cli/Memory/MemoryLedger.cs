using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;

namespace Protostar.Cli.Memory;

/// <summary>Remembers, per registry, what each memory file looked like when the registry last confirmed it.</summary>
/// <remarks>
/// One small file per memory folder, holding an entry per memory file, plus a lock file per folder so two processes
/// (a manual push and a hook's) never push the same folder at once. A memory folder is tens of small notes, so one
/// file per folder keeps a status of hundreds of projects to hundreds of reads, not thousands. The ledger is what lets
/// <c>memories status</c> work offline and lets an unchanged file cost a stat, not a read or a network call.
/// </remarks>
internal interface IMemoryLedger
{
    /// <summary>The entries recorded for <paramref name="memoryFolder"/>, by path within it; empty when none.</summary>
    IReadOnlyDictionary<string, MemoryLedgerEntry> Get(Uri registry, string memoryFolder);

    /// <summary>The checkout a pull last wrote, or a push last backed up, <paramref name="memoryFolder"/> for; <c>null</c> when none was recorded.</summary>
    MemoryCheckout? Checkout(Uri registry, string memoryFolder);

    /// <summary>The stand-in project a push last filed <paramref name="memoryFolder"/> under (registry ADR 0008); <c>null</c> when it is filed by its checkout.</summary>
    /// <remarks>
    /// Set while nobody can place the folder. Once a push places it, every file is sent again (the move may renumber versions)
    /// and <see cref="Place"/> clears it.
    /// </remarks>
    Guid? StandIn(Uri registry, string memoryFolder);

    /// <summary>Replaces the entries recorded for <paramref name="memoryFolder"/>, and its checkout or stand-in when one is given. Never throws.</summary>
    /// <param name="checkout">The checkout a pull wrote the folder for or a push backed it up from; <c>null</c> keeps the one recorded.</param>
    /// <param name="standIn">The stand-in project a push filed the folder under; <c>null</c> keeps the one recorded.</param>
    void Save(Uri registry, string memoryFolder, IReadOnlyDictionary<string, MemoryLedgerEntry> entries, MemoryCheckout? checkout = null, Guid? standIn = null);

    /// <summary>Forgets the stand-in <paramref name="memoryFolder"/> was filed under, now that a push placed it with its checkout. Never throws.</summary>
    void Place(Uri registry, string memoryFolder);

    /// <summary>Takes the folder's push lock, or returns <c>null</c> when another process holds it.</summary>
    IDisposable? TryLock(Uri registry, string memoryFolder);

    /// <summary>Every entry recorded for <paramref name="registry"/>, in every memory folder; empty when none.</summary>
    /// <remarks>What <c>protostar status</c> counts. A read of each folder's small file, hundreds at most.</remarks>
    IReadOnlyList<MemoryLedgerEntry> All(Uri registry);
}

/// <summary>One memory file as the registry last confirmed it.</summary>
/// <param name="Sha256">Lowercase hex SHA-256 of the content sent.</param>
/// <param name="Size">The file's size when it was sent, in bytes.</param>
/// <param name="ModifiedAt">The file's last write time when it was sent; with <paramref name="Size"/>, what lets an unchanged file go unread.</param>
/// <param name="Version">The registry's version number for that content.</param>
/// <param name="RecordedAt">When this entry was written; a write time this close to it cannot prove the file unchanged (see <see cref="MemorySyncService"/>).</param>
/// <param name="Deleted">Whether the registry has recorded the file as deleted on this machine.</param>
/// <param name="Dismissed">
/// Lowercase hex SHA-256 of another machine's version a pull put beside this machine's file, which this machine kept its
/// own over; <c>null</c> when none. A pull never offers that content again (cli#167).
/// </param>
/// <param name="Id">
/// The registry's id for the file this content was confirmed as (registry ADR 0009); <c>null</c> when recorded before ids. The version numbers are that file's: once a link merges it into another project's file
/// (registry#160) they are renumbered, so a pull or push that meets another id treats the version as unknown.
/// </param>
/// <param name="MovedTo">
/// The project the file was moved to by hand (registry#161) while this copy had changes the registry never got; <c>null</c>
/// otherwise. A pull keeps such a copy rather than lose the changes, and a push leaves it alone: it belongs to another
/// project now, so sending it from here would file it back under this one.
/// </param>
/// <remarks>
/// <paramref name="Dismissed"/> is what settles a conflict when the kept file is already a version in the registry: the
/// push then stores nothing, the other machine's copy stays the most recently changed, and without it every pull would
/// write the same copy again. Content only: a later edit on the other machine is new content and still arrives.
/// </remarks>
/// <param name="PulledAt">When a pull wrote <paramref name="Sha256"/> here; <c>null</c> otherwise, as for <see cref="Skills.SkillLedgerEntry.PulledAt"/>.</param>
internal sealed record MemoryLedgerEntry(
    string Sha256, long Size, DateTimeOffset ModifiedAt, int Version, DateTimeOffset RecordedAt, bool Deleted = false, string? Dismissed = null,
    Guid? Id = null, string? MovedTo = null, DateTimeOffset? PulledAt = null);

/// <summary>The git checkout a pull wrote a memory folder for, or a push backed it up from, as it was then.</summary>
/// <param name="Directory">Its main worktree.</param>
/// <param name="RootCommit">Its default branch's root commit; <c>null</c> for a shallow clone or a repo with no commits.</param>
/// <param name="Remotes">Its remotes' URLs as configured.</param>
/// <remarks>
/// What lets a push file the folder's memory when no transcript says whose it is (cli#180), including after Claude Code
/// deleted the transcripts a push once found it by (cli#218). It is a claim about the
/// past, so <see cref="IsStill"/> checks it against the checkout's facts every time before it is used.
/// </remarks>
internal sealed record MemoryCheckout(string Directory, string? RootCommit, IReadOnlyList<string> Remotes)
{
    /// <summary>The record for the checkout <paramref name="facts"/> describe; <c>null</c> outside git, where nothing could be checked later.</summary>
    public static MemoryCheckout? Of(ProjectFacts facts) =>
        facts.IsGit ? new(facts.MainWorktree ?? facts.Directory, facts.RootCommit, [.. facts.Remotes.Select(r => r.Url).Order(StringComparer.Ordinal)]) : null;

    /// <summary>Whether <paramref name="facts"/>, gathered now, are of this same checkout, in the same place.</summary>
    /// <remarks>
    /// A moved or deleted checkout gives the facts of another folder, and a repo put in its place another root commit, or
    /// when neither has one, other remotes. A checkout with neither a root commit nor a remote cannot be told from another,
    /// so it never matches. A ledger written before remotes lost their user part (protostar-registry#312) still matches: its
    /// remotes are compared without it.
    /// </remarks>
    public bool IsStill(ProjectFacts facts) =>
        Of(facts) is { } now && now.Directory == Directory &&
        (RootCommit is not null
            ? now.RootCommit == RootCommit
            : now.RootCommit is null && Remotes.Count > 0 &&
              now.Remotes.SequenceEqual(Remotes.Select(RemoteUrl.WithoutUserInfo).Order(StringComparer.Ordinal), StringComparer.Ordinal));
}

/// <summary>Production <see cref="IMemoryLedger"/> under <c>~/.protostar/memory/</c>.</summary>
internal sealed class MemoryLedger : IMemoryLedger
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    /// <inheritdoc />
    public IReadOnlyDictionary<string, MemoryLedgerEntry> Get(Uri registry, string memoryFolder) =>
        Read(registry, memoryFolder)?.Files ?? new Dictionary<string, MemoryLedgerEntry>();

    /// <inheritdoc />
    public MemoryCheckout? Checkout(Uri registry, string memoryFolder) => Read(registry, memoryFolder)?.Checkout;

    /// <inheritdoc />
    public Guid? StandIn(Uri registry, string memoryFolder) => Read(registry, memoryFolder)?.StandIn;

    /// <inheritdoc />
    public void Save(Uri registry, string memoryFolder, IReadOnlyDictionary<string, MemoryLedgerEntry> entries, MemoryCheckout? checkout = null, Guid? standIn = null)
    {
        var stored = Read(registry, memoryFolder);
        Write(registry, new Stored(
            memoryFolder, new Dictionary<string, MemoryLedgerEntry>(entries, StringComparer.Ordinal), checkout ?? stored?.Checkout, standIn ?? stored?.StandIn));
    }

    /// <inheritdoc />
    public void Place(Uri registry, string memoryFolder)
    {
        if (Read(registry, memoryFolder) is { StandIn: not null } stored)
            Write(registry, stored with { StandIn = null });
    }

    private static void Write(Uri registry, Stored stored)
    {
        try
        {
            var path = EntryPath(registry, stored.Folder);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(stored, Options));
            FileRetry.Replace(temp, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a lost entry only costs sending the file again, which the registry stores as unchanged.
        }
    }

    /// <inheritdoc />
    public IDisposable? TryLock(Uri registry, string memoryFolder)
    {
        try
        {
            var path = EntryPath(registry, memoryFolder) + ".lock";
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
    public IReadOnlyList<MemoryLedgerEntry> All(Uri registry)
    {
        try
        {
            var folder = Path.Combine(ProtostarPaths.ConfigDir(), "memory", Hash(RegistryEndpoint.CredentialKey(registry)));
            if (!Directory.Exists(folder))
                return [];
            var entries = new List<MemoryLedgerEntry>();
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                try
                {
                    if (JsonSerializer.Deserialize<Stored>(File.ReadAllText(file)) is { Files: { } files })
                        entries.AddRange(files.Values);
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    // One unreadable folder record leaves its files uncounted, as a missing ledger does.
                }
            }

            return entries;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NoConfigDirException)
        {
            return [];
        }
    }

    // Checkout is missing from files written before cli#180, and StandIn from those before cli#219, which then read as having none.
    private sealed record Stored(string Folder, Dictionary<string, MemoryLedgerEntry> Files, MemoryCheckout? Checkout = null, Guid? StandIn = null);

    private static Stored? Read(Uri registry, string memoryFolder)
    {
        try
        {
            var path = EntryPath(registry, memoryFolder);
            if (!File.Exists(path))
                return null;
            var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path));
            // A hash collision on the file name would mix two folders' entries; the stored folder rules it out.
            return stored is not null && stored.Folder == memoryFolder ? stored : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string EntryPath(Uri registry, string memoryFolder) =>
        Path.Combine(ProtostarPaths.ConfigDir(), "memory", Hash(RegistryEndpoint.CredentialKey(registry)), Hash(memoryFolder) + ".json");

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];
}
