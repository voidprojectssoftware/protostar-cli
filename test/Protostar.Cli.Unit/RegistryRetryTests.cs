using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>How <see cref="RegistryRetry"/> rides out a registry that throttles or whose front door fails (cli#412).</summary>
public sealed class RegistryRetryTests
{
    private static readonly Uri Registry = new("https://registry.test/");
    private static readonly Uri Chunk = new(Registry, "/v1/transcripts/claude-code/abc/content?revision=1&offset=0");

    [Fact]
    public async Task A_429_then_200_succeeds()
    {
        var inner = new Scripted(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        using var http = Client(inner, out var waits);

        using var response = await http.PostAsync(Chunk, Bytes());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, inner.Calls);
        Assert.Single(waits);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Each_front_door_failure_is_sent_again(HttpStatusCode status)
    {
        var inner = new Scripted(status, HttpStatusCode.OK);
        using var http = Client(inner, out _);

        using var response = await http.PutAsync(new Uri(Registry, "/v1/transcripts/claude-code/abc"), JsonContent.Create(new { kind = "session" }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, inner.Calls);
    }

    [Fact]
    public async Task Retry_after_in_seconds_is_honoured()
    {
        var inner = new Scripted(new Answer(HttpStatusCode.TooManyRequests, RetryAfter: TimeSpan.FromSeconds(7)), new Answer(HttpStatusCode.OK));
        using var http = Client(inner, out var waits);

        using var response = await http.PostAsync(Chunk, Bytes());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([TimeSpan.FromSeconds(7)], waits);
    }

    [Fact]
    public async Task Retry_after_as_a_date_is_honoured()
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var inner = new Scripted(new Answer(HttpStatusCode.ServiceUnavailable, RetryAt: now.AddSeconds(4)), new Answer(HttpStatusCode.OK));
        using var http = Client(inner, out var waits, new FixedTime(now));

        using var response = await http.GetAsync(new Uri(Registry, "/v1/memory"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([TimeSpan.FromSeconds(4)], waits);
    }

    [Fact]
    public async Task A_retry_after_past_the_budget_is_not_waited_for()
    {
        var inner = new Scripted(new Answer(HttpStatusCode.TooManyRequests, RetryAfter: TimeSpan.FromMinutes(5)), new Answer(HttpStatusCode.OK));
        using var http = Client(inner, out var waits);

        using var response = await http.PostAsync(Chunk, Bytes());

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(1, inner.Calls);
        Assert.Empty(waits);
    }

    [Fact]
    public async Task Backoff_grows_with_jitter_and_stays_within_the_budget()
    {
        var inner = new Scripted(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        using var http = Client(inner, out var waits, random: () => 1.0);

        using var response = await http.GetAsync(new Uri(Registry, "/v1/skills"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Equal jitter over 1 s then 2 s steps: at most the step, at least half of it.
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], waits);
        Assert.True(waits.Aggregate(TimeSpan.Zero, (a, b) => a + b) <= RegistryRetry.MaxWait);
    }

    [Fact]
    public async Task Three_503s_stop_at_the_limit_with_the_existing_error()
    {
        var inner = new Scripted(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        using var api = new RegistryApi(Retrying(inner, out var waits));

        var result = await api.PushMemoryAsync(Registry, "token", Guid.NewGuid(), null, [new MemoryUpload("a.md", "x"u8.ToArray())], [], null, CancellationToken.None);

        Assert.Equal("The registry returned 503.", result.Error);
        Assert.Equal(RegistryRetry.MaxAttempts, inner.Calls);
        Assert.Equal(RegistryRetry.MaxAttempts - 1, waits.Count);
    }

    [Fact]
    public async Task A_throttled_transcript_chunk_is_appended()
    {
        var inner = new Scripted(
            new Answer(HttpStatusCode.TooManyRequests),
            new Answer(HttpStatusCode.OK, Json: """{"revision":1,"length":6}"""));
        using var api = new RegistryApi(Retrying(inner, out _));

        var result = await api.AppendAsync(Registry, "token", "claude-code", "abc", 1, 0, Guid.NewGuid(), "hello\n"u8.ToArray(), false, CancellationToken.None);

        Assert.Equal(AppendStatus.Appended, result.Status);
        Assert.Equal(2, inner.Calls);
        // Each attempt carried the whole chunk.
        Assert.All(inner.BodyLengths, length => Assert.Equal(inner.BodyLengths[0], length));
        Assert.True(inner.BodyLengths[0] > 0);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Other_answers_are_not_sent_again(HttpStatusCode status)
    {
        var inner = new Scripted(status, HttpStatusCode.OK);
        using var http = Client(inner, out var waits);

        using var response = await http.PostAsync(Chunk, Bytes());

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(1, inner.Calls);
        Assert.Empty(waits);
    }

    [Theory]
    [InlineData("POST", "/v1/access-tokens")]
    [InlineData("POST", "/v1/skills/review/rename")]
    [InlineData("POST", "/v1/projects/link")]
    [InlineData("POST", "/v1/transcripts/claude-code/abc/ended")]
    [InlineData("DELETE", "/v1/transcripts/claude-code/abc")]
    [InlineData("PATCH", "/v1/projects/p")]
    public async Task A_request_not_safe_to_repeat_is_not_sent_again(string method, string path)
    {
        var inner = new Scripted(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        using var http = Client(inner, out _);
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(Registry, path)) { Content = JsonContent.Create(new { }) };

        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(1, inner.Calls);
    }

    [Theory]
    [InlineData("/v1/transcripts/claude-code/abc/content")]
    [InlineData("/v1/memory")]
    [InlineData("/v1/memory/")]
    [InlineData("/v1/skills")]
    [InlineData("/v1/agents")]
    [InlineData("/v1/snapshots")]
    [InlineData("/v1/projects/resolve")]
    [InlineData("/v1/projects/lookup")]
    [InlineData("/v1/transcripts/lookup")]
    [InlineData("/v1/sync-state")]
    public void The_registry_posts_that_answer_a_repeat_alike_are_repeatable(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Registry, path)) { Content = JsonContent.Create(new { }) };

        Assert.True(RegistryRetry.Repeatable(request));
    }

    [Fact]
    public async Task A_streamed_body_is_not_sent_again()
    {
        var inner = new Scripted(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        using var http = Client(inner, out _);

        using var response = await http.PostAsync(Chunk, new StreamContent(new MemoryStream("hello\n"u8.ToArray())));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, inner.Calls);
    }

    [Fact]
    public async Task A_cancelled_request_stops_waiting()
    {
        var inner = new Scripted(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        using var http = new HttpClient(new RegistryRetry(inner, TimeSpan.FromSeconds(10), Task.Delay, () => 0.5, TimeProvider.System));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => http.PostAsync(Chunk, Bytes(), cancel.Token));

        Assert.Equal(1, inner.Calls);
    }

    private static ByteArrayContent Bytes() => new(Encoding.UTF8.GetBytes("hello\n"));

    private static HttpClient Client(Scripted inner, out List<TimeSpan> waits, TimeProvider? time = null, Func<double>? random = null) =>
        new(Retrying(inner, out waits, time, random));

    private static RegistryRetry Retrying(Scripted inner, out List<TimeSpan> waits, TimeProvider? time = null, Func<double>? random = null)
    {
        var recorded = new List<TimeSpan>();
        waits = recorded;
        return new RegistryRetry(
            inner,
            RegistryRetry.FirstBackoff,
            (wait, _) =>
            {
                recorded.Add(wait);
                return Task.CompletedTask;
            },
            random ?? (() => 0.5),
            time ?? TimeProvider.System);
    }

    private sealed record Answer(HttpStatusCode Status, TimeSpan? RetryAfter = null, DateTimeOffset? RetryAt = null, string? Json = null);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // Answers each request with the next of its answers, reading the body as a server would.
    private sealed class Scripted : HttpMessageHandler
    {
        private readonly Answer[] _answers;
        private int _calls;

        public Scripted(params HttpStatusCode[] answers) => _answers = answers.Select(a => new Answer(a)).ToArray();

        public Scripted(params Answer[] answers) => _answers = answers;

        public int Calls => _calls;

        public List<int> BodyLengths { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var at = Interlocked.Increment(ref _calls) - 1;
            if (request.Content is { } content)
                BodyLengths.Add((await content.ReadAsByteArrayAsync(cancellationToken)).Length);

            var answer = _answers[at];
            var response = new HttpResponseMessage(answer.Status);
            if (answer.RetryAfter is { } after)
                response.Headers.RetryAfter = new RetryConditionHeaderValue(after);
            if (answer.RetryAt is { } date)
                response.Headers.RetryAfter = new RetryConditionHeaderValue(date);
            if (answer.Json is { } json)
                response.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return response;
        }
    }
}
