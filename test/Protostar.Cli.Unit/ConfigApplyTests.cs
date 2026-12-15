using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// Tests for <see cref="ConfigApply"/>: how <c>configs pull</c> turns the registry's diff, this machine's ledger and its own
/// files into what it writes. The registry's classification is taken as given; these test only the machine's rules.
/// </summary>
public sealed class ConfigApplyTests
{
    private const string Home = "/home/bob";

    private static JsonObject Setting(string key, JsonNode? value) => new() { ["key"] = key, ["kind"] = "setting", ["value"] = value };

    private static JsonObject Mcp(string key, JsonNode value) => new() { ["key"] = key, ["kind"] = "mcp-server", ["value"] = value };

    private static JsonObject File(string key, string text, bool executable = false)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var entry = new JsonObject
        {
            ["key"] = key, ["kind"] = "file", ["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(),
            ["size"] = bytes.Length, ["content"] = Convert.ToBase64String(bytes),
        };
        if (executable)
            entry["executable"] = true;
        return entry;
    }

    private static ConfigDiffEntry Diff(string change, JsonObject? here, JsonObject? there, params string[] rightFlags) =>
        new((here ?? there)!["key"]!.GetValue<string>(), (here ?? there)!["kind"]!.GetValue<string>(), change, here, there, null,
            [.. rightFlags.Select(f => new ConfigDiffMark("right", f)), new ConfigDiffMark("left", "ignored: about this machine's value")]);

    private static ConfigDiff Of(params ConfigDiffEntry[] entries) =>
        new("claude-code", new ConfigDiffSide(Guid.NewGuid(), "desktop", "windows", null), new ConfigDiffSide(Guid.NewGuid(), "laptop", "linux", 3), 0, entries);

    private static Dictionary<string, JsonObject> ByKey(params JsonObject[] entries) => entries.ToDictionary(e => e["key"]!.GetValue<string>(), e => e);

    private static ApplyItems Plan(
        ConfigDiff diff, JsonObject[] source, JsonObject[] here, ConfigLedgerSource? ledger = null, params HarnessConfigurationEntry[] raw) =>
        ConfigApply.Plan(diff, ByKey(source), ByKey(here), raw.ToDictionary(r => r.Key, r => r), ledger, Home, "laptop");

    private static ConfigLedgerSource Ledger(params (string Key, JsonObject Local, JsonObject Source, bool Written)[] entries) =>
        new("laptop", 2, DateTimeOffset.UnixEpoch, entries.ToDictionary(e => e.Key, e => new ConfigLedgerEntry(ConfigApply.EntryHash(e.Local), ConfigApply.EntryHash(e.Source), e.Written)));

    [Fact]
    public void Never_pulled_adds_and_changes_and_removes_nothing()
    {
        var model = Setting("settings/model", "opus");
        var hook = new JsonObject { ["key"] = "hooks/PostToolUse/Edit", ["kind"] = "hook", ["value"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = "~/.claude/hooks/format.sh \"$1\"" }) };
        var mine = Setting("settings/model", "haiku");
        var extra = Setting("settings/theme", "dark");

        var plan = Plan(Of(Diff("only-right", null, hook), Diff("changed", mine, model), Diff("only-left", extra, null)), [model, hook], [mine, extra]);

