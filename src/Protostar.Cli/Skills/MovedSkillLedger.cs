namespace Protostar.Cli.Skills;

/// <summary>Brings ledger records up to date when a link or unlink has moved their skill to another project.</summary>
/// <remarks>
/// <para>
/// A record names the registry skill (name and project) its copy was synced as, and a moved skill keeps its name,
/// versions and content but changes project. Until the record follows, rename, delete and remote do not see the copy
/// as the moved skill's. The machine that ran the link knows what moved (<see cref="Follow"/>). Every other machine
/// learns it from the registry on its next <c>skills list</c>, <c>pull</c> or <c>push</c>: its sync-state answer for the
/// copy says a link moved it (registry ADR 0007), and the command points the record there.
/// </para>
/// <para>
/// Following a move changes only the record's project. Its content hash and version stay those of the last sync, so the
/// registry still compares the copy with what was actually synced, and a copy edited since then still shows local changes.
/// </para>
/// </remarks>
internal static class MovedSkillLedger
{
    /// <summary>Points this machine's records of the skills <paramref name="moved"/> out of <paramref name="from"/> at <paramref name="to"/>.</summary>
    /// <remarks>
    /// For the machine that ran the link: the registry has just said which skills moved, by exact name, and the skill
    /// <c>(name, from)</c> no longer exists, so every record of it on this machine, in any checkout, follows.
    /// </remarks>
    public static void Follow(ISkillLedger ledger, Uri registry, IReadOnlyList<string> moved, Guid from, Guid to)
    {
        if (from == to)
            return;

        foreach (var (path, recorded) in ledger.Entries(registry).ToList())
        {
            if (recorded.ProjectId == from && recorded.Name is { } name && moved.Contains(name, StringComparer.Ordinal))
                ledger.Record(registry, path, recorded with { ProjectId = to });
        }
    }
}
