using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Search;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for when a memory file was written (registry#227): what a push sends, and how search dates a memory hit.</summary>
public sealed class MemoryWrittenAtTests
{
    private static readonly Uri Registry = new("https://registry.test");
    private static readonly ProjectFacts Facts = ProjectFacts.NotGit("/src/alpha", "/src/alpha");

    private const string PushAnswer = """{"projectId":"aaaaaaaa-0000-0000-0000-000000000001","projectName":"alpha","folder":"/src/alpha","files":[]}""";

    [Fact]
    public async Task A_file_with_no_written_time_is_sent_with_no_written_at_field_as_before()
    {
        var handler = new BodyHandler(PushAnswer);
        using var api = new RegistryApi(handler);

        await api.PushMemoryAsync(Registry, "tok", Guid.Empty, Facts, [new MemoryUpload("MEMORY.md", "index"u8.ToArray())], [], null, CancellationToken.None);

        var file = JsonNode.Parse(handler.Body)!["files"]![0]!.AsObject();
        Assert.Equal(["path", "content"], file.Select(p => p.Key));
    }

    [Fact]
    public async Task A_file_with_a_written_time_sends_it_as_written_at()
    {
        var handler = new BodyHandler(PushAnswer);
        using var api = new RegistryApi(handler);
        var written = new DateTimeOffset(2026, 10, 1, 8, 30, 0, TimeSpan.Zero);

        await api.PushMemoryAsync(
            Registry, "tok", Guid.Empty, Facts, [new MemoryUpload("MEMORY.md", "index"u8.ToArray(), WrittenAt: written)], [], null, CancellationToken.None);

        var file = JsonNode.Parse(handler.Body)!["files"]![0]!;
        Assert.Equal(written, file["writtenAt"]!.GetValue<DateTimeOffset>());
    }

    [Theory]
    [InlineData(true, "written 2026-10-01")]
    [InlineData(false, "2026-10-01")]
    public void A_memory_hits_date_says_written_where_the_registry_dates_it_so(bool memoryWrittenAt, string expected)
    {
        var date = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
        var hits = new[]
        {
            new SearchHit { Kind = "memory", Id = Guid.NewGuid(), Path = "dns.md", ProjectName = "alpha", MachineName = "laptop", Date = date, Snippet = "the «dns» note" },
            new SearchHit { Kind = "session", Key = "7d3c9a52-0000-0000-0000-000000000000", Title = "dns work", ProjectName = "alpha", MachineName = "laptop", Date = date, Snippet = "«dns»" },
        };
        var result = new SearchResult(SessionSyncFailure.None, null, Registry, hits) { MemoryWrittenAt = memoryWrittenAt };

        var metas = Render(result).Split('\n').Where(l => l.Contains("alpha · laptop")).ToList();

        Assert.Equal(2, metas.Count);
        Assert.Contains($"alpha · laptop · {expected}", metas[0]);
        Assert.DoesNotContain("written", metas[1]);
    }

    private static string Render(SearchResult result)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.No,
        });
        console.Profile.Width = 160;
        using (FlowConsole.Capture(console))
            SearchPresenter.Render(result, new SearchRequest(null, "dns", null, null, 10, "/src/alpha"), null!, json: false);
        return output.ToString().Replace("\r", "");
    }

    private sealed class BodyHandler(string answer) : HttpMessageHandler
    {
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
                Body = await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
