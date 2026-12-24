using Protostar.Cli.Infrastructure;
using Protostar.Cli.Update;

namespace Protostar.Cli.Commands;

/// <summary>The sections that end a command's help: what an option means at more length than its one line.</summary>
/// <remarks>
/// Every option's description fits on one line at 100 columns (council wave 6: "with fewer words"). What used to make a
/// description a paragraph is here, under the options of the command it belongs to, keyed by the command's path.
/// </remarks>
internal static class HelpSections
{
    private static readonly HelpSection SkillTemplate = new(
        "Template",
        "A SKILL.md starts with its name and when to use it. Only name and description are required:",
        ["---", "name: NAME", "description: When to use this skill, in one line.", "---", "", "What to do, in Markdown."]);

    private static readonly HelpSection AgentTemplate = new(
        "Template",
        "An agent file starts with its name and when to use it. Only name and description are required:",
        ["---", "name: NAME", "description: When to use this agent, in one line.", "tools: Read, Grep, Glob", "---", "", "The agent's instructions, in Markdown."]);

    private static readonly HelpSection WhichSkill = new(
        "Which skill",
        "A name means this folder's project skill of that name, or else the personal one. When both exist, the registry " +
        "refuses and names them: pick one with --id or --personal-only. An id names a skill wherever it is filed, and stays " +
        "the same through a rename; `protostar skills list --json` prints it.",
        []);

    private static readonly HelpSection WhichAgent = new(
        "Which agent",
        "A name means this folder's project agent of that name, or else the personal one. --personal-only takes the personal " +
        "one. An id names an agent wherever it is filed, and stays the same through a rename; `protostar agents list --json` prints it.",
        []);

    private static readonly HelpSection WhichSession = new(
        "Which session",
        "A session's id or key, as `protostar sessions list` shows them, or enough of the key's start to name one session. " +
        "A whole id wins over a key that is the same. A subagent's id or whole key works too.",
        []);

    private static readonly HelpSection SigningIn = new(
        "Signing in",
        "`protostar auth token create` makes an access token. A value given to --token is kept in your shell history and " +
        "shown to other users by ps; --token-stdin is not, and on a terminal it asks for the token and hides what is typed. The machine's name defaults to the host name, or with " +
        "PROTOSTAR_TOKEN, the token's name. `protostar machines rename` changes it later.",
        []);

    private static readonly HelpSection Certificates = new(
        "Certificates",
        "A registry on a home network often has a certificate no authority signed. On a terminal, you are shown the fingerprint " +
        "of its key and asked; compare it with the one the server printed. With no one to ask, or with --yes, pass that fingerprint to " +
        "--trust-certificate. The key is remembered for that registry alone, and another key is refused from then on. " +
        "`protostar auth forget-certificate` forgets it.",
        []);

    private static readonly HelpSection Administering = new(
        "Administering",
        "The first account on a new registry is its administrator. Administering needs a sign-in of its own, made in a browser: " +
        "--admin makes it now, and the first `protostar registry` command that needs it makes it otherwise. It is kept apart from the " +
        "everyday sign-in, used only by `protostar registry`, and `protostar auth logout` removes it with the other.",
        []);

