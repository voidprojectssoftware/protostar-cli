using System.Collections.Concurrent;
using Protostar.Cli.Auth;

namespace Protostar.Cli.Registry;

/// <summary>The registry's answers about how this machine's copies of skills and agents stand, asked once per run.</summary>
/// <remarks>
/// <para>
/// A registry that lists <c>sync-state</c> decides the sync state rules (registry ADR 0007): whether a copy is up to date,
/// edited, stale, of a removed or replaced item, moved by a link, a copy of a removed version, or left behind by a link. A
/// command gathers every copy it will decide about, asks once (<see cref="AskAsync"/>), and reads the answers from the
/// returned <see cref="SyncStateBook"/>. Answers are kept for the rest of the process, so <c>protostar sync</c>, which asks
/// about every copy of both kinds before its first step, sends one request however many steps read them.
/// </para>
/// <para>
/// The CLI keeps only what depends on this machine: reading the harness's files, hashing them, and what its ledger says each
/// copy last synced as. A registry without <c>sync-state</c> (or one whose request fails) gets no book, and the CLI's own
/// copy of the rules decides as before. A copy the book has no answer for (one a pull renamed during the run, say) is
/// decided by those rules too, rather than asking again.
/// </para>
/// </remarks>
internal interface ISyncStateAnswers
{
    /// <summary>Whether the registry decides sync state: it lists <c>sync-state</c>.</summary>
    /// <remarks>Lets a caller skip work that only asking needs, such as resolving folders, for an older registry.</remarks>
    Task<bool> DecidesAsync(Uri registry, CancellationToken cancellationToken);

    /// <summary>Asks the registry about the questions not yet answered in this process, in one request, and returns every answer.</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry; a read-only one may ask.</param>
    /// <param name="questions">The copies; enumerated only when the registry decides sync state, so building them costs an older registry nothing.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The answers; <c>null</c> when the registry does not list <c>sync-state</c>, or did not answer.</returns>
    Task<SyncStateBook?> AskAsync(Uri registry, string accessToken, IEnumerable<SyncStateQuestion> questions, CancellationToken cancellationToken);

    /// <summary>Keeps what the registry is known to answer for <paramref name="question"/> after this run changed the copy's sync record.</summary>
    /// <remarks>
    /// A push the registry accepted makes the copy its item's current version (up to date); a copy a push recognised as a
    /// removed version is recorded as synced at it (removed). The pull later in the same run then reads that instead of
    /// asking again, so a whole sync sends one request. Kept only once the registry has been asked in this process: one
    /// without <c>sync-state</c> gets no book.
    /// </remarks>
    void Learned(Uri registry, SyncStateQuestion question, SyncStateAnswer answer);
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
    private readonly IRegistryCapabilities _capabilities;
    private readonly ConcurrentDictionary<Uri, ConcurrentDictionary<SyncStateQuestion, SyncStateAnswer>> _byRegistry = new();
    private readonly SemaphoreSlim _asking = new(1, 1);

    public SyncStateAnswers(ISyncStateApi api, IRegistryCapabilities capabilities)
    {
        _api = api;
        _capabilities = capabilities;
    }

    /// <inheritdoc />
    public async Task<bool> DecidesAsync(Uri registry, CancellationToken cancellationToken)
    {
        var check = await _capabilities.RequireAsync(registry, cancellationToken);
        return check.Ok && check.Supports(RegistryCapability.SyncState) == CapabilitySupport.Listed;
    }

    /// <inheritdoc />
    public async Task<SyncStateBook?> AskAsync(Uri registry, string accessToken, IEnumerable<SyncStateQuestion> questions, CancellationToken cancellationToken)
    {
        if (!await DecidesAsync(registry, cancellationToken))
            return null;

        await _asking.WaitAsync(cancellationToken);
        try
        {
            var known = _byRegistry.GetOrAdd(registry, _ => new ConcurrentDictionary<SyncStateQuestion, SyncStateAnswer>());
            var asking = questions.Distinct().Where(q => !known.ContainsKey(q)).ToList();
            foreach (var chunk in asking.Chunk(ISyncStateApi.MaxQuestions))
            {
                var answered = await _api.GetSyncStateAsync(registry, accessToken, chunk, cancellationToken);
                if (answered.Value is not { } answers)
                    return null;
                for (var i = 0; i < chunk.Length; i++)
                    known[chunk[i]] = answers[i];
            }

            return new SyncStateBook(known);
        }
        finally
        {
            _asking.Release();
        }
    }

    /// <inheritdoc />
    public void Learned(Uri registry, SyncStateQuestion question, SyncStateAnswer answer)
    {
        if (_byRegistry.TryGetValue(registry, out var known))
            known[question] = answer;
    }
}
