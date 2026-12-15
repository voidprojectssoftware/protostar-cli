using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using Protostar.Cli.Update;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Every <c>protostar ...</c> command that help or output names is a real command (cli#308): help once sent people to
/// <c>protostar skills remote</c>, an old name that <c>skills --help</c> no longer lists.
/// </summary>
/// <remarks>
/// <para>
/// The commands come from the built CLI itself, as Spectre configured them: <c>protostar cli explain</c>, Spectre's own
/// view of the command tree, run once with hidden commands and once without. A command added to <c>Program.cs</c> is
/// known here the moment it is built, so nothing in this test lists commands.
/// </para>
/// <para>
/// The references are every string literal in the CLI's IL (descriptions, presenter text, the pieces of interpolated
/// strings) and every <see cref="DescriptionAttribute"/> on an option or argument. A reference is <c>protostar</c> followed
/// by the name of a command, visible or not, or by a hidden alias, so prose such as "protostar cannot write to" is not one.
/// It must then name a command people can see: each word names a subcommand until it reaches a command that runs
/// (whatever follows is its arguments), and a branch is never followed by a word that is not one of its subcommands.
/// </para>
/// </remarks>
public sealed partial class CommandReferenceTests
{
    // Only harness hooks run it, and its one line in their transcript names it.
    private static readonly HashSet<string> Internal = ["capture"];

    private static readonly Lazy<CommandNode> Visible = new(() => Explain(hidden: false));
    private static readonly Lazy<CommandNode> All = new(() => Explain(hidden: true));

    [Fact]
    public void Every_command_named_in_help_or_output_is_one_people_can_run()
    {
        var wrong = References()
            .Where(r => Problem(r.Words) is not null)
            .Select(r => $"`protostar {string.Join(' ', r.Words)}` in {r.Where}: {Problem(r.Words)}")
            .Distinct()
            .Order()
            .ToList();

        Assert.True(wrong.Count == 0, "These name no command that `protostar --help` shows. Name the command that does it:\n" + string.Join("\n", wrong));
    }

    [Fact]
    public void The_command_tree_and_the_references_are_really_read()
    {
        // So a parser that silently finds nothing cannot pass the test above.
        Assert.True(Visible.Value.Find(["auth", "token", "create"]) is { IsBranch: false });
        Assert.True(Visible.Value.Find(["skills", "list"]) is { IsBranch: false });
        Assert.Null(Visible.Value.Find(["skills", "remote"]));
        Assert.NotNull(All.Value.Find(["skills", "remote"]));
        Assert.True(All.Value.HasAlias("skill"));
        Assert.Contains(References(), r => r.Words.SequenceEqual(new[] { "skills", "list" }));
    }

    [Theory]
    [InlineData("skills remote", "`remote` is hidden")]
    [InlineData("skill push", "`skill` is a hidden alias")]
    [InlineData("skills frobnicate", "`skills` has no subcommand `frobnicate`")]
    [InlineData("skills list", null)]
    [InlineData("sync with the others", null)]
    [InlineData("machines", null)]
    [InlineData("capture", null)]
    public void A_reference_is_judged_by_the_tree(string words, string? problem) =>
        Assert.Equal(problem, Problem(words.Split(' ')));

    private static string? Problem(IReadOnlyList<string> words)
    {
        if (Internal.Contains(words[0]))
            return null;

        var visible = Visible.Value;
        var all = All.Value;
        for (var i = 0; i < words.Count; i++)
        {
            if (visible.Children.TryGetValue(words[i], out var next))
            {
                if (!next.IsBranch)
                    return null;
                (visible, all) = (next, all.Children[words[i]]);
                continue;
            }

            return all.HasAlias(words[i]) ? $"`{words[i]}` is a hidden alias"
                : all.Children.ContainsKey(words[i]) ? $"`{words[i]}` is hidden"
                : i == 0 ? "no such command"
                : $"`{words[i - 1]}` has no subcommand `{words[i]}`";
        }

        return null;
    }

    private static IEnumerable<(string Where, string[] Words)> References()
    {
        var cli = typeof(ReleaseFeed).Assembly;
        var texts = Il.Methods(cli).SelectMany(m => Il.Strings(m).Select(s => (Where: Il.Name(m), Text: s)))
            .Concat(cli.GetTypes()
                .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                .SelectMany(p => p.GetCustomAttributes<DescriptionAttribute>().Select(d => (Where: $"{p.DeclaringType!.FullName}.{p.Name}", Text: d.Description))));

        var top = All.Value;
        foreach (var (where, text) in texts)
        {
            foreach (Match match in Reference().Matches(text))
            {
                var words = match.Groups["words"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (top.Children.ContainsKey(words[0]) || top.HasAlias(words[0]))
                    yield return (where, words);
            }
        }
    }

    /// <summary>Runs <c>protostar cli explain</c> from the build beside this test and reads its tree.</summary>
    internal static CommandNode Explain(bool hidden)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "exec", Path.Combine(AppContext.BaseDirectory, "protostar.dll"), "cli", "explain" }.Concat(hidden ? ["--hidden"] : []))
            start.ArgumentList.Add(argument);

        // Wide enough that no description wraps onto a line of its own, and nothing from the developer's shell.
        start.Environment["COLUMNS"] = "10000";
        start.Environment["NO_COLOR"] = "1";
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("OTEL_", StringComparison.Ordinal) || k.StartsWith("PROTOSTAR_", StringComparison.Ordinal)).ToList())
            start.Environment.Remove(name);
        start.Environment["PROTOSTAR_CONFIG_DIR"] = Directory.CreateTempSubdirectory("protostar-explain-").FullName;
        start.Environment["PROTOSTAR_NO_UPDATE_CHECK"] = "1";

        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(TimeSpan.FromMinutes(1)), "protostar cli explain did not finish.");
        Assert.True(process.ExitCode == 0, $"protostar cli explain exited {process.ExitCode}: {errors.Result}");
        return CommandNode.Parse(output);
    }

    [GeneratedRegex(@"(?<![\w./-])protostar(?<words>(?: [a-z][a-z0-9-]*)+)")]
    private static partial Regex Reference();

    /// <summary>A command or branch of the tree <c>cli explain</c> draws, with its subcommands and aliases by name.</summary>
    internal sealed partial class CommandNode
    {
        public Dictionary<string, CommandNode> Children { get; } = [];

        public HashSet<string> Aliases { get; } = [];

        public bool IsBranch => Children.Count > 0;

        /// <summary>Whether <paramref name="name"/> is another name for one of the subcommands.</summary>
        public bool HasAlias(string name) => Children.Values.Any(c => c.Aliases.Contains(name));

        public CommandNode? Find(IEnumerable<string> path)
        {
            var at = this;
            foreach (var name in path)
                if (!at.Children.TryGetValue(name, out at))
                    return null;
            return at;
        }

        /// <summary>Reads the tree: each line is a guide (<c>├── </c>, or <c>|-- </c> without Unicode), four columns a level.</summary>
        /// <remarks>
        /// A command is a line under <c>Commands</c> or <c>Child Commands</c>; an alias, a line under <c>Aliases</c>. Every
        /// other line (descriptions, types, parameters) belongs to the command above it and is passed over.
        /// </remarks>
        public static CommandNode Parse(string explained)
        {
            var root = new CommandNode();
            var stack = new List<(int Depth, string Text, CommandNode? Command)> { (-1, "", root) };
            foreach (var line in explained.Split('\n'))
            {
                if (Guide().Match(line.TrimEnd('\r')) is not { Success: true } match)
                    continue;
                var depth = match.Groups["indent"].Length / 4;
                var text = match.Groups["text"].Value.Trim();
                stack.RemoveAll(s => s.Depth >= depth);
                var heading = stack[^1].Text;

                // A command or alias sits under a heading, and the heading under the command it belongs to (the root's is level 0).
                var owner = stack.LastOrDefault(s => s.Depth == depth - 2).Command;
                CommandNode? command = null;
                if (owner is not null && Name().IsMatch(text) && heading is "Commands" or "Child Commands")
                    owner.Children[text] = command = new CommandNode();
                else if (owner is not null && Name().IsMatch(text) && heading == "Aliases")
                    owner.Aliases.Add(text);

                stack.Add((depth, text, command));
            }

            return root;
        }

        [GeneratedRegex(@"^(?<indent>.*?)(?:├── |└── |\|-- |`-- |\+-- )(?<text>.+)$")]
        private static partial Regex Guide();

        [GeneratedRegex(@"^[a-z][a-z0-9-]*$")]
        private static partial Regex Name();
    }
}
