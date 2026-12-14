using Spectre.Console.Cli;

namespace Protostar.Cli.Infrastructure;

/// <summary>Names the root span after the command Spectre chose, such as <c>protostar skills push</c>.</summary>
/// <remarks>
/// Registered only when telemetry is on. The root span itself is started in <c>Program</c>, before Spectre runs, so it
/// is the current activity for the whole command (ADR 0006, "The root span"); this only renames it once the command
/// is known.
/// </remarks>
internal sealed class TelemetryInterceptor : ICommandInterceptor
{
    private readonly ITelemetrySession _session;
    private readonly IReadOnlyDictionary<string, string> _aliases;

    /// <param name="session">The process's telemetry.</param>
    /// <param name="aliases">Each hidden top-level alias and the command it stands for (<c>skill</c> to <c>skills</c>), so a trace names the command one way.</param>
    public TelemetryInterceptor(ITelemetrySession session, IReadOnlyDictionary<string, string> aliases)
    {
        _session = session;
        _aliases = aliases;
    }

    public void Intercept(CommandContext context, CommandSettings settings) =>
        _session.CommandIs(CommandPath(context.Arguments, context.Name, _aliases));

    /// <summary>The command path from the command line: the words up to the command's own name, before any option or argument.</summary>
    /// <remarks>
    /// Spectre gives the command's name but not its branch, so the path is read from the leading words, which are
    /// command names until the command itself. Nothing after it is used: arguments carry names, paths and, for
    /// <c>auth login --token</c>, a token. A branch's default command (<c>protostar skills</c>) is named for the branch.
    /// </remarks>
    internal static string CommandPath(IReadOnlyList<string> args, string name, IReadOnlyDictionary<string, string> aliases)
    {
        var words = args.TakeWhile(a => !a.StartsWith('-')).ToList();
        var end = words.IndexOf(name);
        var path = end >= 0 ? words.Take(end + 1).ToList() : words.Take(1).ToList();
        if (path.Count > 0 && aliases.TryGetValue(path[0], out var canonical))
            path[0] = canonical;
        return string.Join(' ', path);
    }
}
