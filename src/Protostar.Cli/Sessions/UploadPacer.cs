namespace Protostar.Cli.Sessions;

/// <summary>How many chunk uploads a backup keeps in flight at once, found by measuring what each one adds.</summary>
/// <remarks>
/// <para>
/// A backup is limited by the slower of two things: the machine's uplink, and the time each request spends waiting (on the
/// registry, the network's round trip, a cold start). One request at a time leaves the uplink idle while it waits; too many
/// fill the registry, which hooks and <c>protostar mcp</c> share, and make every request slower. So the pacer measures
/// (ADR 0009):
/// </para>
/// <list type="bullet">
/// <item><b>Rounds.</b> A round begins once the uploads let in before it have finished, so it measures its own number in
/// flight, and lasts until a few more have (three times the limit, at least <see cref="MinRoundSamples"/>). Its rate is the
/// bytes they sent, as sent (compressed), over that time. One round's rate swings by a tenth or more, so what each number in
/// flight measured is smoothed over its rounds.</item>
/// <item><b>Growing.</b> It starts at <see cref="Start"/> in flight and adds one while one more is at least <see cref="Gain"/>
/// faster than one fewer. When one more adds less, the uplink is full: it stops growing and holds there.</item>
/// <item><b>Holding.</b> When uploads at the same number in flight take much longer than they did (<see cref="LatencyRise"/>)
/// and the rate has fallen with it (<see cref="Slowdown"/>), something else shares the uplink: it takes a quarter off (at
/// least one) and measures afresh. Every <see cref="ProbeEvery"/> rounds it tries one more again, in case there is room.</item>
/// <item><b>Spread out.</b> Uploads start no closer together than an upload's usual time over the number in flight. Uploads
/// that start together finish together and then all wait for their answers together, leaving the uplink idle each time;
/// spread out, one is always sending while the others wait.</item>
/// <item><b>Throttled.</b> A round in which the registry answered <c>429</c> or <c>503</c> (sent again by
/// <see cref="Registry.RegistryRetry"/>, or not) halves the number in flight at once, and holds.</item>
/// </list>
/// <para>
/// Never more than the ceiling (<c>--max-uploads</c>, default <see cref="SessionSyncService.DefaultMaxUploads"/>), and never
/// fewer than one. A pinned number (<c>--uploads</c>) turns all of it off, for diagnosing. Thread-safe.
/// </para>
/// </remarks>
internal sealed class UploadPacer
{
    /// <summary>How many uploads a measured run starts with.</summary>
    internal const int Start = 2;

    /// <summary>How much faster one more upload in flight must make it to keep it: 5%.</summary>
    internal const double Gain = 1.05;

    /// <summary>How far the rate at the same number in flight may fall before it backs off: to 75% of its peak.</summary>
    internal const double Slowdown = 0.75;

    /// <summary>How much longer than its shortest an upload may take, at the same number in flight, before it backs off: half again.</summary>
    internal const double LatencyRise = 1.5;

    /// <summary>How many rounds it holds before trying one more again.</summary>
    internal const int ProbeEvery = 6;

    /// <summary>The fewest finished uploads that make a round.</summary>
    internal const int MinRoundSamples = 4;

    // How far back the rate shown on the progress line looks.
    private static readonly TimeSpan RateWindow = TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();
    private readonly Queue<(long At, long Bytes)> _recent = new();
    private readonly TimeProvider _time;
    private readonly int _ceiling;
    private readonly bool _pinned;
    private readonly long _createdAt;
    private int _limit;
    private int _inFlight;
    private int _peak;

    // Completed and replaced each time an upload finishes, to wake those waiting for room.
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // When the last upload started, and how long one takes (a moving average). Uploads start no closer together than one's
    // time over the number in flight, so they are spread over it rather than sending together and then all waiting together:
    // uploads that start at once stay in step, and the uplink idles while every one of them waits for its answer.
    private long? _lastStart;
    private TimeSpan? _took;

    // The round being measured. It waits for the uploads let in before it to finish (_older), so it measures its own number
    // in flight alone; then it times from one finished upload to the last of its samples. _measuring: the first has finished.
    private int _roundId;
    private int _older;
    private bool _measuring;
    private long _measureStart;
    private int _samples;
    private long _bytes;
    private bool _throttled;
    private double _tookSum;

