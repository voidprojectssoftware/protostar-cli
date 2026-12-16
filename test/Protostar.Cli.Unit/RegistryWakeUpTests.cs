using System.Net;
using System.Text;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>How <see cref="RegistryWakeUp"/> rides out a registry that is waking up (cli#385, registry ADR 0015).</summary>
public sealed class RegistryWakeUpTests
{
    private static readonly Uri Registry = new("https://registry.test/v1/meta");

    [Fact]
    public async Task A_first_contact_that_times_out_is_sent_again_with_the_rest_of_the_timeout()
    {
        // The first answer comes after the first wait, as a registry resuming its database answers; the second in time.
        var inner = new Scripted(Slow(TimeSpan.FromSeconds(30)), Ok());
        using var http = Client(inner, out _);

        using var response = await http.GetAsync(Registry);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, inner.Calls);
    }

    [Fact]
    public async Task A_first_503_is_sent_again()
    {
        var inner = new Scripted(Status(HttpStatusCode.ServiceUnavailable), Ok());
        using var http = Client(inner, out _);

        using var response = await http.PostAsync(Registry, new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, inner.Calls);
    }

    [Fact]
    public async Task Only_once_per_registry()
    {
        var inner = new Scripted(Status(HttpStatusCode.ServiceUnavailable), Status(HttpStatusCode.ServiceUnavailable), Status(HttpStatusCode.ServiceUnavailable));
        using var http = Client(inner, out _);

        using var first = await http.GetAsync(Registry);
        using var second = await http.GetAsync(Registry);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, second.StatusCode);
        Assert.Equal(3, inner.Calls);
    }

    [Fact]
    public async Task A_registry_that_answered_is_never_cut_short_again()
    {
        // A slow request after the registry answered is a slow request, not a registry asleep.
        var inner = new Scripted(Ok(), Slow(TimeSpan.FromMilliseconds(400)));
        using var http = Client(inner, out _);

        using var first = await http.GetAsync(Registry);
        using var second = await http.GetAsync(Registry);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(2, inner.Calls);
    }

    [Fact]
    public async Task A_write_that_times_out_is_not_sent_again()
    {
        // It may have been done; only a 503, which says it was not, sends a write again.
        var inner = new Scripted(Slow(TimeSpan.FromSeconds(30)), Ok());
        using var http = Client(inner, out _, timeout: TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => http.PostAsync(Registry, new StringContent("{}")));

        Assert.Equal(1, inner.Calls);
    }

    [Fact]
    public async Task A_request_its_caller_cancelled_is_not_sent_again()
    {
        // A hook's deadline: the hook skips, and is never kept waiting longer than it chose.
        var inner = new Scripted(Slow(TimeSpan.FromSeconds(30)), Ok());
        // The first wait is far past the deadline, so a loaded runner cannot fire it first.
        using var http = Client(inner, out var state, firstWait: TimeSpan.FromSeconds(20));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => http.GetAsync(Registry, deadline.Token));

        Assert.Equal(1, inner.Calls);
        Assert.False(state.Spent("https://registry.test"));
    }

    [Fact]
    public async Task A_body_read_from_a_stream_is_not_sent_again()
    {
        var inner = new Scripted(Status(HttpStatusCode.ServiceUnavailable), Ok());
        using var http = Client(inner, out _);

        using var response = await http.PostAsync(Registry, new StreamContent(new MemoryStream([1, 2, 3])));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, inner.Calls);
    }

    private static HttpClient Client(Scripted inner, out WakeUpState state, TimeSpan? timeout = null, TimeSpan? firstWait = null)
    {
        state = new WakeUpState();
        return new HttpClient(new RegistryWakeUp(inner, state, firstWait ?? TimeSpan.FromMilliseconds(200), TimeSpan.Zero)) { Timeout = timeout ?? TimeSpan.FromSeconds(30) };
    }

    private static Func<CancellationToken, Task<HttpResponseMessage>> Ok() => Status(HttpStatusCode.OK);

    private static Func<CancellationToken, Task<HttpResponseMessage>> Status(HttpStatusCode status) =>
        _ => Task.FromResult(new HttpResponseMessage(status));

    private static Func<CancellationToken, Task<HttpResponseMessage>> Slow(TimeSpan delay) => async cancel =>
    {
        await Task.Delay(delay, cancel);
        return new HttpResponseMessage(HttpStatusCode.OK);
    };

    // Answers each request with the next of its answers, reading the body as a server would.
    private sealed class Scripted(params Func<CancellationToken, Task<HttpResponseMessage>>[] answers) : HttpMessageHandler
    {
        private int _calls;

        public int Calls => _calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var at = Interlocked.Increment(ref _calls) - 1;
            if (request.Content is { } content)
                await content.ReadAsByteArrayAsync(cancellationToken);
            return await answers[at](cancellationToken);
        }
    }
}
