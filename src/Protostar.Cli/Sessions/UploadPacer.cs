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
/// flight, and lasts until a few more have (twice the limit, at least <see cref="MinRoundSamples"/>). Its throughput is the
/// bytes they sent, as sent (compressed), over that time.</item>
/// <item><b>Growing.</b> It starts at <see cref="Start"/> in flight. While a round with one more in flight is at least
/// <see cref="Gain"/> faster than the best so far, it adds one more. When one more adds less, the uplink is full: it steps
/// back to the best and holds there.</item>
/// <item><b>Holding.</b> When a round at the same number in flight is much slower than the best (<see cref="Slowdown"/>),
/// each request is taking longer, as when something else shares the uplink: it takes a quarter off (at least one) and
/// measures again. Every <see cref="ProbeEvery"/> rounds it tries one more again, in case the uplink has freed up.</item>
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

    /// <summary>How much faster a round with one more upload in flight must be to keep it: 10%.</summary>
    internal const double Gain = 1.10;

    /// <summary>How much slower than the best a round at the same number in flight may be before it backs off: to 75%.</summary>
    internal const double Slowdown = 0.75;

    /// <summary>How many rounds it holds before trying one more again.</summary>
    internal const int ProbeEvery = 6;

    /// <summary>The fewest finished uploads that make a round.</summary>
    internal const int MinRoundSamples = 3;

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

    private bool _growing = true;
    private double _best;
    private int _held;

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
                    EndRound(0);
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
                        if (_samples >= Math.Max(MinRoundSamples, 2 * _limit))
                            EndRound(_bytes / _time.GetElapsedTime(_measureStart, now).TotalSeconds);
                    }
                }
            }

            var changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            changed.TrySetResult();
        }
    }

    // Decides the next limit from the round just measured, under the lock.
    // rate: the round's bytes per second as sent; unused when it was throttled.
    private void EndRound(double rate)
    {
        if (_throttled)
        {
            _limit = Math.Max(1, _limit / 2);
            _growing = false;
            _best = 0;
            _held = 0;
        }
        else if (_growing)
        {
            if (rate >= _best * Gain)
            {
                _best = rate;
                if (_limit < _ceiling)
                    _limit++;
                else
                    _growing = false;
            }
            else
            {
                // One more added nothing worth having: the uplink is full. Step back to the best and hold.
                _limit = Math.Max(1, _limit - 1);
                _growing = false;
                _held = 0;
            }
        }
        else if (_best > 0 && rate < _best * Slowdown)
        {
            // Each request takes longer than it did at this number in flight: something else shares the way. Back off.
            _limit = Math.Max(1, _limit - Math.Max(1, _limit / 4));
            _best = rate;
            _held = 0;
        }
        else
        {
            _best = Math.Max(_best, rate);
            if (++_held >= ProbeEvery && _limit < _ceiling)
            {
                // Try one more, in case the uplink has room again; it stays only if it is worth it.
                _growing = true;
                _limit++;
                _held = 0;
            }
        }

        _roundId++;
        _older = _inFlight;
        _measuring = false;
        _samples = 0;
        _bytes = 0;
        _throttled = false;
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
