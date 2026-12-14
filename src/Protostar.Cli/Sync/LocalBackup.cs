namespace Protostar.Cli.Sync;

/// <summary>How a skill or agent on this machine stands against what this machine last backed up to the registry.</summary>
internal enum LocalBackupState
{
    /// <summary>The copy is the content of <see cref="LocalBackup.Version"/>: nothing here to back up.</summary>
    BackedUp,

    /// <summary>The copy was backed up or pulled as <see cref="LocalBackup.Version"/>, and has changed here since.</summary>
    Changed,

    /// <summary>This machine never backed up or pulled the copy.</summary>
    Never,
}

/// <summary>Where one local copy stands, read from the ledger and the file alone, without asking the registry.</summary>
/// <param name="Version">The registry version the copy was last synced as; <c>null</c> for <see cref="LocalBackupState.Never"/> and old records.</param>
/// <remarks>
/// What <c>skills list --local</c> and <c>agents list --local</c> show (council wave 4: an edit by hand was not flagged). It
/// says what this machine knows, not what the registry holds now: another machine may have pushed a newer version since.
/// </remarks>
internal sealed record LocalBackup(LocalBackupState State, int? Version)
{
    /// <summary>The state of a copy with content <paramref name="hash"/>, given the record <paramref name="recordedHash"/> at <paramref name="version"/>.</summary>
    /// <param name="recordedHash">The content last synced; <c>null</c> or empty when nothing was.</param>
    /// <param name="vouches">Whether the record speaks for this copy: it was synced as this item, in this scope.</param>
    public static LocalBackup Of(string hash, string? recordedHash, int? version, bool vouches) =>
        string.IsNullOrEmpty(recordedHash) || version is 0 ? new LocalBackup(LocalBackupState.Never, null)
        : vouches && hash == recordedHash ? new LocalBackup(LocalBackupState.BackedUp, version)
        : new LocalBackup(LocalBackupState.Changed, version);
}
