namespace Protostar.Cli.Infrastructure;

/// <summary>What a command group does when no command is named: lists, as bare <c>skills</c> does, or shows its help.</summary>
/// <remarks>
/// Spectre prints a group's help and exits 1 when no command follows it, which read as an error to a person who did nothing
/// wrong (council wave 5). A group whose obvious read-only command is a list gets that list, with any options given; one with
/// no such command (<c>auth</c>) gets its help, with exit 0. The list is named on the command line rather than made the
/// group's default command, because a default with a <c>[NAME]</c> argument would take a mistyped command for a name.
/// </remarks>
internal static class BareGroups
{
    private const string Help = "--help";

    // Group (or its hidden singular), then the command a bare one runs; Help for a group with nothing obvious to list.
    private static readonly Dictionary<string, string> Lists = new(StringComparer.Ordinal)
    {
        ["agents"] = "list",
        ["agent"] = "list",
        ["memories"] = "list",
        ["memory"] = "list",
        ["configs"] = "list",
        ["config"] = "list",
        ["sessions"] = "list",
        ["session"] = "list",
        ["auth"] = Help,
    };

    /// <summary><paramref name="args"/> with the command a bare group runs put in after it; otherwise <paramref name="args"/> as they are.</summary>
    public static string[] Expand(string[] args)
    {
        if (args is ["auth", "token", .. var rest] && Bare(rest))
            return ["auth", "token", "list", .. rest];
        if (args is not [var group, .. var options] || !Lists.TryGetValue(group, out var command) || !Bare(options))
            return args;
        if (command == Help)
            return options.Length == 0 ? [group, Help] : args;
        return [group, command, .. options];
    }

    // Nothing after the group, or only options and what may be their values, and not a request for help. A word after a
    // value (`sessions --harness-home DIR status`) is a command typed after its options, which OptionGuard explains.
    private static bool Bare(string[] rest)
    {
        if (rest.Any(a => a is "-h" or Help or "-?"))
            return false;
        for (var i = 0; i < rest.Length; i++)
        {
            if (!rest[i].StartsWith('-') && (i == 0 || !rest[i - 1].StartsWith('-')))
                return false;
        }

        return true;
    }
}
