using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;

namespace Protostar.Cli.Registry;

/// <summary>Retries a registry request once when the registry looks asleep: the first contact timed out, or it answered 503.</summary>
/// <remarks>
/// <para>
/// A registry on AWS Lambda over an Aurora database that pauses when idle (registry ADR 0015) takes 15 s to answer the first
/// request after a pause, and 30 s or more after a long one. That first request is the one most likely to time out, or to be
/// answered <c>503</c> by the front door. Each is taken once per registry per process for "waking up": the request is sent
/// again, now with the rest of its client's timeout (<see cref="Patience"/> where the caller sets its own), which is longer.
/// </para>
/// <para>
/// <b>First contact.</b> Until a registry has answered anything in this process, an idempotent request to it (<c>GET</c>,
/// <c>HEAD</c>) waits at most <see cref="FirstWait"/> before it is taken for one that woke the registry. That request is
/// <c>/v1/meta</c> or the sign-in's discovery document, both small, so a healthy registry answers it well within. A later
/// request is never cut short: a slow upload is not a sleeping registry.
/// </para>
/// <para>
/// <b>What is sent again.</b> After a timeout, only an idempotent request, since one that timed out may have been done. After
/// a <c>503</c>, which says nothing was done, any request whose body can be sent twice. Never a request the caller cancelled:
/// a hook's own deadline still ends it (it skips, and the next run sends what it did not), so a hook never blocks a session
/// for longer than it did.
/// </para>
/// <para>
/// One budget per registry, shared by every client in the process (<see cref="Shared"/>): the registry's own, sign-in's and
/// the MCP bridge's probe. Once spent, or once the registry has answered, requests go through untouched.
/// </para>
/// </remarks>
internal sealed class RegistryWakeUp : DelegatingHandler
{
    /// <summary>How long the first request to a registry waits before it is taken for one that woke it.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(15);

    /// <summary>How long a request sent again to a registry that is waking up may wait, where the caller bounds it itself.</summary>
    /// <remarks>Aurora resumes in about 15 s, 30 s or more after a long pause (registry ADR 0015).</remarks>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // How long to let a registry that answered 503 go on waking before asking again.
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    /// <summary>The state every client in this process shares.</summary>
    public static WakeUpState Shared { get; } = new();

    private readonly WakeUpState _state;
    private readonly TimeSpan _firstWait;
    private readonly TimeSpan _pause;

    /// <summary>A handler over <paramref name="inner"/> that shares <see cref="Shared"/>.</summary>
    public RegistryWakeUp(HttpMessageHandler inner)
        : this(inner, Shared, FirstWait, Pause)
    {
    }

    /// <summary>For tests: its own state and waits.</summary>
    internal RegistryWakeUp(HttpMessageHandler inner, WakeUpState state, TimeSpan firstWait, TimeSpan pause)
        : base(inner)
    {
        _state = state;
        _firstWait = firstWait;
        _pause = pause;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var registry = request.RequestUri is { } uri ? uri.GetLeftPart(UriPartial.Authority) : string.Empty;
        if (_state.Spent(registry))
            return await base.SendAsync(request, cancellationToken);

        var idempotent = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head;
        using var first = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (idempotent && !_state.Heard(registry))
            first.CancelAfter(_firstWait);

        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, first.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && first.IsCancellationRequested && _state.Spend(registry))
        {
            // The registry did not answer the first contact in time: it is waking up. Asked again with the rest of the timeout.
            return await base.SendAsync(request, cancellationToken);
        }

        if (response.StatusCode != HttpStatusCode.ServiceUnavailable)
        {
            _state.Hear(registry);
            return response;
        }

        if (!Resendable(request.Content) || !_state.Spend(registry))
            return response;

        response.Dispose();
        await Task.Delay(_pause, cancellationToken);
        return await base.SendAsync(request, cancellationToken);
    }

    // A body read from memory can be sent again; one read from a stream may have been used up.
    private static bool Resendable(HttpContent? content) => content switch
    {
        null or ByteArrayContent or JsonContent => true,
        MultipartContent parts => parts.All(Resendable),
        _ => false,
    };
}

/// <summary>Which registries a process has heard from, and which have had their one wake-up retry.</summary>
internal sealed class WakeUpState
{
    private readonly ConcurrentDictionary<string, bool> _heard = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _spent = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="registry"/> has answered a request in this process.</summary>
    public bool Heard(string registry) => _heard.ContainsKey(registry);

    /// <summary>Records that <paramref name="registry"/> answered.</summary>
    public void Hear(string registry) => _heard.TryAdd(registry, true);

    /// <summary>Whether <paramref name="registry"/> has had its retry.</summary>
    public bool Spent(string registry) => _spent.ContainsKey(registry);

    /// <summary>Takes <paramref name="registry"/>'s one retry; <c>false</c> when it was taken already.</summary>
    public bool Spend(string registry) => _spent.TryAdd(registry, true);
}