    private bool _growing = true;
    private bool _probing;
    private int _held;

    // What rounds at each number in flight measured, smoothed over rounds, since one round's rate swings by a tenth or more:
    // the rate, the time an upload took, the shortest that smoothed time has been, and the highest the rate has been.
    private readonly Dictionary<int, Measured> _at = [];

    private sealed class Measured
    {
        public double Rate;
        public double Took;
        public double BaseTook = double.MaxValue;
        public double PeakRate;
        public int Rounds;
    }

    /// <summary>A pacer that measures, between one and <paramref name="ceiling"/> in flight; or one fixed at <paramref name="pinned"/>.</summary>
    public UploadPacer(int ceiling, int? pinned, TimeProvider time)
    {
        _time = time;
        _ceiling = Math.Max(1, ceiling);
        _pinned = pinned is not null;
        _limit = pinned is { } fixedAt ? Math.Max(1, fixedAt) : Math.Min(Start, _ceiling);
        _createdAt = time.GetTimestamp();
    }

    /// <summary>How many uploads may be in flight now.</summary>
    public int Limit
    {
        get
        {
            lock (_gate)
                return _limit;
        }
    }

    /// <summary>The most uploads that were in flight at once.</summary>
    public int Peak
    {
        get
        {
            lock (_gate)
                return _peak;
        }
    }

    /// <summary>The bytes sent per second, as sent, over the last few seconds; <c>null</c> before anything has been sent.</summary>
    public double? Rate
    {
        get
        {
            lock (_gate)
            {
                var now = _time.GetTimestamp();
                Forget(now);
                if (_recent.Count == 0)
                    return null;
                // Over the window, or since the first upload began when that is sooner, but never less than a second.
                var seconds = Math.Clamp(_time.GetElapsedTime(_createdAt, now).TotalSeconds, 1, RateWindow.TotalSeconds);
                return _recent.Sum(r => r.Bytes) / seconds;
            }
        }
    }

    /// <summary>Waits for room under <see cref="Limit"/>, then holds one place until the returned upload is finished.</summary>
    public async Task<Upload> EnterAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task changed;
            TimeSpan delay;
            lock (_gate)
            {
                if (TryAdmit(out delay) is { } place)
                    return place;
                changed = _changed.Task;
            }

            // Room comes when an upload finishes, or when the spacing since the last start has passed.
            if (delay > TimeSpan.Zero)
                await Task.WhenAny(changed, Task.Delay(delay, _time, cancellationToken));
            else
                await changed.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Takes a place now when there is one; <c>null</c> otherwise. For a caller that polls.</summary>
    internal Upload? TryEnter()
    {
        lock (_gate)
            return TryAdmit(out _);
    }

    // Takes a place when there is room and the last upload started long enough ago, under the lock; else says how long until
    // the spacing allows one (zero when only a finished upload makes room).
    private Upload? TryAdmit(out TimeSpan delay)
    {
        delay = TimeSpan.Zero;
        if (_inFlight >= _limit)
            return null;

        var now = _time.GetTimestamp();
        if (_lastStart is { } last && _took is { } took)
        {
            var since = _time.GetElapsedTime(last, now);
            var spacing = took / _limit;
            if (since < spacing)
            {
                delay = spacing - since;
                return null;
            }
        }

        _lastStart = now;
        _inFlight++;
        _peak = Math.Max(_peak, _inFlight);
        return new Upload(this, now, _roundId);
    }

    private void Finish(Upload upload, long bytesSent, bool throttled)
    {
        lock (_gate)
        {
            _inFlight--;
            var now = _time.GetTimestamp();
            var took = _time.GetElapsedTime(upload.StartedAt, now);
            _took = _took is { } average ? average * 0.75 + took * 0.25 : took;
            if (bytesSent > 0)
                _recent.Enqueue((now, bytesSent));
            Forget(now);

            if (!_pinned)
            {
                // Only what started since the last change counts, so a burst of throttled answers to uploads sent before it
                // halves the number once, not once for each of them.
                if (upload.Round != _roundId)
                    _older--;
                else
                    _throttled |= throttled;

                if (_throttled)
                {
                    EndRound(0, 0);
                }
                else if (_older <= 0)
                {
                    if (!_measuring)
                    {
                        _measuring = true;
                        _measureStart = now;
                    }
                    else
                    {
                        _samples++;
                        _bytes += bytesSent;
                        _tookSum += took.TotalSeconds;
                        if (_samples >= Math.Max(MinRoundSamples, 3 * _limit))
                            EndRound(_bytes / _time.GetElapsedTime(_measureStart, now).TotalSeconds, _tookSum / _samples);
                    }
                }
            }

            var changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            changed.TrySetResult();
        }
    }

