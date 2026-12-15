using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>How <c>sessions show</c> draws a conversation: what <see cref="ConversationWriter"/> writes, and how fast.</summary>
public sealed class SessionShowRenderTests
{
    private static readonly ClaudeCodeHarness Harness = new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand());

    private static IAnsiConsole Terminal(TextWriter output, int width)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes, ColorSystem = ColorSystemSupport.EightBit, Out = new AnsiConsoleOutput(output),
            Interactive = InteractionSupport.No,
        });
        console.Profile.Width = width;
        return console;
    }

    [Fact]
    public void A_styled_line_is_written_as_every_other_line_of_markup_is_wrapping_included()
    {
        // Words, runs of spaces long and short, words wider than the line, markup characters, the conversation's own
        // box characters, and (handed to Spectre) characters this does not measure.
        string[] pieces = ["a", "bc", "def", " ", " ", "  ", "[", "]", "/", "│", "▸", "◂", "┌", "└", "·", "é", "\t", "界"];
        string?[] styles = [null, null, "grey", "red", "bold", "bold blue"];
        var random = new Random(112);
        var differ = new List<string>();
        for (var i = 0; i < 3000; i++)
        {
            var width = random.Next(5, 60);
            var spans = new Span[random.Next(1, 5)];
            for (var s = 0; s < spans.Length; s++)
            {
                var text = new StringBuilder();
                for (var n = random.Next(0, 40); n > 0; n--)
                    text.Append(random.Next(12) == 0 ? new string(random.Next(2) == 0 ? ' ' : 'w', random.Next(1, 90)) : pieces[random.Next(pieces.Length - (i % 7 == 0 ? 0 : 3))]);
                spans[s] = new Span(text.ToString(), styles[random.Next(styles.Length)]);
            }

            var spectre = new StringWriter();
            new WholeWordsConsole(Terminal(spectre, width)).MarkupLine(string.Concat(spans.Select(s => s.Style is null ? Markup.Escape(s.Text) : $"[{s.Style}]{Markup.Escape(s.Text)}[/]")));
            var ours = new StringWriter();
            var writer = new ConversationWriter(Terminal(ours, width), ours, plain: false);
            writer.Line(spans);
            writer.Flush();

            // Spectre drops the newline, or adds a blank line, after a line ending in spaces it wrapped away; ours ends in one.
            var expected = spectre.ToString().TrimEnd('\n', '\r') + Environment.NewLine;
            if (ours.ToString() != expected)
                differ.Add($"width {width}: {string.Join(" | ", spans.Select(s => $"{s.Style}:'{s.Text}'"))}\nexpected {expected.Replace("\u001b", "^")}\nactual   {ours.ToString().Replace("\u001b", "^")}");
        }

        Assert.Empty(differ);
    }

    [Fact]
    public void A_path_wider_than_an_80_column_terminal_is_never_split()
    {
        var path = "/home/sofia/source/repos/acme-web/.claude/projects/-home-sofia-source-repos-acme-web/memory/checkout-rounding.md";
        var output = new StringWriter();
        var writer = new ConversationWriter(Terminal(output, 80), output, plain: false);

        writer.Indented([new Span("    ")], [new Span("Read ", "grey"), new Span(path, "grey"), new Span(" and then the test file beside it", "grey")]);
        writer.Line(new Span("Edited "), new Span(path, "bold"), new Span("."));
        writer.Flush();

        var text = System.Text.RegularExpressions.Regex.Replace(output.ToString(), "\u001b\\[[0-9;]*m", "");
        Assert.Equal(2, text.Split('\n').Count(l => l.Contains(path, StringComparison.Ordinal)));
        Assert.Contains(path + ".", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_plain_line_has_no_escape_codes_and_is_not_wrapped()
    {
        var output = new StringWriter();
        var writer = new ConversationWriter(Terminal(new StringWriter(), 10), output, plain: true);

        writer.Line(new Span("│", "grey"), new Span(" "), new Span("a line much longer than ten columns", "bold"));
        writer.Flush();

        Assert.Equal("│ a line much longer than ten columns" + Environment.NewLine, output.ToString());
    }

    [Fact]
    public async Task The_header_shows_one_id_the_key_that_list_and_search_give_and_json_keeps_the_registry_id()
    {
        // Council wave 4: search said 27df036a, and the header led with the registry's id before that key.
        var output = new StringWriter();
        var writer = new ConversationWriter(Terminal(new StringWriter(), 120), output, plain: true);
        var id = Guid.Parse("92ce5737-9b3f-4180-9bbb-09e6c3759562");

        await SessionShowPresenter.RenderAsync(Session(id), Array.Empty<ShownEntry>().ToAsyncEnumerable(), full: false, json: false, writer);

        Assert.Contains(Environment.NewLine + "s" + Environment.NewLine, output.ToString());
        Assert.DoesNotContain(id.ToString(), output.ToString());
        Assert.Equal(id.ToString(), SessionsJson.SessionRecord(Session(id).Detail.Transcript, null)["transcriptId"]?.GetValue<string>());
    }

    [Fact]
    public async Task The_header_says_what_the_store_keeps_when_the_registry_says()
    {
        var output = new StringWriter();
        var writer = new ConversationWriter(Terminal(new StringWriter(), 120), output, plain: true);
        var id = Guid.Parse("92ce5737-9b3f-4180-9bbb-09e6c3759562");
        var opened = Session(id);
        var stored = opened with
        {
            Detail = opened.Detail with { Transcript = opened.Detail.Transcript with { Length = 4 * 1024 * 1024, StoredBytes = 1024 * 1024 } },
        };

        await SessionShowPresenter.RenderAsync(stored, Array.Empty<ShownEntry>().ToAsyncEnumerable(), full: false, json: false, writer);

        Assert.Contains(Environment.NewLine + "s · 4 MB, stored as 1 MB" + Environment.NewLine, output.ToString());
    }

    [Fact]
    public async Task The_header_names_the_machine_by_its_name_now_with_the_system_the_session_came_from()
    {
        var output = new StringWriter();
        var writer = new ConversationWriter(Terminal(new StringWriter(), 120), output, plain: true);
        var opened = Session();
        var from = opened with
        {
            Detail = opened.Detail with
            {
                Transcript = opened.Detail.Transcript with
                {
                    // Renamed since the session was registered: the name now is the one every other command shows (cli#309).
                    MachineName = "alice-laptop",
                    Provenance = new RegistryProvenance(Guid.NewGuid(), "vm-dev-01", "linux", "ubuntu 24.04", "x64", "0.31.0", "claude-code", null, null),
                },
            },
        };

        await SessionShowPresenter.RenderAsync(from, Array.Empty<ShownEntry>().ToAsyncEnumerable(), full: false, json: false, writer);

        Assert.Contains("protostar · alice-laptop (ubuntu 24.04) · claude-code" + Environment.NewLine, output.ToString());
    }

    [Fact]
    public async Task A_session_written_plain_reads_as_the_conversation()
    {
        var output = new StringWriter();
        var writer = new ConversationWriter(Terminal(new StringWriter(), 80), output, plain: true);
        ShownEntry[] entries =
        [
            new("s", 0, new PromptEntry(null, false, "Summarise the [README]")),
            new("s", 0, new ReplyEntry(null, false, "Asking a helper.\r\nIt reads it.")),
            new("s", 0, new ToolCallEntry(null, false, "t1", "Task", "Summarise", Json("""{"description":"Summarise"}"""), new SubagentCall("general-purpose", "Summarise"))),
            new("s", 0, new ToolResultEntry(null, false, "t1", "A demo.", false, "a1")),
            new("s.agent-a1", 1, new SubagentStartEntry("s.agent-a1", "general-purpose", "Summarise", Linked: true)),
            new("s.agent-a1", 1, new PromptEntry(null, true, "Summarise")),
            new("s.agent-a1", 1, new ToolCallEntry(null, true, "t2", "Read", "README.md", Json("""{"file_path":"README.md"}"""), null)),
            new("s.agent-a1", 1, new ToolResultEntry(null, true, "t2", "No such file", true, null)),
            new("s.agent-a1", 1, new SubagentEndEntry("s.agent-a1")),
            new("s", 0, new ReplyEntry(null, false, "It is a demo.")),
        ];

        var exit = await SessionShowPresenter.RenderAsync(Session(), entries.ToAsyncEnumerable(), full: true, json: false, writer);

        Assert.Equal(0, exit);
        Assert.Equal(
            """
            Demo
            protostar · vm · claude-code
            s

            You
              Summarise the [README]

            Assistant
              Asking a helper.
              It reads it.
              ▸ Task subagent general-purpose: Summarise
                  {
                    "description": "Summarise"
                  }
                ◂ result
                  A demo.
            ┌ Subagent general-purpose: Summarise s.agent-a1
            │
            │ Task
            │   Summarise
            │
            │ Assistant
            │   ▸ Read README.md
            │       {
            │         "file_path": "README.md"
            │       }
            │     ◂ error
            │       No such file
            └

            Assistant
              It is a demo.

            """.ReplaceLineEndings(),
            output.ToString());
    }

    [Fact]
    public async Task A_long_path_is_cut_from_the_start_and_full_shows_an_edit_as_the_lines_it_changed()
    {
        const string path = "/home/someone/source/repos/council/testers/2/home/seed/repos/acme-web/src/cart/total.ts";
        ShownEntry[] entries =
        [
            new("s", 0, new ToolCallEntry(null, false, "t1", "Edit", path,
                Json($$"""{"file_path":"{{path}}","old_string":"return sum;\n}","new_string":"return Math.round(sum);\n}"}"""), null)),
            new("s", 0, new ToolCallEntry(null, false, "t2", "Bash", "npm test -- --run src/cart/total.test.ts src/cart/line.test.ts --reporter verbose",
                Json("""{"command":"npm test -- --run src/cart/total.test.ts src/cart/line.test.ts --reporter verbose"}"""), null)),
        ];

        var collapsed = await Plain(entries, full: false);
        var full = await Plain(entries[..1], full: true);

        Assert.Contains("  ▸ Edit .../council/testers/2/home/seed/repos/acme-web/src/cart/total.ts" + Environment.NewLine, collapsed);
        Assert.Contains("  ▸ Bash npm test -- --run src/cart/total.test.ts src/cart/line.test.ts --..." + Environment.NewLine, collapsed);
        Assert.EndsWith(
            Environment.NewLine + "Each tool call is one line. Add --full to see its input and result, an edit as the lines it changed." + Environment.NewLine,
            collapsed);
        Assert.Contains(
            $$"""
              ▸ Edit .../council/testers/2/home/seed/repos/acme-web/src/cart/total.ts
                  {{path}}
                  - return sum;
                  - }
                  + return Math.round(sum);
                  + }

            """.ReplaceLineEndings(),
            full);
        Assert.DoesNotContain("old_string", full);
        Assert.DoesNotContain("--full", full);
    }

    [Theory]
    [InlineData("/a/b/c.ts", 20, "/a/b/c.ts")]
    [InlineData("/home/me/src/cart/total.ts", 21, ".../src/cart/total.ts")]
    [InlineData("/home/me/src/cart/total.ts", 20, ".../cart/total.ts")]
    [InlineData("/home/me/averyveryverylongname.ts", 12, "...ngname.ts")]
    [InlineData(@"C:\Users\me\src\cart\total.ts", 21, @"...\src\cart\total.ts")]
    public void ShortenPath_keeps_the_end(string path, int max, string expected) =>
        Assert.Equal(expected, SessionShowPresenter.ShortenPath(path, max));

    private static async Task<string> Plain(ShownEntry[] entries, bool full)
    {
        var output = new StringWriter();
        var writer = new ConversationWriter(Terminal(new StringWriter(), 80), output, plain: true);
        await SessionShowPresenter.RenderAsync(Session(), entries.ToAsyncEnumerable(), full, json: false, writer);
        return output.ToString();
    }

    /// <summary>A regression guard for #112: drawing a long session as text costs a small multiple of parsing it.</summary>
    /// <remarks>
    /// The bound is a ratio to the time the harness takes to parse the same lines, measured in the same process, so it
    /// holds on a slow CI runner. In a debug build, drawing through Spectre markup line by line took about 35 times the
    /// parse, and this takes about 3; a bound of 10 leaves room for noise either way.
    /// </remarks>
    [Fact]
    public async Task Drawing_a_long_session_costs_a_small_multiple_of_parsing_it()
    {
        var lines = Transcript(5 * 1024 * 1024);
        Parse(lines.Take(200));
        await Draw(Parse(lines.Take(200)));

        var parse = Stopwatch.StartNew();
        var entries = Parse(lines);
        parse.Stop();
        var draw = Stopwatch.StartNew();
        await Draw(entries);
        draw.Stop();

        Assert.True(draw.Elapsed < parse.Elapsed * 10 + TimeSpan.FromMilliseconds(200),
            $"drawing took {draw.ElapsedMilliseconds} ms against {parse.ElapsedMilliseconds} ms to parse");
    }

    private static List<ShownEntry> Parse(IEnumerable<string> lines) =>
        [.. lines.SelectMany(Harness.ReadConversationLine).Select(e => new ShownEntry("s", 0, e))];

    private static Task<int> Draw(List<ShownEntry> entries) =>
        SessionShowPresenter.RenderAsync(Session(), entries.ToAsyncEnumerable(), full: true, json: false,
            new ConversationWriter(Terminal(TextWriter.Null, 120), TextWriter.Null, plain: false));

    // A synthetic Claude Code transcript of about the given size: prompts, replies, calls and results of many lines.
    private static List<string> Transcript(int bytes)
    {
        string[] words = ["the", "build", "test", "[red]", "[/]", "render", "markup", "console", "wrap", "line", "value", "path", "json"];
        var random = new Random(112);
        string Text(int lines, int width) =>
            string.Join("\n", Enumerable.Range(0, lines).Select(_ => string.Join(" ", Enumerable.Range(0, width).Select(_ => words[random.Next(words.Length)]))));
        var result = new List<string>();
        var size = 0;
        for (var i = 0; size < bytes; i++)
        {
            string[] records =
            [
                JsonSerializer.Serialize(new { type = "user", message = new { content = Text(1, 30) } }),
                JsonSerializer.Serialize(new { type = "assistant", message = new { content = new object[] { new { type = "text", text = Text(6, 14) }, new { type = "tool_use", id = $"t{i}", name = "Bash", input = new { command = "ls" } } } } }),
                JsonSerializer.Serialize(new { type = "user", message = new { content = new[] { new { type = "tool_result", tool_use_id = $"t{i}", content = Text(80, 12) } } } }),
            ];
            result.AddRange(records);
            size += records.Sum(r => r.Length);
        }

        return result;
    }

    private static OpenedSession Session(Guid? id = null) => new(
        new Uri("https://registry.test"), "tok",
        new TranscriptDetail(new RemoteTranscript { Id = id, Harness = "claude-code", Key = "s", Kind = "session", Title = "Demo", Project = "protostar", MachineName = "vm" }, []),
        Harness);

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
