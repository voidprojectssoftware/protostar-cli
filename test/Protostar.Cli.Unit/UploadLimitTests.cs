using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>How the CLI sizes its uploads by the limits a registry serves (cli#385, registry#254).</summary>
public sealed class UploadLimitTests
{
    private static readonly Uri Registry = new("https://registry.test");

    [Fact]
    public void A_registry_that_serves_no_upload_limits_gets_its_old_bounds()
    {
        var limits = RegistryLimits.Of(Meta("""{"memoryFileBytes":262144}"""));

        Assert.Equal(16L * 1024 * 1024, limits.TranscriptChunkBytes);
        Assert.Equal(22_020_096L, limits.SkillRequestBytes);
        Assert.Equal(15_029_589L, limits.ConfigurationRequestBytes);
        Assert.Equal(RegistryLimits.Fallback.TranscriptChunkBytes, RegistryLimits.Of(null).TranscriptChunkBytes);
    }

    [Fact]
    public void Served_upload_limits_are_read()
    {
        var limits = RegistryLimits.Of(Meta("""{"transcriptChunkBytes":4000000,"skillRequestBytes":4000001,"configurationRequestBytes":4000002}"""));

        Assert.Equal((4_000_000L, 4_000_001L, 4_000_002L), (limits.TranscriptChunkBytes, limits.SkillRequestBytes, limits.ConfigurationRequestBytes));
    }

    [Fact]
    public void A_chunk_that_fits_whatever_it_compresses_to_is_not_measured()
    {
        var chunk = Lines(100, 50);

        var fitted = SessionSyncService.FitChunk(chunk, 16L * 1024 * 1024, _ => throw new InvalidOperationException("measured"));

        Assert.Same(chunk, fitted);
    }

    [Fact]
    public void A_chunk_too_large_as_sent_is_cut_at_a_line_end_to_fit()
    {
        // Measured as sent: here, one byte for one byte, so the limit is in raw bytes.
        var chunk = Lines(2000, 100);

        var fitted = SessionSyncService.FitChunk(chunk, 50_000, raw => raw.Length);

        Assert.NotNull(fitted);
        Assert.True(fitted.Length <= 50_000);
        Assert.Equal((byte)'\n', fitted[^1]);
        Assert.Equal(chunk[..fitted.Length], fitted);
        // Close to the limit: no more than a tenth and a line short of it.
        Assert.True(fitted.Length > 50_000 * 0.8, $"Cut to {fitted.Length} bytes.");
    }

    [Fact]
    public void A_chunk_is_measured_after_compression()
    {
        // Highly compressible lines: far over the limit raw, well under it compressed, so nothing is cut.
        var chunk = Lines(20_000, 200);

        var fitted = SessionSyncService.FitChunk(chunk, 200_000, raw => RegistryApi.Zstd(raw).Length);

        Assert.Same(chunk, fitted);
    }

    [Fact]
    public void A_single_line_too_large_is_refused_and_never_loops()
    {
        var calls = 0;
        var line = Lines(1, 300_000);

        var fitted = SessionSyncService.FitChunk(line, 100_000, raw => { calls++; return raw.Length; });

        Assert.Null(fitted);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void A_first_line_too_large_is_refused_after_the_lines_after_it_are_cut_away()
    {
        var chunk = Lines(1, 300_000).Concat(Lines(10, 100)).ToArray();
        var calls = 0;

        var fitted = SessionSyncService.FitChunk(chunk, 100_000, raw => { calls++; return raw.Length; });

        Assert.Null(fitted);
        Assert.InRange(calls, 1, 3);
    }

    // Random base64 with no newline, as a piece of an image in a tool result: zstd gets it to about 75%.
    private static byte[] RandomBase64(int length, int seed)
    {
        var bytes = new byte[length * 3 / 4];
        new Random(seed).NextBytes(bytes);
        return Encoding.ASCII.GetBytes(Convert.ToBase64String(bytes)[..length]);
    }

    [Fact]
    public void Cut_anywhere_a_chunk_with_no_newline_is_cut_to_fit_and_the_cuts_converge()
    {
        // registry#343: a 16 MiB window inside a 20 MB line, against the hosted limit of 4,000,000 bytes as sent.
        var chunk = RandomBase64(SessionSyncService.ChunkBytes, 343);
        var calls = 0;

        var fitted = SessionSyncService.FitChunk(chunk, 4_000_000, raw => { calls++; return RegistryApi.Zstd(raw).Length; }, anywhere: true);

        Assert.NotNull(fitted);
        Assert.Equal(chunk[..fitted.Length], fitted);
        var sent = RegistryApi.Zstd(fitted).Length;
        Assert.InRange(sent, 3_000_000, 4_000_000);
        Assert.InRange(calls, 2, 4);
    }

    [Fact]
    public void Cut_anywhere_a_chunk_of_ordinary_lines_is_still_cut_at_a_line_end()
    {
        var chunk = Lines(2000, 100);

        var fitted = SessionSyncService.FitChunk(chunk, 50_000, raw => raw.Length, anywhere: true);

        Assert.NotNull(fitted);
        Assert.True(fitted.Length <= 50_000);
        Assert.Equal((byte)'\n', fitted[^1]);
    }

    [Fact]
    public void Cut_anywhere_by_ratio_a_chunk_with_no_newline_is_cut_where_the_ratio_says()
    {
        var chunk = RandomBase64(1_000_000, 343);

        var cut = SessionSyncService.CutByRatio(chunk, 100_000, 1.25, anywhere: true);

        Assert.Equal((int)(100_000 * 1.25 * 0.95), cut.Length);
        Assert.Same(chunk, SessionSyncService.CutByRatio(chunk, 100_000, 1.25));
    }

    [Fact]
    public void Read_for_mid_line_chunks_sends_a_long_line_in_windows_only_once_it_has_ended()
    {
        var path = Path.Combine(Path.GetTempPath(), $"protostar-{Guid.NewGuid():N}.jsonl");
        try
        {
            var line = RandomBase64(20_000_000, 343);
            File.WriteAllBytes(path, [.. "{\"n\":1}\n"u8, .. line]);
            long newlineAt = -1;

            // The line has not ended yet: only the line before it may go.
            Assert.Equal(8, SessionSyncService.ReadCompleteBytes(path, 0, ref newlineAt).Length);
            Assert.Empty(SessionSyncService.ReadCompleteBytes(path, 8, ref newlineAt));

            File.AppendAllText(path, "\n{\"n\":3}\n");
            var window = SessionSyncService.ReadCompleteBytes(path, 8, ref newlineAt);

            Assert.Equal(SessionSyncService.ChunkBytes, window.Length);
            Assert.Equal(8 + line.Length, newlineAt);
            // The end of the line is within the next window: it is cut there, at a line's end.
            var rest = SessionSyncService.ReadCompleteBytes(path, 8 + window.Length, ref newlineAt);
            Assert.Equal(line.Length - window.Length + 9, rest.Length);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_skill_push_over_the_served_limit_is_refused_before_it_is_sent()
    {
        var handler = new Recording(SkillLimits: 10_000);
        using var api = new RegistryApi(handler);
        await api.GetMetaAsync(Registry, CancellationToken.None);

        var outcome = await api.PushSkillAsync(Registry, "tok", "big", [new SkillUploadFile("SKILL.md", new byte[20_000])], null, null, Guid.Empty, CancellationToken.None);

        Assert.Equal(SkillPushStatus.Refused, outcome.Status);
        Assert.Contains("more than this registry takes in one push", outcome.Message);
        Assert.Equal(["GET /v1/meta"], handler.Requests);
    }

    [Fact]
    public async Task A_skill_push_under_the_served_limit_is_sent()
    {
        var handler = new Recording(SkillLimits: 100_000);
        using var api = new RegistryApi(handler);
        await api.GetMetaAsync(Registry, CancellationToken.None);

        await api.PushSkillAsync(Registry, "tok", "small", [new SkillUploadFile("SKILL.md", new byte[20_000])], null, null, Guid.Empty, CancellationToken.None);

        Assert.Equal(["GET /v1/meta", "POST /v1/skills"], handler.Requests);
    }

    [Fact]
    public async Task A_configuration_over_the_served_limit_is_refused_before_it_is_sent()
    {
        var handler = new Recording(ConfigurationLimits: 10_000);
        using var api = new RegistryApi(handler);
        await api.GetMetaAsync(Registry, CancellationToken.None);
        var document = new JsonObject { ["harness"] = "claude-code", ["settings"] = new string('x', 20_000) };

        var reply = await api.PushConfigurationAsync(Registry, "tok", "work", 0, document, null, CancellationToken.None);
        var snapshot = await api.PushSnapshotAsync(Registry, "tok", Guid.NewGuid(), document.DeepClone().AsObject(), CancellationToken.None);

        Assert.Equal(RegistryApi.ConfigurationTooLargeType, reply.Refusal?.Type);
        Assert.Contains("more than this registry takes in one request", reply.Refusal!.Title);
        Assert.Equal(RegistryApi.ConfigurationTooLargeType, snapshot.Refusal?.Type);
        Assert.Equal(["GET /v1/meta"], handler.Requests);
    }

    private static RegistryMeta Meta(string limits) =>
        JsonSerializer.Deserialize<RegistryMeta>($$"""{"apiMajors":[1],"limits":{{limits}}}""", AuthJson.Default)!;

    private static byte[] Lines(int count, int length) =>
        Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, count).Select(i => new string((char)('a' + i % 26), length - 1) + "\n")));

    // A registry that serves the given limits and takes every request, recording what it was asked.
    private sealed class Recording(long? SkillLimits = null, long? ConfigurationLimits = null) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            if (request.Content is { } content)
                await content.ReadAsByteArrayAsync(cancellationToken);
            var body = request.RequestUri.AbsolutePath == "/v1/meta"
                ? JsonSerializer.Serialize(new { apiMajors = new[] { 1 }, limits = new { skillRequestBytes = SkillLimits, configurationRequestBytes = ConfigurationLimits } })
                : "{}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