    /// <summary>The sections, by the path of the command whose help they end.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<HelpSection>> All { get; } = new Dictionary<string, IReadOnlyList<HelpSection>>
    {
        ["setup"] =
        [
            new("Going ahead",
                "Setup prints its plan, then asks once on a terminal. --yes goes ahead without asking, and also backs up this " +
                "machine's sessions and writes the settings of the cluster this machine keeps to. With no terminal to ask on, " +
                "or with --json, CI, --no-input or PROTOSTAR_TOKEN, setup without --yes signs in, prints the plan, writes " +
                "nothing else and exits 1. Another machine's settings come only with --settings-from.",
                []),
            new("Checkouts",
                "Setup looks for checkouts of your projects in the folder it runs in, and two levels below it, and brings each " +
                "its project's skills, agents and memory. --projects adds another folder to look in.",
                []),
            new("Settings",
                "Setup never applies another machine's settings on its own. --settings-from NAME brings them, as " +
                "`protostar configs pull --machine NAME` does, after the plan shows what would change. On a terminal, " +
                "the plan lists the one other machine's settings, off, and answering s brings them.",
                []),
            SigningIn,
            Certificates,
        ],
        ["auth login"] = [SigningIn, Certificates, Administering],
        ["sync"] =
        [
            new("Clusters",
                "`protostar sync NAME` syncs only the skills, agents and projects in that cluster, and applies its settings " +
                "after a preview, now and in every later sync and setup. Hooks never apply them. Without NAME, sync keeps to " +
                "the cluster named last, or syncs everything. --all goes back to everything.",
                []),
            new("Going ahead",
                "--yes installs what another machine added since this machine last synced, and applies the cluster's settings, " +
                "without asking. With no terminal, the new items are installed and named with their machine, and the settings " +
                "are not applied.",
                []),
        ],
        ["update"] =
        [
            new("Checking",
                "--check changes nothing. It exits 0 when this is the newest, 100 when there is a newer one, 3 when this build " +
                "cannot update itself, and 1 when the check failed. With --version, it says whether that release can be installed.",
                []),
            new("Releases",
                "--channel takes releases from stable or edge from then on, even an older one. Without it, update keeps to the " +
                "track this version came from. --version installs exactly one release, older or newer, and asks first; --yes " +
                "does not ask, and is needed with no terminal and with --json.",
                []),
            UpdatePresenter.PinHelp,
        ],
        ["sessions push"] =
        [
            new("Several at once",
                "A backup sends chunks of several transcripts at once, each transcript's in order, newest first. It starts with 2 " +
                "and adds more while each one makes it faster, so it fills your connection without crowding the registry. " +
                "--max-uploads caps it (1 to 8, 8 by default); --uploads fixes the number instead, to diagnose a slow backup. " +
                "The capture hooks always send one at a time.",
                []),
        ],
        ["search"] =
        [
            new("Queries",
                "Every word must match. \"Quoted words\" are a phrase, `or` gives an alternative, and -word leaves out what has " +
                "it. Quote the whole query for the shell. --project takes a name or id, text in a name or origin (which may " +
                "match several), or . for this folder's project.",
                []),
        ],
        ["skills create"] = [SkillTemplate],
        ["agents create"] = [AgentTemplate],
        ["skills show"] = [WhichSkill],
        ["skills edit"] = [WhichSkill],
        ["skills history"] = [WhichSkill],
        ["skills diff"] = [WhichSkill],
        ["skills rename"] = [WhichSkill],
        ["skills delete"] = [WhichSkill],
        ["agents show"] = [WhichAgent],
        ["agents edit"] = [WhichAgent],
        ["agents history"] = [WhichAgent],
        ["agents diff"] = [WhichAgent],
        ["agents delete"] = [WhichAgent],
        ["agents rename"] =
        [
            WhichAgent,
            new("This machine's file",
                "This machine's file gets the new `name:` line. It is renamed to match too when it was named after the agent, " +
                "nothing is at the new path, and git does not track it.",
                []),
        ],
        ["skills push"] =
        [
            new("Conflicts",
                "--force replaces the registry's version even when it changed elsewhere since this copy was synced (keep mine). " +
                "--as NAME pushes the one named skill as a new skill, and renames the copy here to match (keep both).",
                []),
        ],
        ["agents push"] =
        [
            new("Conflicts",
                "--force replaces the registry's version even when it changed elsewhere since this copy was synced (keep mine), " +
                "and restores an agent deleted or renamed in the registry. --as NAME pushes the one named agent as a new agent, " +
                "and moves the file here to NAME.md (keep both).",
                []),
        ],
        ["skills pull"] =
        [
            new("Local changes",
                "A pull never overwrites a local change without --force, which takes the registry's side, also where the skill " +
                "changed both here and there. --version N installs an earlier version to recover work; local changes are still kept unless --force.",
                []),
        ],
        ["agents pull"] =
        [
            new("Local changes",
                "A pull never overwrites a local change without --force, which takes the registry's side, also where the agent " +
                "changed both here and there. --version N installs an earlier version to recover work; local changes are still kept unless --force.",
                []),
        ],
        ["sessions show"] = [WhichSession],
        ["sessions delete"] =
        [
            new(WhichSession.Heading, WhichSession.Text + " With --yes, only a whole id or key.", []),
        ],
        ["configs create"] =
        [
            new("The document",
                "--from-machine copies that machine's current snapshot; later changes there do not change the copy. --from takes " +
                "JSON as `protostar configs show --json` prints a document. Env and header values are refused: write each as " +
                "{\"heldBack\": true}.",
                []),
        ],
        ["configs diff"] =
        [
            new("Sides",
                "Sides are compared in the order given, names and --machine alike. Give one side to compare it with this machine as it is now.",
                []),
        ],
        ["clusters add"] =
        [
            new("Items",
                "Name a personal skill, a personal agent or a project. Put its kind in front when more than one has the name: " +
                "skill:NAME, agent:NAME or project:NAME. project:. is this folder's project, and a project's id works as its name.",
                []),
        ],
        ["auth token create"] =
        [
            new("The token",
                "Everything that uses a token reports as one machine, with the token's name. The registry refuses every write " +
                "made with a --read-only token.",
                []),
        ],
    };
}
