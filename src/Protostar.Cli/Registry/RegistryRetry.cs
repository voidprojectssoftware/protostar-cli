using System.Net;
using System.Text.RegularExpressions;

namespace Protostar.Cli.Registry;

/// <summary>Sends a registry request again when the registry throttled it (<c>429</c>) or its front door could not reach it (<c>502</c> to <c>504</c>).</summary>
/// <remarks>
/// <para>
/// A registry on AWS Lambda has a ceiling on how many requests it runs at once (reserved concurrency); past it, the function URL
/// answers <c>429</c>, and CloudFront sometimes <c>502</c>, <c>503</c> or <c>504</c> (cli#412). A sync sends many uploads in a
/// burst, so a few of them can meet the ceiling. Each such answer is sent again, at most <see cref="MaxAttempts"/> times in
/// all, after a backoff with jitter, or after the answer's <c>Retry-After</c> when it has one. The waits together never pass
/// <see cref="MaxWait"/>: a wait that would is not taken, and the last answer goes back to the caller, which reports it as
/// it always has. Any other answer, every other <c>4xx</c> included, goes back at once. A cancelled request stops waiting.
/// </para>
/// <para>
/// <b>What is sent again.</b> Only a request that is safe to repeat, since a <c>502</c> or <c>504</c> does not say the
/// registry did nothing. By method: <c>GET</c>, <c>HEAD</c>, <c>OPTIONS</c> and <c>PUT</c> (the registry's <c>PUT</c>s
/// register or overwrite, and content the same as the current version is unchanged). By route, the <c>POST</c>s the
/// registry answers the same way twice (<see cref="RepeatablePosts"/>): a transcript chunk (a second append at the same
/// position is refused with <c>409</c> and the registry's position, which the sync adopts), memory, skill, agent and
/// snapshot pushes (content already stored is answered unchanged), project resolution (finds or creates by the folder's
/// facts), and the read-only lookups. Never <c>DELETE</c> or <c>PATCH</c>, or another <c>POST</c>: a rename or a token
/// made twice is not the same as once. A body must also be one read from memory (<see cref="Resendable"/>), so a stream is
/// never sent half used up.
/// </para>
/// <para>
/// It sits outside <see cref="RegistryWakeUp"/>, which takes the first <c>503</c> from a registry that is waking up on its
/// own terms; this handler sees only what is left. Sign-in and token requests (the OpenID client's own handler) do not pass
/// through it.
/// </para>
/// </remarks>
internal sealed partial class RegistryRetry : DelegatingHandler
{
    /// <summary>The most times one request is sent, the first included.</summary>
    public const int MaxAttempts = 3;

    /// <summary>The most one request waits between its attempts, all waits together.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    /// <summary>The backoff before the first retry when the answer gives no <c>Retry-After</c>; it doubles for each one after.</summary>
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(1);

    private readonly TimeSpan _firstBackoff;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<double> _random;
    private readonly TimeProvider _time;

    /// <summary>A handler over <paramref name="inner"/> that waits in real time.</summary>
    public RegistryRetry(HttpMessageHandler inner)
        : this(inner, FirstBackoff, Task.Delay, Random.Shared.NextDouble, TimeProvider.System)
    {
    }

    /// <summary>For tests: its own backoff, delay, random source and clock.</summary>
    internal RegistryRetry(HttpMessageHandler inner, TimeSpan firstBackoff, Func<TimeSpan, CancellationToken, Task> delay, Func<double> random, TimeProvider time)
        : base(inner)
    {
        _firstBackoff = firstBackoff;
        _delay = delay;
        _random = random;
        _time = time;
    }

    /// <summary>Set on a request the registry answered <c>429</c> or <c>503</c> at least once, sent again or not: the registry is full.</summary>
    /// <remarks>A backup reads it to send fewer chunks at once (<see cref="Sessions.UploadPacer"/>).</remarks>
    public static readonly HttpRequestOptionsKey<bool> WasThrottled = new("protostar.registry-throttled");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        NoteThrottled(request, response);
        if (!Transient(response.StatusCode) || !Repeatable(request))
            return response;

        var waited = TimeSpan.Zero;
        for (var attempt = 1; attempt < MaxAttempts && Transient(response.StatusCode); attempt++)
        {
            var wait = RetryAfter(response) ?? Backoff(attempt);
            if (waited + wait > MaxWait)
                return response;

            response.Dispose();
            await _delay(wait, cancellationToken);
            waited += wait;
            response = await base.SendAsync(request, cancellationToken);
            NoteThrottled(request, response);
        }

        return response;
    }

    private static void NoteThrottled(HttpRequestMessage request, HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            request.Options.Set(WasThrottled, true);
    }

    /// <summary>Whether <paramref name="status"/> says the request may go through if sent again.</summary>
    internal static bool Transient(HttpStatusCode status) => status is
        HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    /// <summary>Whether <paramref name="request"/> is safe to send again and its body can be.</summary>
    internal static bool Repeatable(HttpRequestMessage request)
    {
        if (!Resendable(request.Content))
            return false;
        var method = request.Method;
        if (method == HttpMethod.Get || method == HttpMethod.Head || method == HttpMethod.Options || method == HttpMethod.Put)
            return true;
        return method == HttpMethod.Post && request.RequestUri is { } uri && RepeatablePosts().IsMatch(uri.AbsolutePath);
    }

    /// <summary>Whether a body can be sent twice: one read from memory can, one read from a stream may have been used up.</summary>
    internal static bool Resendable(HttpContent? content) => content switch
    {
        null or ByteArrayContent or System.Net.Http.Json.JsonContent => true,
        MultipartContent parts => parts.All(Resendable),
        _ => false,
    };

    // The registry's POST routes that answer a repeat as they answered the first (protostar-registry, read 2026-12-22).
    [GeneratedRegex(
        "^/v1/(transcripts/[^/]+/[^/]+/content|transcripts/lookup|memory|skills|agents|snapshots|projects/resolve|projects/lookup|sync-state)/?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex RepeatablePosts();

    // Exponential with equal jitter: half the step fixed, half random, so a burst of throttled uploads does not return together.
    private TimeSpan Backoff(int retry)
    {
        var step = _firstBackoff * Math.Pow(2, retry - 1);
        return step / 2 + step / 2 * _random();
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter is not { } after)
            return null;
        if (after.Delta is { } delta)
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (after.Date is { } date)
        {
            var until = date - _time.GetUtcNow();
            return until < TimeSpan.Zero ? TimeSpan.Zero : until;
        }

        return null;
    }
}
