using System.Diagnostics;
using Protostar.Cli.Infrastructure;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Tests for <see cref="ShellWord"/>: a printed command, pasted into bash or PowerShell, passes each name as it is.</summary>
public sealed class ShellWordTests
{
    public static TheoryData<string> Awkward => new()
    {
        "notes",
        "two words",
        "$HOME",
        "cost $(whoami)",
        "back`tick",
        "a;b && c | d",
        "say \"hi\"",
        "glob*?[x]",
        "~tilde",
        "@splat",
        "#hash",
        "{a,b}",
        "back\\slash",
        "C:\\Users\\Jane Doe\\.claude",
        "-dash",
    };

    [Theory]
    [InlineData("notes", "notes")]
    [InlineData("github.com/example/demo", "github.com/example/demo")]
    [InlineData("skill:my-notes_2.1", "skill:my-notes_2.1")]
    [InlineData("two words", "'two words'")]
    [InlineData("$HOME", "'$HOME'")]
    [InlineData("back`tick", "'back`tick'")]
    [InlineData("@splat", "'@splat'")]
    [InlineData("caf\u00e9", "'caf\u00e9'")]
    [InlineData("", "''")]
    public void A_name_of_safe_characters_is_bare_and_any_other_is_in_single_quotes(string name, string expected) =>
        Assert.Equal(expected, ShellWord.Quote(name));

    [Theory]
    [InlineData("it's")]
    [InlineData("it\u2019s")]
    [InlineData("two\nlines")]
    [InlineData("carriage\rreturn")]
    [InlineData("tab\there")]
    [InlineData("escape\u001b[31m")]
    [InlineData("right\u202eleft")]
    [InlineData("line\u2028separator")]
    public void A_name_no_quoting_carries_safely_gets_no_quoting(string name) => Assert.Null(ShellWord.Quote(name));

    [Fact]
    public void Ids_and_numbers_are_printed_as_they_are()
    {
        var id = Guid.Parse("84ae7ab4-363a-4328-b80c-81c5f6495764");

        Assert.Equal("protostar projects link 84ae7ab4-363a-4328-b80c-81c5f6495764 --version 3", ShellWord.Line($"protostar projects link {id} --version {3}"));
    }

    [Fact]
    public void A_list_is_quoted_word_by_word()
    {
        string[] items = ["skill:notes", "agent:two words"];

        Assert.Equal("protostar clusters add laptop skill:notes 'agent:two words'", ShellWord.Line($"protostar clusters add {"laptop"} {items}"));
    }

    [Fact]
    public void A_command_with_a_name_no_quoting_carries_is_said_in_words_that_cannot_run()
    {
        var name = "it's";

        Assert.Null(ShellWord.Line($"protostar skills push {name} --force"));
        var words = ShellWord.Inline($"protostar skills push {name} --force");
        Assert.Equal("the `skills push` command with `NAME --force`, typing the name for NAME by hand (a quote or control character in it means no command is printed to paste)", words);
        Assert.DoesNotContain("protostar", words);
        Assert.DoesNotContain(name, words);
    }

    [Fact]
    public void Words_keep_what_tells_two_commands_apart_and_quote_the_names_that_can_be()
    {
        string[] skill = ["skill:it's"], agent = ["agent:it's", "two words", "NEW-NAME"];

        Assert.Equal(
            "the `clusters add` command with `laptop skill:NAME`, typing the name for NAME by hand (a quote or control character in it means no command is printed to paste)",
            ShellWord.Inline($"protostar clusters add {"laptop"} {skill}"));
        Assert.StartsWith("the `clusters add` command with `laptop agent:NAME 'two words' NEW-NAME`", ShellWord.Inline($"protostar clusters add {"laptop"} {agent}"));
        Assert.StartsWith("the `agents rename` command with `NAME1 NAME2`, typing the names for NAME1 and NAME2 by hand", ShellWord.Inline($"protostar agents rename {"it's"} {"two\nlines"}"));
    }

    [Fact]
    public void A_command_whose_names_quote_is_in_backticks() =>
        Assert.Equal("`protostar agents rename 'old name' new`", ShellWord.Inline($"protostar agents rename {"old name"} {"new"}"));

    // The real thing: each printed word, run by the shell as pasted, reaches the command unchanged. A shell that is not
    // installed is passed over; CI's Ubuntu and Windows runners both have PowerShell, and Ubuntu has bash.
    [Theory]
    [MemberData(nameof(Awkward))]
    public void Bash_passes_the_quoted_name_through_unchanged(string name)
    {
        if (OperatingSystem.IsWindows() || Find("bash") is not { } bash)
            return;

        Assert.Equal(name, Run(bash, "-c", $"printf '%s' {ShellWord.Quote(name)}"));
    }

    [Theory]
    [MemberData(nameof(Awkward))]
    public void PowerShell_passes_the_quoted_name_through_unchanged(string name)
    {
        if (Find("pwsh") is not { } pwsh)
            return;

        Assert.Equal(name, Run(pwsh, "-NoProfile", "-NonInteractive", "-Command", $"& {{ [Console]::Out.Write($args[0]) }} {ShellWord.Quote(name)}"));
    }

    private static string Run(string shell, params string[] arguments)
    {
        var start = new ProcessStartInfo(shell) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(30)), $"{shell} did not finish");
        Assert.True(process.ExitCode == 0, errors.Result);
        return output.Result;
    }

    private static string? Find(string command) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(dir => new[] { Path.Combine(dir, command), Path.Combine(dir, command + ".exe") })
            .FirstOrDefault(File.Exists);
}
