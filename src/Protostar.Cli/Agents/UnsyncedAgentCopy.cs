using Protostar.Cli.Registry;

namespace Protostar.Cli.Agents;

/// <summary>
/// Recognises a local agent file with no sync record as a copy of an agent deleted or renamed in the registry, by its
/// content alone (cli#141).
/// </summary>
/// <remarks>
/// <para>
/// A machine that lost its ledger (restored dotfiles, a lost <c>~/.protostar</c>) can hold a byte-identical copy of a
/// version that was since deleted or renamed. Without this it would be uploaded as a new agent, undoing the delete or
/// rename everywhere. Its bytes equal a version the registry's tombstone remembers
/// (<see cref="RegistryAgentList.CopyOf"/>), so it is that agent at that version, and it is handled exactly as a copy
/// that synced that version: the push records it so, and reports it rather than uploading it; the pull follows a rename for
/// it or keeps it.
/// </para>
/// <para>
/// The one place push, pull and setup decide this, so every path that would upload or install an agent asks the same
/// question. The agents' copy of the skills rule (cli#128); ADR 0003 keeps the two apart until E4.
/// </para>
/// </remarks>
internal static class UnsyncedAgentCopy
{
    /// <summary>
    /// The record a copy with no sync record would have had, as the removed agent at the version its content equals, with
    /// that removal; <c>null</c> when its content is no version of an agent removed in its scope.
    /// </summary>
    /// <param name="list">The registry's agent list, removed names included.</param>
    /// <param name="name">The copy's agent name (its <c>name:</c> line).</param>
    /// <param name="scope">The copy's folder's project; <c>null</c> for a personal agent.</param>
    /// <param name="hash">The copy's content hash (<see cref="AgentPushService.Hash"/>).</param>
    /// <remarks>Nothing is written: the caller records it when it acts on it.</remarks>
    public static (RegistryRemovedAgent Removal, AgentLedgerEntry Recorded)? Recognise(RegistryAgentList list, string name, Guid? scope, string hash) =>
        list.CopyOf(name, scope, hash) is { Removal: var removal, Version: var version }
            ? (removal, new AgentLedgerEntry(hash, version, removal.Name, removal.ProjectId))
            : null;

    /// <summary>True when the list could recognise some copy named <paramref name="name"/>: a removal of that name carries hashes.</summary>
    /// <remarks>Lets a caller skip reading a file, or asking which project its folder is in, when nothing could match.</remarks>
    public static bool Possible(RegistryAgentList list, string name, bool inProject) =>
        list.Removed.Any(r => r.Versions.Count > 0 && r.ProjectId is not null == inProject && string.Equals(r.Name, name, StringComparison.Ordinal));

    /// <summary>Why a push did not upload such a copy, and the ways out, in the words the skills push uses.</summary>
    /// <param name="name">The copy's agent name.</param>
    /// <param name="removal">The removed agent it is a copy of.</param>
    /// <param name="version">The version its content equals.</param>
    public static string PushMessage(string name, RegistryRemovedAgent removal, int version)
    {
        var quoted = Quote(name);
        var same = $"This copy has no sync record here, but it is identical to v{version} of '{name}'";
        return removal.RenamedTo is { } renamedTo
            ? $"{same}, which was renamed to '{renamedTo}' in the registry (at v{removal.LastVersion}). It was not uploaded under the old name. " +
              $"`protostar agents pull` renames this copy to '{renamedTo}'."
            : $"{same}, which was deleted from the registry (at v{removal.LastVersion}). It was not uploaded again. " +
              $"Run `protostar agents push {quoted} --force` to restore it, remove this copy, or run `protostar agents dismiss {quoted}` " +
              "to keep it here unsynced and stop being asked.";
    }

    private static string Quote(string name) => name.Any(char.IsWhiteSpace) ? $"\"{name}\"" : name;
}
