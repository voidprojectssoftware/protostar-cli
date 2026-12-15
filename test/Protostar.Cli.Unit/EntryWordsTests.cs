using System.Text.Json.Nodes;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Setup;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The settings preview and backups in words (cli#353, council wave 6): each entry by its name, its value summarised, nothing hidden.</summary>
public sealed class EntryWordsTests
{
    // The entries of the council's old-laptop, as the registry sends them (council/logs/wave6-proof.log).
    private static readonly string[] OldLaptop =
    [
        """{"key":"file/CLAUDE.md","kind":"file","sha256":"08AF47F32A19AAAA","size":494}""",
        """{"key":"file/statusline.sh","kind":"file","sha256":"DE98FCB92537AAAA","size":284,"executable":true}""",
        """{"key":"mcp/linear","kind":"mcp-server","value":{"url":"https://mcp.linear.app/mcp","type":"http"}}""",
        """{"key":"mcp/postgres-staging","kind":"mcp-server","value":{"env":{"DATABASE_URL":{"heldBack":true}},"args":["mcp-server-postgres"],"type":"stdio","command":"uvx"}}""",
        """{"key":"settings/$schema","kind":"setting","value":"https://json.schemastore.org/claude-code-settings.json"}""",
        """{"key":"settings/cleanupPeriodDays","kind":"setting","value":99999}""",
        """{"key":"settings/model","kind":"setting","value":"opus"}""",
        """{"key":"settings/permissions","kind":"setting","value":{"deny":["Bash(git push --force:*)","Read(./.env)","Read(./.env.*)"],"allow":["Bash(pnpm test:*)","Bash(pnpm lint)","Bash(uv run pytest:*)","Bash(git status)","Bash(git diff:*)","Bash(git log:*)","Read(~/notes/**)"],"defaultMode":"default"}}""",
        """{"key":"settings/statusLine","kind":"setting","value":{"type":"command","command":"~/.claude/statusline.sh"}}""",
    ];

    [Theory]
    [InlineData("""{"key":"settings/model","kind":"setting","value":"opus"}""", "model", "opus")]
    [InlineData("""{"key":"settings/cleanupPeriodDays","kind":"setting","value":99999}""", "cleanupPeriodDays", "99999")]
    [InlineData("""{"key":"settings/permissions","kind":"setting","value":{"deny":["a","b","c"],"allow":["d","e","f","g","h","i","j"],"defaultMode":"default"}}""", "permissions", "7 allow, 3 deny")]
    [InlineData("""{"key":"settings/permissions","kind":"setting","value":{"allow":["a"],"ask":["b"],"defaultMode":"acceptEdits"}}""", "permissions", "1 allow, 1 ask, mode acceptEdits")]
    [InlineData("""{"key":"settings/statusLine","kind":"setting","value":{"type":"command","command":"~/.claude/statusline.sh"}}""", "status line", "~/.claude/statusline.sh")]
    [InlineData("""{"key":"settings/apiKeyHelper","kind":"setting","value":{"heldBack":true,"secretType":"api-key"}}""", "API key helper", "held back")]
    [InlineData("""{"key":"mcp/linear","kind":"mcp-server","value":{"url":"https://mcp.linear.app/mcp","type":"http"}}""", "MCP server linear", "http, https://mcp.linear.app/mcp")]
    [InlineData("""{"key":"mcp/postgres","kind":"mcp-server","value":{"env":{"DATABASE_URL":{"heldBack":true}},"args":["mcp-server-postgres"],"command":"uvx"}}""", "MCP server postgres", "stdio, uvx mcp-server-postgres")]
    [InlineData("""{"key":"mcp/8afcf083-5ad4-49d9-b890-be6c8b2e647e/db","kind":"mcp-server","value":{"type":"sse","url":"http://localhost:9000"}}""", "MCP server db (project 8afcf083)", "sse, http://localhost:9000")]
    [InlineData("""{"key":"file/CLAUDE.md","kind":"file","sha256":"08AF47F32A19AAAA","size":494}""", "CLAUDE.md", "494 bytes")]
    [InlineData("""{"key":"file/statusline.sh","kind":"file","sha256":"DE98FCB92537AAAA","size":284,"executable":true}""", "statusline.sh", "284 bytes, executable")]
    [InlineData("""{"key":"file/deploy.sh","kind":"file","heldBack":true,"secretType":"aws-access-key"}""", "deploy.sh", "held back (aws-access-key)")]
    [InlineData("""{"key":"hooks/PreToolUse/Bash","kind":"hook","value":[{"type":"command","command":"~/bin/check.sh"}]}""", "hook PreToolUse (Bash)", "~/bin/check.sh")]
    [InlineData("""{"key":"hooks/Stop/","kind":"hook","value":[{"type":"command","command":"a"},{"type":"command","command":"b"}]}""", "hook Stop", "2 hooks")]
    [InlineData("""{"key":"marketplace/tools","kind":"marketplace","value":{"source":"github","repo":"acme/tools"}}""", "marketplace tools", "github acme/tools")]
    [InlineData("""{"key":"plugin/lint@tools","kind":"plugin","value":{"version":"1.4.0"}}""", "plugin lint@tools", "version 1.4.0")]
    [InlineData("""{"key":"settings/env/PNPM_HOME","kind":"env","heldBack":true}""", "env PNPM_HOME", "held back")]
    public void Each_kind_of_entry_has_a_name_and_a_value_in_words(string json, string name, string value)
    {
        var entry = JsonNode.Parse(json)!.AsObject();

        Assert.Equal(name, EntryWords.Name(entry["key"]!.GetValue<string>()));
        Assert.Equal(value, EntryWords.Value(entry));
    }

    [Fact]
    public void A_long_value_is_cut_at_its_end()
    {
        var entry = JsonNode.Parse($$$"""{"key":"settings/statusLine","kind":"setting","value":{"command":"{{{new string('x', 100)}}}"}}""")!.AsObject();

        var words = EntryWords.Value(entry)!;
        Assert.Equal(60, words.Length);
        Assert.EndsWith("…", words);
    }

    [Theory]
    [InlineData("settings/env/PNPM_HOME", "PNPM_HOME", "env")]
    [InlineData("mcp/postgres-staging/env/DATABASE_URL", "DATABASE_URL", "MCP server postgres-staging")]
    [InlineData("mcp/linear/headers/Authorization", "Authorization", "header of MCP server linear")]
    public void A_held_back_value_is_still_named_with_where_it_goes(string key, string name, string where) =>
        Assert.Equal((name, where), EntryWords.Secret(key));

    [Fact]
    public void The_preview_gives_every_entry_a_line_in_words_plain_and_styled()
    {
        var plan = Plan(OldLaptop, missing: ["mcp/postgres-staging/env/DATABASE_URL", "settings/env/PNPM_HOME"]);

        var plain = ConfigurationPresenter.PlanView(plan, force: false).Lines(decorated: false, glyphs: true).Select(Markup.Remove).ToList();
        var styled = ConfigurationPresenter.PlanView(plan, force: false).Lines(decorated: true, glyphs: true);

        Assert.Equal(
        [
            "This pulls old-laptop (linux, version 1) onto this machine (linux).",
            "  To add",
            "    CLAUDE.md                    494 bytes",
            "    statusline.sh                284 bytes, executable",
            "    MCP server linear            http, https://mcp.linear.app/mcp",
            "    MCP server postgres-staging  stdio, uvx mcp-server-postgres",
            "      written without DATABASE_URL, which this machine has no value for",
            "    $schema                      https://json.schemastore.org/claude-code-settings.json",
            "    cleanupPeriodDays            99999",
            "    model                        opus",
            "    permissions                  7 allow, 3 deny",
            "    status line                  ~/.claude/statusline.sh",
            "  Secret values old-laptop has and this machine does not (the registry never holds them)",
            "    DATABASE_URL                 MCP server postgres-staging",
            "    PNPM_HOME                    env",
            "  Set them here with `protostar configs secrets`.",
            "  9 to add.",
        ], plain);
        // Nothing hidden: one line per entry written (above), and no raw JSON.
        Assert.DoesNotContain(plain, l => l.Contains('{', StringComparison.Ordinal));
        // Styled: the same words after the rail, each value muted.
        Assert.Equal(plain.Skip(1).Select(l => l[2..]), styled.Skip(1).Select(l => Markup.Remove(l)[2..]));
        Assert.Contains($"[{Theme.Muted}]│[/]   model                        [{Theme.Muted}]opus[/]", styled);
        Assert.Contains($"[{Theme.Muted}]│[/]   permissions                  [{Theme.Muted}]7 allow, 3 deny[/]", styled);
    }

    [Fact]
    public void With_verbose_the_preview_shows_each_key_and_its_value_in_full()
    {
        var plan = Plan(OldLaptop, missing: ["settings/env/PNPM_HOME"]);

        var lines = ConfigurationPresenter.PlanView(plan, force: false, verbose: true).Lines(decorated: false, glyphs: true).Select(Markup.Remove).ToList();

        Assert.Contains(lines, l => l.StartsWith("    settings/permissions", StringComparison.Ordinal) && l.Contains("""{"deny":["Bash(git push --force:*)",""", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("    file/CLAUDE.md", StringComparison.Ordinal) && l.EndsWith("494 bytes, sha256 08AF47F32A19", StringComparison.Ordinal));
        Assert.Contains("    settings/env/PNPM_HOME", lines);
    }

    [Fact]
    public void A_change_shows_both_sides_in_words()
    {
        var here = JsonNode.Parse("""{"key":"settings/model","kind":"setting","value":"sonnet"}""")!.AsObject();
        var there = JsonNode.Parse("""{"key":"settings/model","kind":"setting","value":"opus"}""")!.AsObject();
        var plan = Plan([], items: [new ApplyItem("settings/model", "setting", ApplyStep.Change, here, there, null, [], [], null, new ConfigurationWrite("settings/model", "setting", JsonValue.Create("opus")))]);

        var lines = ConfigurationPresenter.PlanView(plan, force: false).Lines(decorated: false, glyphs: true).Select(Markup.Remove).ToList();

        Assert.Equal(["  To change", "    model", "      this machine  sonnet", "      old-laptop    opus"], lines.Skip(1).Take(4));
    }

    [Fact]
    public void What_a_backup_changed_is_said_in_a_few_words()
    {
        var before = JsonNode.Parse("""{"key":"settings/permissions","kind":"setting","value":{"allow":["a","b"],"deny":["c"]}}""")!.AsObject();
        var after = JsonNode.Parse("""{"key":"settings/permissions","kind":"setting","value":{"allow":["a","d"],"deny":["c"]}}""")!.AsObject();
        ConfigDiffEntry Entry(string key, string change, JsonObject? left = null, JsonObject? right = null) => new(key, "setting", change, left, right, null, []);

        Assert.Equal("model and 2 permission rules", EntryWords.Changes([Entry("settings/permissions", "changed", before, after), Entry("settings/model", "changed")]));
        Assert.Equal("CLAUDE.md", EntryWords.Changes([Entry("file/CLAUDE.md", "changed")]));
        Assert.Equal("3 settings, 1 MCP server and 1 file",
            EntryWords.Changes([Entry("file/CLAUDE.md", "changed"), Entry("mcp/a", "only-right"), Entry("settings/model", "changed"), Entry("settings/x", "only-left"), Entry("settings/y", "changed")]));
        Assert.Null(EntryWords.Changes([]));

        var push = new ConfigPush(true, true, 2, 9, [], [], new MachineInfo(Guid.Empty, "here", "linux"), [])
        {
            Changes = [Entry("settings/permissions", "changed", before, after), Entry("settings/model", "changed")],
        };
        Assert.Equal("Backed up this machine's Claude Code setup as version 2: model and 2 permission rules changed since version 1.", SetupPresenter.BackedUp(push));
        Assert.Equal("Backed up this machine's Claude Code setup as version 2: its settings changed since version 1.", SetupPresenter.BackedUp(push with { Changes = null }));
    }

    // Jun "had no idea what s meant until I scrolled up": every answer's meaning is on the question line itself.
    [Fact]
    public void The_question_says_what_each_answer_means_on_its_own_line()
    {
        var output = new StringWriter();
        var inner = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.Yes,
        });
        inner.Profile.Width = 160;
        var view = ConfigurationPresenter.PlanView(Plan(OldLaptop), force: false);
        PlanAnswer answer;
        using (Terminal.AssumeTerminal())
        using (FlowConsole.Capture(new Answering(inner, 's')))
            answer = view.Ask(SetupPresenter.OfferQuestion("old-laptop"), also: "s");

        Assert.Equal(PlanAnswer.Also, answer);
        var question = output.ToString().Replace("\r", "").Split('\n').Single(l => l.Contains("Go ahead?", StringComparison.Ordinal));
        Assert.Matches(@"Go ahead\? y yes( · |, )s also bring old-laptop's settings( · |, )n stop \[y/s/n\] \(y\): s", question);
    }

    private static PullPlan Plan(string[] added, IReadOnlyList<string>? missing = null, IReadOnlyList<ApplyItem>? items = null)
    {
        var entries = added.Select(j => JsonNode.Parse(j)!.AsObject()).ToList();
        items ??= [.. entries.Select(e =>
        {
            var key = e["key"]!.GetValue<string>();
            var lacks = (missing ?? []).Where(m => m.StartsWith(key + "/", StringComparison.Ordinal)).ToList();
            return new ApplyItem(key, e["kind"]!.GetValue<string>(), ApplyStep.Add, null, e, null, [], lacks, null, new ConfigurationWrite(key, e["kind"]!.GetValue<string>(), e["value"]?.DeepClone()));
        })];
        return new PullPlan(
            new PullSource("old-laptop", "linux", $"machine:{Guid.Empty:D}", "protostar configs pull --machine old-laptop --force"),
            1, new ConfigDiffSide(Guid.Empty, "here", "linux", null), items, missing ?? [], Equal: 0)
        {
            Registry = new Uri("https://registry.test"),
            Location = new HarnessLocation("/home/x/.claude", "/home/x/.claude/settings.json"),
            Home = "/home/x",
            Harness = null!,
            SourceEntries = new Dictionary<string, JsonObject>(),
            HereEntries = new Dictionary<string, JsonObject>(),
        };
    }
}