    // Decides the next limit from the round just measured, under the lock.
    // rate: the round's bytes per second as sent; unused when it was throttled. took: how long its uploads took, on average.
    private void EndRound(double rate, double took)
    {
        if (_throttled)
        {
            // The registry is full: halve, and hold there.
            _limit = Math.Max(1, _limit / 2);
            _growing = false;
            _probing = false;
            _held = 0;
            _at.Clear();
        }
        else
        {
            var now = Measure(_limit, rate, took);
            var fewer = _at.GetValueOrDefault(_limit - 1);
            if (_growing)
            {
                if (fewer is null || now.Rate >= fewer.Rate * Gain)
                {
                    if (_limit < _ceiling)
                        _limit++;
                    else
                        _growing = false;
                }
                else
                {
                    // One more added nothing worth having: the uplink is full. Stop growing. The first time, the last one stays:
                    // when the uplink is full it costs only a little waiting, while one too few leaves it idle, and a round's rate
                    // is too noisy to tell a small gain from none. A later try that gains nothing is taken back, so the number
                    // never creeps up.
                    if (_probing)
                        _limit--;
                    _growing = false;
                    _probing = false;
                    _held = 0;
                }
            }
            else if (now.Rounds > 1 && now.Took > now.BaseTook * LatencyRise && now.Rate < now.PeakRate * Slowdown)
            {
                // Each upload takes much longer than it did at this number in flight, and the rate fell with it: something else
                // shares the way. Take a quarter off, and measure afresh from there.
                _limit = Math.Max(1, _limit - Math.Max(1, _limit / 4));
                _at.Clear();
                _held = 0;
            }
            else if (++_held >= ProbeEvery && _limit < _ceiling)
            {
                // Try one more, in case the uplink has room again; it stays only if it is worth it.
                _growing = true;
                _probing = true;
                _limit++;
                _held = 0;
            }
        }

        _roundId++;
        _tookSum = 0;
        _older = _inFlight;
        _measuring = false;
        _samples = 0;
        _bytes = 0;
        _throttled = false;
    }

    // Folds a round into what is known of this number in flight.
    private Measured Measure(int limit, double rate, double took)
    {
        if (!_at.TryGetValue(limit, out var at))
            _at[limit] = at = new Measured { Rate = rate, Took = took };
        at.Rate = at.Rounds == 0 ? rate : (at.Rate + rate) / 2;
        at.Took = at.Rounds == 0 ? took : (at.Took + took) / 2;
        at.Rounds++;
        at.BaseTook = Math.Min(at.BaseTook, at.Took);
        at.PeakRate = Math.Max(at.PeakRate, at.Rate);
        return at;
    }

    private void Forget(long now)
    {
        while (_recent.TryPeek(out var oldest) && _time.GetElapsedTime(oldest.At, now) > RateWindow)
            _recent.Dequeue();
    }

    /// <summary>One upload's place in flight; <see cref="Done"/> gives it back and says what it sent.</summary>
    internal sealed class Upload
    {
        private readonly UploadPacer _pacer;
        private int _done;

        internal Upload(UploadPacer pacer, long startedAt, int round)
        {
            _pacer = pacer;
            StartedAt = startedAt;
            Round = round;
        }

        internal long StartedAt { get; }

        internal int Round { get; }

        /// <summary>Gives the place back. <paramref name="bytesSent"/> is the request's body as sent; <paramref name="throttled"/> whether the registry answered 429 or 503.</summary>
        public void Done(long bytesSent, bool throttled)
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                _pacer.Finish(this, bytesSent, throttled);
        }
    }
}
