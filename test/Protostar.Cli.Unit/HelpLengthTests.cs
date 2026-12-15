using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Help stays short (council wave 6: "with fewer words"): the root help is one line a command, and every option is
/// described on one line at 100 columns, its longer explanation in a section under the options.
/// </summary>
/// <remarks>The help is the built CLI's own, drawn at 100 columns for every command people can see.</remarks>
public sealed partial class HelpLengthTests
{
    // The root help at 100 columns is 43 lines today: the tagline, usage, options, four groups and the line naming --help --all.
    private const int RootHelpCeiling = 46;

    [Fact]
    public void The_root_help_is_short_and_each_command_is_one_line()
    {
        var help = Run("--help");
        var lines = help.TrimEnd().Split('\n');

        Assert.True(lines.Length <= RootHelpCeiling, $"The root help is {lines.Length} lines; keep it at {RootHelpCeiling} or fewer:\n{help}");
        Assert.DoesNotContain("ENVIRONMENT:", help);
        Assert.DoesNotContain("EXIT CODES:", help);
        Assert.Equal("protostar --help --all adds environment variables and exit codes.", lines[^1].Trim());

        // A command's line under a heading starts with its name; a wrapped summary would start with spaces only.
        var commands = help[help.IndexOf("GET STARTED:", StringComparison.Ordinal)..help.LastIndexOf("protostar --help", StringComparison.Ordinal)];
        Assert.DoesNotMatch(@"(?m)^ {10,}\S", commands);
    }

    [Fact]
    public void Help_all_adds_the_environment_variables_and_exit_codes()
    {
        var help = Run("--help", "--all");

        Assert.Contains("ENVIRONMENT:", help);
        Assert.Contains("PROTOSTAR_TOKEN", help);
        Assert.Contains("EXIT CODES:", help);
        Assert.DoesNotContain("adds environment variables", help);
    }

    [Fact]
    public void Every_option_is_described_on_one_line_at_100_columns()
    {
        var commands = Runnable(CommandReferenceTests.Explain(hidden: false), []).ToList();
        Assert.Contains(commands, c => c.SequenceEqual(new[] { "setup" }));

        var wrapped = commands
            .AsParallel()
            .SelectMany(command => Wrapped(Run([.. command, "--help"])).Select(line => $"protostar {string.Join(' ', command)}: {line}"))
            .Order()
            .ToList();

        Assert.True(wrapped.Count == 0,
            "These option descriptions take more than one line at 100 columns. Shorten them, and move the rest to a section in HelpSections:\n" + string.Join("\n", wrapped));
    }

    [Fact]
    public void A_wrapped_option_is_found()
    {
        // So a reader that never finds a wrapped line cannot pass the test above.
        const string help = "OPTIONS:\n    -h, --help    Prints help.\n        --yes     Go ahead without asking, and\n                  more.\n\nGOING AHEAD:\n    Text.\n";

        Assert.Equal(["more."], Wrapped(help));
    }

    // The lines under OPTIONS: that carry on a description instead of naming an option. The DEFAULT heading of a
    // command whose options have defaults is not one.
    private static IEnumerable<string> Wrapped(string help)
    {
        var section = "";
        foreach (var line in help.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (Heading().IsMatch(line))
            {
                section = line;
                continue;
            }

            var text = line.Trim();
            if (section == "OPTIONS:" && text.Length > 0 && !text.StartsWith('-') && text != "DEFAULT")
                yield return text;
        }
    }

    // Every command that runs: the leaves of the tree, by their words.
    private static IEnumerable<string[]> Runnable(CommandReferenceTests.CommandNode node, string[] path)
    {
        foreach (var (name, child) in node.Children)
        {
            string[] words = [.. path, name];
            if (child.IsBranch)
            {
                foreach (var below in Runnable(child, words))
                    yield return below;
            }
            else if (name != "capture")
            {
                yield return words;
            }
        }
    }

    private static string Run(params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "exec", Path.Combine(AppContext.BaseDirectory, "protostar.dll") }.Concat(args))
            start.ArgumentList.Add(argument);

        start.Environment["COLUMNS"] = "100";
        start.Environment["NO_COLOR"] = "1";
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("OTEL_", StringComparison.Ordinal) || k.StartsWith("PROTOSTAR_", StringComparison.Ordinal)).ToList())
            start.Environment.Remove(name);
        start.Environment["PROTOSTAR_CONFIG_DIR"] = Directory.CreateTempSubdirectory("protostar-help-").FullName;
        start.Environment["PROTOSTAR_NO_UPDATE_CHECK"] = "1";

        // On CI Spectre writes bold as escape codes even to a pipe; the text is what is measured.
        start.Environment.Remove("CI");
        start.Environment.Remove("GITHUB_ACTIONS");

        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(TimeSpan.FromMinutes(1)), $"protostar {string.Join(' ', args)} did not finish.");
        Assert.True(process.ExitCode == 0, $"protostar {string.Join(' ', args)} exited {process.ExitCode}: {errors.Result}");
        return Escape().Replace(output, "").Replace("\r\n", "\n");
    }

    [GeneratedRegex(@"\x1b\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Escape();

    [GeneratedRegex(@"^[A-Z][A-Z ]+:$")]
    private static partial Regex Heading();
}