        Assert.Equal(["hooks/PostToolUse/Edit", "settings/model"], plan.Items.Select(i => i.Key));
        var add = plan.Items[0];
        Assert.Equal(ApplyStep.Add, add.Step);
        Assert.Equal("~/.claude/hooks/format.sh \"$1\"", add.Write!.Value![0]!["command"]!.GetValue<string>());
        Assert.Equal(ApplyStep.Change, plan.Items[1].Step);
        Assert.Equal("opus", plan.Items[1].Write!.Value!.GetValue<string>());
    }

    [Fact]
    public void An_entry_a_pull_wrote_and_this_machine_left_alone_is_removed_when_the_source_drops_it()
    {
        var wrote = Setting("settings/theme", "dark");
        var kept = Setting("settings/editor", "vim");
        var mine = Setting("settings/font", "mono");
        var ledger = Ledger(("settings/theme", wrote, wrote, true), ("settings/editor", Setting("settings/editor", "nano"), Setting("settings/editor", "nano"), true), ("settings/font", mine, mine, false));

        var plan = Plan(Of(Diff("only-left", wrote, null), Diff("only-left", kept, null), Diff("only-left", mine, null)), [], [wrote, kept, mine], ledger);

        var removed = Assert.Single(plan.Items);
        Assert.Equal("settings/theme", removed.Key);
        Assert.Equal(ApplyStep.Remove, removed.Step);
        Assert.True(removed.Write!.Remove);
    }

    [Fact]
    public void A_change_here_since_the_last_pull_is_a_conflict_when_the_source_changed_too_and_kept_when_it_did_not()
    {
        var before = Setting("settings/model", "opus");
        var mine = Setting("settings/model", "haiku");
        var theirsChanged = Setting("settings/model", "sonnet");
        var ledger = Ledger(("settings/model", before, before, true));

        var conflict = Assert.Single(Plan(Of(Diff("changed", mine, theirsChanged)), [theirsChanged], [mine], ledger).Items);
        var kept = Assert.Single(Plan(Of(Diff("changed", mine, before)), [before], [mine], ledger).Items);
        var plain = Assert.Single(Plan(Of(Diff("changed", before, theirsChanged)), [theirsChanged], [before], ledger).Items);

        Assert.Equal(ApplyStep.Conflict, conflict.Step);
        Assert.NotNull(conflict.Write);
        Assert.Equal(ApplyStep.KeptHere, kept.Step);
        Assert.Null(kept.Write);
        Assert.Equal(ApplyStep.Change, plain.Step);
    }

    [Fact]
    public void An_entry_removed_here_since_the_last_pull_is_not_brought_back_unless_the_source_changed_it()
    {
        var before = Setting("settings/theme", "dark");
        var changed = Setting("settings/theme", "light");
        var ledger = Ledger(("settings/theme", before, before, true));

        Assert.Equal(ApplyStep.KeptHere, Assert.Single(Plan(Of(Diff("only-right", null, before)), [before], [], ledger).Items).Step);
        Assert.Equal(ApplyStep.Conflict, Assert.Single(Plan(Of(Diff("only-right", null, changed)), [changed], [], ledger).Items).Step);
    }

    [Fact]
    public void Secrets_come_from_this_machine_and_a_missing_one_is_listed_never_filled_from_the_registry()
    {
        var theirs = Mcp("mcp/github", new JsonObject
        {
            ["command"] = "npx", ["args"] = new JsonArray("~/servers/gh"),
            ["env"] = new JsonObject { ["GITHUB_TOKEN"] = new JsonObject { ["heldBack"] = true }, ["OTHER"] = new JsonObject { ["heldBack"] = true } },
        });
        var mine = Mcp("mcp/github", new JsonObject { ["command"] = "node", ["env"] = new JsonObject { ["GITHUB_TOKEN"] = new JsonObject { ["heldBack"] = true } } });
        var raw = new HarnessConfigurationEntry("mcp/github", "mcp-server", new JsonObject { ["command"] = "node", ["env"] = new JsonObject { ["GITHUB_TOKEN"] = "mine-123" } });
        var env = new JsonObject { ["key"] = "settings/env/EDITOR", ["kind"] = "env", ["heldBack"] = true };

        var plan = Plan(Of(Diff("changed", mine, theirs), Diff("only-right", null, env)), [theirs, env], [mine], null, raw);

        var item = Assert.Single(plan.Items);
        var written = item.Write!.Value!.AsObject();
        Assert.Equal("mine-123", written["env"]!["GITHUB_TOKEN"]!.GetValue<string>());
        Assert.False(written["env"]!.AsObject().ContainsKey("OTHER"));
        Assert.Equal("/home/bob/servers/gh", written["args"]![0]!.GetValue<string>());
        Assert.Equal(ConfigApply.SecretPlaceholder, item.Write.Shown!["env"]!["GITHUB_TOKEN"]!.GetValue<string>());
        Assert.Same(raw.Value, item.Write.Previous);
        Assert.Equal(["mcp/github/env/OTHER"], item.MissingSecrets);
        Assert.Equal(["mcp/github/env/OTHER", "settings/env/EDITOR"], plan.MissingSecrets.Order());
    }

    [Fact]
    public void A_secret_this_machine_has_and_the_source_does_not_name_is_kept()
    {
        var theirs = Mcp("mcp/notes", new JsonObject { ["command"] = "notes", ["args"] = new JsonArray("--new"), ["env"] = new JsonObject() });
        var mine = Mcp("mcp/notes", new JsonObject { ["command"] = "notes", ["env"] = new JsonObject { ["KEY"] = new JsonObject { ["heldBack"] = true } } });
        var raw = new HarnessConfigurationEntry("mcp/notes", "mcp-server", new JsonObject { ["command"] = "notes", ["env"] = new JsonObject { ["KEY"] = "mine-1" } });

        var item = Assert.Single(Plan(Of(Diff("changed", mine, theirs)), [theirs], [mine], null, raw).Items);

        Assert.Equal("mine-1", item.Write!.Value!["env"]!["KEY"]!.GetValue<string>());
        Assert.Equal("--new", item.Write.Value["args"]![0]!.GetValue<string>());
        Assert.Equal(ConfigApply.SecretPlaceholder, item.Write.Shown!["env"]!["KEY"]!.GetValue<string>());
    }

    [Fact]
    public void A_difference_that_is_only_a_secret_this_machine_keeps_writes_nothing()
    {
        var theirs = Mcp("mcp/notes", new JsonObject { ["command"] = "notes", ["env"] = new JsonObject() });
        var mine = Mcp("mcp/notes", new JsonObject { ["command"] = "notes", ["env"] = new JsonObject { ["KEY"] = new JsonObject { ["heldBack"] = true } } });
        var raw = new HarnessConfigurationEntry("mcp/notes", "mcp-server", new JsonObject { ["command"] = "notes", ["env"] = new JsonObject { ["KEY"] = "mine-1" } });

        Assert.Empty(Plan(Of(Diff("changed", mine, theirs)), [theirs], [mine], null, raw).Items);
    }

    [Fact]
    public void An_entry_written_without_a_missing_secret_is_not_written_again_while_neither_side_changes()
    {
        var theirs = Mcp("mcp/notes", new JsonObject { ["command"] = "notes", ["env"] = new JsonObject { ["KEY"] = new JsonObject { ["heldBack"] = true } } });
        var mine = Mcp("mcp/notes", new JsonObject { ["command"] = "notes", ["env"] = new JsonObject() });
        var ledger = Ledger(("mcp/notes", mine, theirs, true));

        var plan = Plan(Of(Diff("changed", mine, theirs)), [theirs], [mine], ledger, new HarnessConfigurationEntry("mcp/notes", "mcp-server", mine["value"]!.DeepClone()));

        Assert.Empty(plan.Items);
        Assert.Equal(["mcp/notes/env/KEY"], plan.MissingSecrets);
    }

    [Fact]
    public void A_held_back_file_a_redacted_value_and_an_unfillable_secret_are_not_written()
    {
        var heldFile = new JsonObject { ["key"] = "file/hooks/deploy.sh", ["kind"] = "file", ["heldBack"] = true, ["secretType"] = "github-token" };
        var redacted = Setting("settings/apiUrl", "https://x.invalid/?token=[redacted:token]");
        var held = Setting("settings/apiKeyHelper", new JsonObject { ["heldBack"] = true, ["secretType"] = "github-token" });

        var plan = Plan(Of(Diff("only-right", null, heldFile), Diff("only-right", null, redacted), Diff("only-right", null, held)), [heldFile, redacted, held], []);

        Assert.All(plan.Items, i => Assert.Equal(ApplyStep.NotWritten, i.Step));
        Assert.All(plan.Items, i => Assert.Null(i.Write));
    }

    [Fact]
    public void Markdown_is_written_as_stored_and_a_script_gets_this_machines_home_and_its_executable_bit()
    {
        var md = File("file/CLAUDE.md", "See ~/notes for more.\n");
        var script = File("file/hooks/format.sh", "#!/bin/sh\n~/bin/prettier \"$1\"\n", executable: true);

        var plan = Plan(Of(Diff("only-right", null, md), Diff("only-right", null, script)), [md, script], []);

        Assert.Equal("See ~/notes for more.\n", Encoding.UTF8.GetString(plan.Items[0].Write!.Content!));
        Assert.Equal("#!/bin/sh\n/home/bob/bin/prettier \"$1\"\n", Encoding.UTF8.GetString(plan.Items[1].Write!.Content!));
        Assert.True(plan.Items[1].Write!.Executable);
    }

    [Fact]
    public void Only_the_sources_machine_specific_marks_flag_an_entry()
    {
        var server = Mcp("mcp/db", new JsonObject { ["command"] = "/opt/db/bin/db-mcp" });

        var item = Assert.Single(Plan(Of(Diff("only-right", null, server, "a path outside the home folder: /opt/db/bin/db-mcp")), [server], []).Items);

        Assert.Equal(["a path outside the home folder: /opt/db/bin/db-mcp"], item.Flags);
    }

    [Fact]
    public void A_setting_keeps_home_as_tilde_from_one_home_to_another_and_back_while_a_server_gets_this_machines_home()
    {
        // Alice's machine stores her home as ~ (council wave 5: Priya's ~/ paths came back absolute).
        var alice = new HarnessConfiguration("/home/alice",
        [
            new("settings/permissions", "setting", new JsonObject { ["allow"] = new JsonArray("Read(/home/alice/notes/**)", "Read(~/docs/**)", "Read(/srv/shared/**)") }),
            new("settings/statusLine", "setting", new JsonObject { ["type"] = "command", ["command"] = "/home/alice/.claude/statusline.sh" }),
            new("hooks/Stop/", "hook", new JsonArray(new JsonObject { ["type"] = "command", ["command"] = "~\\.claude\\stop.ps1" })),
            new("mcp/files", "mcp-server", new JsonObject { ["command"] = "npx", ["args"] = new JsonArray("/home/alice/notes") }),
        ], []);
        var stored = ConfigApply.Entries(JsonNode.Parse(ConfigurationDocument.Build("claude-code", alice, ignoreCase: false).Json)!.AsObject());
        Assert.Equal("Read(~/notes/**)", stored["settings/permissions"]["value"]!["allow"]![0]!.GetValue<string>());

        // Bob's machine, another home: settings and hooks keep ~/ as stored, a server's argument gets Bob's home.
        var plan = Plan(Of([.. stored.Values.Select(e => Diff("only-right", null, e))]), [.. stored.Values], []);
        var written = plan.Items.ToDictionary(i => i.Key, i => i.Write!.Value!);
        Assert.Equal(["Read(~/notes/**)", "Read(~/docs/**)", "Read(/srv/shared/**)"], written["settings/permissions"]["allow"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("~/.claude/statusline.sh", written["settings/statusLine"]["command"]!.GetValue<string>());
        Assert.Equal("/home/bob\\.claude\\stop.ps1", written["hooks/Stop/"][0]!["command"]!.GetValue<string>());
        Assert.Equal("/home/bob/notes", written["mcp/files"]["args"]![0]!.GetValue<string>());

        // Read back on Bob's machine, every entry is what Alice's stored: nothing differs and the next pull writes nothing.
        var bob = new HarnessConfiguration(Home, [.. plan.Items.Select(i => new HarnessConfigurationEntry(i.Key, i.Kind, i.Write!.Value!.DeepClone()))], []);
        var back = ConfigApply.Entries(JsonNode.Parse(ConfigurationDocument.Build("claude-code", bob, ignoreCase: false).Json)!.AsObject());
        Assert.All(stored.Keys, key => Assert.Equal(ConfigApply.EntryHash(stored[key]), ConfigApply.EntryHash(back[key])));
        Assert.Empty(Plan(Of([.. stored.Values.Select(e => Diff("changed", back[e["key"]!.GetValue<string>()], e))]), [.. stored.Values], [.. back.Values]).Items);
    }

    [Fact]
    public void An_absolute_path_this_machine_wrote_before_still_counts_as_the_same_as_the_sources_tilde()
    {
        var theirs = Setting("settings/statusLine", new JsonObject { ["command"] = "~/.claude/statusline.sh" });
        var mine = new HarnessConfigurationEntry("settings/statusLine", "setting", new JsonObject { ["command"] = "/home/bob/.claude/statusline.sh" });
        var here = ConfigApply.Entries(JsonNode.Parse(ConfigurationDocument.Build("claude-code", new HarnessConfiguration(Home, [mine], []), ignoreCase: false).Json)!.AsObject());

        Assert.Empty(Plan(Of(Diff("changed", here["settings/statusLine"], theirs)), [theirs], [.. here.Values]).Items);
    }

    [Theory]
    [InlineData("~/.claude/x.sh", "/home/bob/.claude/x.sh")]
    [InlineData("~\\.claude\\x.ps1", "/home/bob\\.claude\\x.ps1")]
    [InlineData("bash ~/x.sh --out=~/y", "bash /home/bob/x.sh --out=/home/bob/y")]
    [InlineData("~", "/home/bob")]
    [InlineData("a~/x", "a~/x")]
    [InlineData("~user/x", "~user/x")]
    public void Home_is_expanded_only_where_a_path_starts(string text, string expanded) =>
        Assert.Equal(expanded, ConfigApply.ExpandHome(text, Home));

    [Fact]
    public void Entry_hashes_ignore_file_bytes_hash_case_and_which_pattern_held_a_value_back()
    {
        var a = File("file/x.sh", "echo\n");
        var b = a.DeepClone().AsObject();
        b.Remove("content");
        b["sha256"] = b["sha256"]!.GetValue<string>().ToUpperInvariant();
        b["executable"] = false;
        var heldA = Setting("settings/k", new JsonObject { ["heldBack"] = true, ["secretType"] = "github-token" });
        var heldB = Setting("settings/k", new JsonObject { ["heldBack"] = true });

        Assert.Equal(ConfigApply.EntryHash(a), ConfigApply.EntryHash(b));
        Assert.Equal(ConfigApply.EntryHash(heldA), ConfigApply.EntryHash(heldB));
        Assert.NotEqual(ConfigApply.EntryHash(a), ConfigApply.EntryHash(File("file/x.sh", "echo\n", executable: true)));
    }

    [Fact]
    public void The_ledger_records_what_was_written_and_what_was_the_same_and_keeps_what_was_left_alone()
    {
        var wrote = Setting("settings/model", "opus");
        var same = Setting("settings/theme", "dark");
        var skipped = Setting("settings/editor", "vim");
        var gone = Setting("settings/old", 1);
        var previous = Ledger(("settings/editor", Setting("settings/editor", "nano"), Setting("settings/editor", "nano"), true), ("settings/old", gone, gone, true));

        var record = ConfigApply.Ledger("laptop", 3, DateTimeOffset.UnixEpoch, ByKey(wrote, same, skipped), ByKey(same, Setting("settings/editor", "emacs")),
            new Dictionary<string, string> { ["settings/model"] = "LOCAL" }, previous);

        Assert.Equal(new ConfigLedgerEntry("LOCAL", ConfigApply.EntryHash(wrote), true), record.Entries["settings/model"]);
        Assert.False(record.Entries["settings/theme"].Written);
        Assert.Equal(previous.Entries["settings/editor"], record.Entries["settings/editor"]);
        Assert.False(record.Entries.ContainsKey("settings/old"));
        Assert.Equal(3, record.Version);
    }
}
