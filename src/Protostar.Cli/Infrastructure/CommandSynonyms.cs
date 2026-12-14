namespace Protostar.Cli.Infrastructure;

/// <summary>The words people type for a command protostar names differently, and the command each one means.</summary>
/// <remarks>
/// Spectre suggests a command only when the word typed is a typo of one (<c>sinc</c> gets <c>sync</c>), so a word that
/// means a command but is spelled nothing like it (<c>backup</c>, <c>login</c>) got a bare "No such command" (council wave
/// 4). These are the likely ones: the tagline's verbs, other tools' names for signing in, and the usual names for setting
/// up a new machine. A word that becomes a real command is never looked up here, since only an unknown first word is.
/// </remarks>
internal static class CommandSynonyms
{
    private static readonly Dictionary<string, (string Command, string Does)> Meant = new(StringComparer.OrdinalIgnoreCase)
    {
        ["backup"] = Sync,
        ["back-up"] = Sync,
        ["push"] = Sync,
        ["pull"] = Sync,
        ["restore"] = Setup,
        ["init"] = Setup,
        ["login"] = ("auth login", "signs in to the registry"),
        ["log-in"] = ("auth login", "signs in to the registry"),
        ["signin"] = ("auth login", "signs in to the registry"),
        ["sign-in"] = ("auth login", "signs in to the registry"),
        ["logout"] = ("auth logout", "signs out of the registry"),
        ["signout"] = ("auth logout", "signs out of the registry"),
        ["sign-out"] = ("auth logout", "signs out of the registry"),
        ["whoami"] = ("auth status", "says who this machine is signed in as"),
        ["find"] = ("search", "searches your backed-up sessions and memory, from every machine"),
        ["upgrade"] = ("update", "replaces this protostar with the newest release"),
    };

    private static (string, string) Sync => ("sync", "backs up this machine's skills, agents and memory, and pulls what your other machines backed up");

    private static (string, string) Setup => ("setup", "sets up this machine with everything in the registry");

    /// <summary>The refusal for a first word that is not a command but means one, or null when it is not one of those words.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="commandNames">Every top-level command and alias, which are never refused here.</param>
    public static string? Check(IReadOnlyList<string> args, IReadOnlyCollection<string> commandNames)
    {
        if (args.Count == 0 || commandNames.Contains(args[0], StringComparer.OrdinalIgnoreCase) || !Meant.TryGetValue(args[0], out var meant))
            return null;

        return $"Unknown command '{args[0]}'. Did you mean `protostar {meant.Command}`? It {meant.Does}. See:{Environment.NewLine}  protostar {meant.Command} --help";
    }
}
