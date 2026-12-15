using System.Text.Json.Nodes;
using Protostar.Cli.Configurations;
using Protostar.Cli.Registry;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary><c>configs diff</c> shows each setting's parts that differ, not JSON (cli#347, council wave 5).</summary>
public sealed class ConfigDiffViewTests
{
    private static JsonObject Setting(string key, JsonNode value) => new() { ["key"] = key, ["kind"] = "setting", ["value"] = value };

    private static ConfigDiffEntry Entry(string change, JsonObject? left, JsonObject? right, params ConfigDiffMark[] marks) =>
        new((left ?? right)!["key"]!.GetValue<string>(), (left ?? right)!["kind"]!.GetValue<string>(), change, left, right, null, marks);

    private static ConfigDiff Sample() => new("claude-code",
        new ConfigDiffSide(Guid.NewGuid(), "old-laptop", "linux", 1), new ConfigDiffSide(Guid.NewGuid(), "vm-dev-01", "linux", null), 4,
        [
            Entry("only-left", Setting("settings/statusLine", new JsonObject { ["type"] = "command", ["command"] = "~/.claude/statusline.sh" }), null),
            Entry("only-left", Setting("settings/includeCoAuthoredBy", false), null),
            Entry("only-left", new JsonObject { ["key"] = "file/statusline.sh", ["kind"] = "file", ["sha256"] = "4BBE8AB49409AAAA", ["size"] = 37, ["executable"] = true }, null),
            Entry("only-right", Setting("settings/env/TOKEN", new JsonObject { ["heldBack"] = true, ["secretType"] = "github-token" }), null),
            Entry("changed", Setting("settings/model", "opus"), Setting("settings/model", "sonnet")),
            Entry("changed",
                Setting("settings/permissions", new JsonObject { ["allow"] = new JsonArray("Read(~/notes/**)", "Bash(ls)"), ["defaultMode"] = "acceptEdits" }),
                Setting("settings/permissions", new JsonObject { ["allow"] = new JsonArray("Bash(ls)", "Bash(npm test)"), ["defaultMode"] = "plan", ["ask"] = new JsonArray("Bash(git push)") }),
                new ConfigDiffMark("left", "a path outside the home folder: /srv")),
        ]);

    [Fact]
    public void Plain_output_names_each_part_that_differs_and_the_side_that_has_it()
    {
        var lines = ConfigurationPresenter.DiffLines(Sample()).Select(Markup.Remove).ToList();

        Assert.Equal(
        [
            "Comparing old-laptop (linux, version 1) with this machine as it is now (vm-dev-01, linux, not stored).",
            "",
            "Only on old-laptop:",
            "  settings/statusLine",
            "    type     command",
            "    command  ~/.claude/statusline.sh",
            "  settings/includeCoAuthoredBy  false",
            "  file/statusline.sh  a file, 37 bytes, executable",
            "",
            "Only on this machine:",
            "  settings/env/TOKEN  held back (github-token)",
            "",
            "Different:",
            "  settings/model",
            "    - opus    on old-laptop",
            "    + sonnet  on this machine",
            "  settings/permissions",
            "    - allow        Read(~/notes/**)  only on old-laptop",
            "    + allow        Bash(npm test)    only on this machine",
            "    - defaultMode  acceptEdits       on old-laptop",
            "    + defaultMode  plan              on this machine",
            "    + ask          Bash(git push)    only on this machine",
            "    machine-specific on old-laptop: a path outside the home folder: /srv",
            "",
            Markup.Remove($"{Theme.Done}3 only on old-laptop, 1 only on this machine, 2 different, 4 the same. 1 tied to its machine."),
        ], lines);
        // No JSON and no file hash: the words carry it.
        Assert.DoesNotContain(lines, l => l.Contains('{') || l.Contains("sha256"));
    }

    [Fact]
    public void Styled_output_colours_the_marks_as_a_line_diff_does_and_mutes_the_sides()
    {
        var lines = ConfigurationPresenter.DiffLines(Sample());

        Assert.Contains($"    [{Theme.Fail}]-[/] allow        Read(~/notes/**)  [{Theme.Muted}]only on old-laptop[/]", lines);
        Assert.Contains($"    [{Theme.Ok}]+[/] sonnet  [{Theme.Muted}]on this machine[/]", lines);
        Assert.Contains($"  file/statusline.sh  [{Theme.Muted}]a file, 37 bytes, executable[/]", lines);
        Assert.Contains($"[{Theme.Accent}]old-laptop[/]", lines[0]);
    }

    [Fact]
    public void A_changed_file_without_a_line_diff_shows_its_size_and_hash_on_each_side()
    {
        JsonObject File(string sha) => new() { ["key"] = "file/run.bin", ["kind"] = "file", ["sha256"] = sha, ["size"] = 10 };
        var diff = new ConfigDiff("claude-code", new ConfigDiffSide(null, null, "linux", null), new ConfigDiffSide(Guid.NewGuid(), "laptop", "linux", 2), 0,
            [Entry("changed", File("AAAAAAAAAAAAFF"), File("BBBBBBBBBBBBFF"))]);

        var lines = ConfigurationPresenter.DiffLines(diff).Select(Markup.Remove).ToList();

        Assert.Contains("    - a file, 10 bytes, sha256 AAAAAAAAAAAA  on this machine", lines);
        Assert.Contains("    + a file, 10 bytes, sha256 BBBBBBBBBBBB  on laptop", lines);
    }

    [Fact]
    public void A_string_that_would_read_as_another_value_is_quoted()
    {
        var diff = new ConfigDiff("claude-code", new ConfigDiffSide(null, null, "linux", null), new ConfigDiffSide(Guid.NewGuid(), "laptop", "linux", 2), 0,
            [Entry("changed", Setting("settings/x", "true"), Setting("settings/x", true))]);

        var lines = ConfigurationPresenter.DiffLines(diff).Select(Markup.Remove).ToList();

        Assert.Contains("    - \"true\"  on this machine", lines);
        Assert.Contains("    + true    on laptop", lines);
    }
}
