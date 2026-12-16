using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Agents;

/// <summary>How the agent commands word a local agent file with no sync record that is a copy of an agent deleted or renamed in the registry (cli#141).</summary>
/// <remarks>
/// A machine that lost its ledger (restored dotfiles, a lost <c>~/.protostar</c>) can hold a byte-identical copy of a
/// version that was since deleted or renamed. The registry recognises it by its content (its sync-state answer is a copy of a
/// removed version, registry ADR 0007), so it is handled exactly as a copy that synced that version: the push records it so,
/// and reports it rather than uploading it; the pull follows a rename for it or keeps it.
/// </remarks>
internal static class UnsyncedAgentCopy
{
    /// <summary>Why a push did not upload such a copy, and the ways out, in the words the skills push uses.</summary>
    /// <param name="name">The copy's agent name.</param>
    /// <param name="removal">The removed agent it is a copy of.</param>
    /// <param name="version">The version its content equals.</param>
    public static string PushMessage(string name, RegistryRemovedAgent removal, int version)
    {
        var same = $"This copy has no sync record here, but it is identical to v{version} of '{name}'";
        return removal.RenamedTo is { } renamedTo
            ? $"{same}, which was renamed to '{renamedTo}' in the registry (at v{removal.LastVersion}). It was not uploaded under the old name. " +
              $"`protostar agents pull` renames this copy to '{renamedTo}'."
            : $"{same}, which was deleted from the registry (at v{removal.LastVersion}). It was not uploaded again. " +
              $"Run {ShellWord.Inline($"protostar agents push {name} --force")} to restore it, remove this copy, or run {ShellWord.Inline($"protostar agents dismiss {name}")} " +
              "to keep it here unsynced and stop being asked.";
    }
}
