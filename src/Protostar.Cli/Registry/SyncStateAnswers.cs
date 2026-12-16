using System.Collections.Concurrent;

namespace Protostar.Cli.Registry;

/// <summary>The registry's answers about how this machine's copies of skills and agents stand, asked once per run.</summary>
/// <remarks>
/// <para>
/// The registry alone decides the sync state rules (registry ADR 0007): whether a copy is up to date, edited, stale, of a
/// removed or replaced item, moved by a link, a copy of a removed version, or left behind by a link. A command gathers every
/// copy it will decide about, asks once (<see cref="AskAsync"/>), and reads the answers from the returned
/// <see cref="SyncStateBook"/>. Answers are kept for the rest of the process, so <c>protostar sync</c>, which asks about every
/// copy of both kinds before its first step, sends one request however many steps read them.
/// </para>
/// <para>
/// The CLI keeps only what depends on this machine: reading the harness's files, hashing them, and what its ledger says each
/// copy last synced as. A failed request fails the command that asked, like any other failed read, before it writes
/// anything. A copy the book has no answer for (one a pull renamed earlier in the run, say) is asked about in one follow-up
/// request; a copy still unanswered after that is reported as unknown and left as it is, never guessed.
/// </para>
/// </remarks>
internal interface ISyncStateAnswers
{
    /// <summary>Asks the registry about the questions not yet answered in this process, in one request, and returns every answer.</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry; a read-only one may ask.</param>
    /// <param name="questions">The copies.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>Every answer known in this process, or why the registry did not answer.</returns>
    Task<SyncStateAsked> AskAsync(Uri registry, string accessToken, IEnumerable<SyncStateQuestion> questions, CancellationToken cancellationToken);

    /// <summary>Keeps what the registry is known to answer for <paramref name="question"/> after this run changed the copy's sync record.</summary>
    /// <remarks>
    /// A push the registry accepted makes the copy its item's current version (up to date); a copy a push recognised as a
    /// removed version is recorded as synced at it (removed). The pull later in the same run then reads that instead of
    /// asking again, so a whole sync sends one request.
    /// </remarks>
    void Learned(Uri registry, SyncStateQuestion question, SyncStateAnswer answer);
}

/// <summary>What asking the registry about this machine's copies gave: the answers, or why there are none.</summary>
/// <param name="Book">The answers; <c>null</c> when the registry did not answer.</param>
/// <param name="Error">Why the registry did not answer; <c>null</c> when it did.</param>
internal sealed record SyncStateAsked(SyncStateBook? Book, string? Error)
{
    /// <summary>Whether the registry answered.</summary>
    public bool Ok => Book is not null;

    /// <summary>The registry answered with <paramref name="book"/>.</summary>
    public static SyncStateAsked Answered(SyncStateBook book) => new(book, null);

    /// <summary>The registry did not answer, for <paramref name="error"/>.</summary>
    public static SyncStateAsked Failed(string? error) => new(null, error ?? "The registry did not answer.");
}

/// <summary>The answers the registry gave in this process, to look copies up in.</summary>
internal sealed class SyncStateBook
{
    private readonly ConcurrentDictionary<SyncStateQuestion, SyncStateAnswer> _answers;

    internal SyncStateBook(ConcurrentDictionary<SyncStateQuestion, SyncStateAnswer> answers) => _answers = answers;

    /// <summary>The registry's answer for <paramref name="question"/>; <c>null</c> when it was not asked (or there is no question).</summary>
    public SyncStateAnswer? Of(SyncStateQuestion? question) =>
        question is not null && _answers.TryGetValue(question, out var answer) ? answer : null;
}

/// <summary>Production <see cref="ISyncStateAnswers"/>.</summary>
internal sealed class SyncStateAnswers : ISyncStateAnswers
{
    private readonly ISyncStateApi _api;
    private readonly IRegistryCapabilities? _capabilities;
    private readonly ConcurrentDictionary<Uri, ConcurrentDictionary<SyncStateQuestion, SyncStateAnswer>> _byRegistry = new();
    private readonly SemaphoreSlim _asking = new(1, 1);

    /// <param name="api">Asks the registry.</param>
    /// <param name="capabilities">
    /// Checked before the first question, so a registry this CLI will not use is refused (cli#372) before anything is sent to it,
    /// as every command's first request is; <c>null</c> in tests that build the answers over a fake registry.
    /// </param>
    public SyncStateAnswers(ISyncStateApi api, IRegistryCapabilities? capabilities = null)
    {
        _api = api;
        _capabilities = capabilities;
    }

    /// <inheritdoc />
    public async Task<SyncStateAsked> AskAsync(Uri registry, string accessToken, IEnumerable<SyncStateQuestion> questions, CancellationToken cancellationToken)
    {
        // Read from the cache /v1/meta is kept in, so this costs one request per process at most.
        if (_capabilities is not null)
            await _capabilities.RequireAsync(registry, cancellationToken);
        await _asking.WaitAsync(cancellationToken);
        try
        {
            var known = Known(registry);
            var asking = questions.Distinct().Where(q => !known.ContainsKey(q)).ToList();
            foreach (var chunk in asking.Chunk(ISyncStateApi.MaxQuestions))
            {
                var answered = await _api.GetSyncStateAsync(registry, accessToken, chunk, cancellationToken);
                if (answered.Value is not { } answers)
                    return SyncStateAsked.Failed(answered.Error);
                for (var i = 0; i < chunk.Length; i++)
                    known[chunk[i]] = answers[i];
            }

            return SyncStateAsked.Answered(new SyncStateBook(known));
        }
        finally
        {
            _asking.Release();
        }
    }

    /// <inheritdoc />
    public void Learned(Uri registry, SyncStateQuestion question, SyncStateAnswer answer) => Known(registry)[question] = answer;

    private ConcurrentDictionary<SyncStateQuestion, SyncStateAnswer> Known(Uri registry) =>
        _byRegistry.GetOrAdd(registry, _ => new ConcurrentDictionary<SyncStateQuestion, SyncStateAnswer>());
}
