using Microsoft.Extensions.Time.Testing;
using Protostar.Cli.Sessions;
using Xunit;
using Xunit.Abstractions;

namespace Protostar.Cli.Unit;

/// <summary>
/// <see cref="UploadPacer"/> against a simulated connection: an uplink of fixed bandwidth shared fairly by the requests sending,
/// a wait per request (the round trip and the registry's work), and, where a test says, a registry that refuses past a number
/// of requests at once with <c>429</c>. Time is a <see cref="FakeTimeProvider"/>, moved in steps of 10 ms, so every run is the same.
/// </summary>
public sealed class UploadPacerTests
{
    private const double MB = 1024 * 1024;
    private readonly ITestOutputHelper _output;

    public UploadPacerTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(5, 300, 4)]
    [InlineData(5, 1000, 2)]
    [InlineData(20, 300, 4)]
    [InlineData(2, 300, 4)]
    public void It_fills_the_uplink_to_within_ten_percent(double uplinkMBps, int waitMs, double chunkMB)
    {
        var run = Simulate(uplinkMBps * MB, TimeSpan.FromMilliseconds(waitMs), (long)(chunkMB * MB), totalMB: 600);

        _output.WriteLine($"uplink {uplinkMBps} MB/s, wait {waitMs} ms, {chunkMB} MB chunks: {run}");
        Assert.True(run.Throughput >= 0.9 * uplinkMBps * MB, run.ToString());
    }

    [Fact]
    public void It_stops_adding_uploads_once_one_more_adds_nothing()
    {
        // One request alone sends 2 MB / (1 s + 0.4 s) = 1.4 MB/s, so 4 fill the 5 MB/s uplink; 8 are allowed. It keeps the
        // one that showed no gain, tries one more now and then, and takes that back when it gains nothing.
        var run = Simulate(5 * MB, TimeSpan.FromSeconds(1), (long)(2 * MB), totalMB: 600);

        _output.WriteLine(run.ToString());
        Assert.InRange(run.Peak, 4, 6);
        Assert.InRange(run.Settled, 4, 5);
    }

    [Fact]
    public void One_upload_at_a_time_fills_a_slow_link_and_never_grows_far()
    {
        // 4 MB at 0.5 MB/s takes 8 s; the 300 ms wait is nothing beside it, so a second upload adds little.
        var run = Simulate(0.5 * MB, TimeSpan.FromMilliseconds(300), (long)(4 * MB), totalMB: 200);

        _output.WriteLine(run.ToString());
        Assert.True(run.Throughput >= 0.9 * 0.5 * MB, run.ToString());
        Assert.True(run.Peak <= 3, run.ToString());
    }

    [Fact]
    public void It_backs_off_when_the_registry_answers_429()
    {
        // A fast uplink and a long wait would take all 8, but the registry runs only 3 at once and refuses the rest with 429.
        var run = Simulate(100 * MB, TimeSpan.FromSeconds(1), (long)(4 * MB), totalMB: 2000, registryRuns: 3);

        _output.WriteLine(run.ToString());
        Assert.True(run.Throttled > 0, run.ToString());
        Assert.True(run.Settled <= 3, run.ToString());
        Assert.True(run.Throttled < run.Requests / 10, run.ToString());
    }

    [Fact]
    public void It_backs_off_when_requests_get_slower_at_the_same_number_in_flight()
    {
        // The uplink is 10 MB/s until half way, then something else takes most of it: each request takes longer.
        var run = Simulate(10 * MB, TimeSpan.FromMilliseconds(500), (long)(2 * MB), totalMB: 1200, uplinkLater: 2 * MB);

        _output.WriteLine(run.ToString());
        Assert.True(run.Settled < run.Peak, run.ToString());
    }

    [Fact]
    public void A_pinned_number_never_changes()
    {
        var run = Simulate(5 * MB, TimeSpan.FromSeconds(1), (long)(2 * MB), totalMB: 200, pinned: 3);

        Assert.Equal(3, run.Peak);
        Assert.Equal(3, run.Settled);
    }

    [Fact]
    public void Never_more_than_the_ceiling()
    {
        var run = Simulate(100 * MB, TimeSpan.FromSeconds(2), (long)(1 * MB), totalMB: 400, ceiling: 5);

        Assert.Equal(5, run.Peak);
    }

    [Fact]
    public void A_cancelled_wait_gives_its_place_to_the_next()
    {
        var pacer = new UploadPacer(1, pinned: 1, TimeProvider.System);
        var first = pacer.TryEnter()!;
        using var cancel = new CancellationTokenSource();
        var cancelled = pacer.EnterAsync(cancel.Token);
        var next = pacer.EnterAsync(CancellationToken.None);

        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.GetAwaiter().GetResult());
        Assert.False(next.IsCompleted);
        first.Done(1, false);

        Assert.True(next.Wait(TimeSpan.FromSeconds(5)));
    }

    private sealed record Run(double Throughput, int Peak, int Settled, int Requests, int Throttled, TimeSpan Took)
    {
        public override string ToString() =>
            $"{Throughput / MB:0.00} MB/s over {Took.TotalSeconds:0} s, peak {Peak} in flight, settled at {Settled}, {Requests} requests, {Throttled} answered 429";
    }

    // A request: waiting out its round trip, then sending what is left of its body over the shared uplink.
    private sealed class Request(UploadPacer.Upload place, long bytes, double wait, bool throttled)
    {
        public UploadPacer.Upload Place { get; } = place;
        public long Bytes { get; } = bytes;
        public double Wait { get; set; } = wait;
        public double Left { get; set; } = bytes;
        public bool Throttled { get; } = throttled;
    }

    // Sends totalMB in chunks through a pacer, with as many senders as the ceiling (a worker per transcript), until done.
    private static Run Simulate(
        double uplink, TimeSpan wait, long chunk, int totalMB, int registryRuns = int.MaxValue, int? pinned = null, int ceiling = 8,
        double? uplinkLater = null)
    {
        var time = new FakeTimeProvider();
        var pacer = new UploadPacer(ceiling, pinned, time);
        var step = TimeSpan.FromMilliseconds(10);
        var total = (long)(totalMB * MB);
        long queued = 0;
        long sent = 0;
        var requests = 0;
        var throttled = 0;
        var active = new List<Request>();
        var elapsed = TimeSpan.Zero;
        var limits = new List<int>();

        while (sent < total)
        {
            // Every sender with nothing in flight takes a place when there is one.
            while (queued < total && pacer.TryEnter() is { } place)
            {
                var bytes = Math.Min(chunk, total - queued);
                queued += bytes;
                requests++;
                // Past what the registry runs at once, the request is refused and sent again after a second's backoff.
                var refused = active.Count >= registryRuns;
                if (refused)
                    throttled++;
                active.Add(new Request(place, bytes, wait.TotalSeconds + (refused ? 1 + wait.TotalSeconds : 0), refused));
            }

            var rate = uplinkLater is { } later && sent >= total / 2 ? later : uplink;
            var sending = active.Where(r => r.Wait <= 0).ToList();
            foreach (var request in active.Where(r => r.Wait > 0))
                request.Wait -= step.TotalSeconds;
            foreach (var request in sending)
                request.Left -= rate * step.TotalSeconds / sending.Count;

            time.Advance(step);
            elapsed += step;
            foreach (var request in active.Where(r => r.Left <= 0).ToList())
            {
                active.Remove(request);
                sent += request.Bytes;
                request.Place.Done(request.Bytes, request.Throttled);
            }

            limits.Add(pacer.Limit);
        }

        // Where it settled: the number it allowed most over the last third of the run.
        var settled = limits.Skip(limits.Count * 2 / 3).GroupBy(l => l).OrderByDescending(g => g.Count()).First().Key;
        return new Run(total / elapsed.TotalSeconds, pacer.Peak, settled, requests, throttled, elapsed);
    }
}
