using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Sessions;

/// <summary>Deletes one backed-up session from the registry for good, for <c>protostar sessions delete</c>.</summary>
internal interface ISessionDeleteService
{
    /// <summary>Finds the session <paramref name="id"/> names, and what this machine holds of it, without changing anything.</summary>
    /// <param name="id">A whole session id, or a unique start of one, as <c>sessions show</c> takes it.</param>
    /// <param name="harnessHome">Override the harness config root where this machine's transcripts are looked for.</param>
    /// <remarks>
    /// Refuses a subagent (it goes with its session), a read-only access token, and a registry that does not list
    /// <c>session-delete</c>, before anything is deleted.
    /// </remarks>
    /// <param name="registryId">The id the registry gave the session (<c>--id</c>), found by it instead of <paramref name="id"/>.</param>
    Task<SessionDeleteTarget> FindAsync(string? registry, string? harnessId, string? harnessHome, string id, CancellationToken cancellationToken, Guid? registryId = null);

    /// <summary>Deletes the session <paramref name="target"/> found, then records in this machine's ledger that it is gone.</summary>
    /// <remarks>
    /// Never touches a local file. The ledger record is what stops this machine sending it again without asking; the
    /// registry refuses it from any other machine.
    /// </remarks>
    Task<SessionDeleteResult> DeleteAsync(SessionDeleteTarget target, CancellationToken cancellationToken);
}

/// <summary>Why a session cannot be deleted, before anything was asked.</summary>
internal enum SessionDeleteRefusal
{
    None,

    /// <summary>The id names a subagent, which is deleted only with its session.</summary>
    Subagent,

    /// <summary>The access token in use is read-only.</summary>
    ReadOnlyToken,
}

/// <summary>A session found to delete, or why not.</summary>
/// <param name="Opened">The lookup; its <see cref="SessionOpenResult.Session"/> is set when <see cref="Found"/>.</param>
/// <param name="Refusal">Why it may not be deleted from here, after it was found.</param>
/// <param name="Local">This machine's transcripts of the session, its subagents included; empty when it has none.</param>
internal sealed record SessionDeleteTarget(SessionOpenResult Opened, SessionDeleteRefusal Refusal, IReadOnlyList<LocalTranscript> Local)
{
    /// <summary>Whether the session was found and may be deleted.</summary>
    public bool Found => Opened.Outcome == SessionOpenOutcome.Found && Refusal == SessionDeleteRefusal.None;

    /// <summary>The session's record in the registry. Only when <see cref="Found"/>.</summary>
    public RemoteTranscript Session => Opened.Session!.Detail.Transcript;

    /// <summary>The session's subagents in the registry.</summary>
    public IReadOnlyList<RemoteTranscript> Subagents => Opened.Session!.Detail.Subagents;
}

/// <summary>What a delete did.</summary>
/// <param name="Error">Why the registry did not delete it; <c>null</c> when it is gone.</param>
internal sealed record SessionDeleteResult(SessionDeleteTarget Target, string? Error);

/// <summary>Production <see cref="ISessionDeleteService"/>.</summary>
/// <remarks>The session is found as <c>sessions show</c> finds it (<see cref="ISessionReader.OpenAsync"/>), so an id means the same to both.</remarks>
internal sealed class SessionDeleteService : ISessionDeleteService
{
    private readonly ISessionReader _reader;
    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly ITranscriptApi _api;
    private readonly ISessionLedger _ledger;
    private readonly IHarnessCatalog _catalog;

    public SessionDeleteService(
        ISessionReader reader, IAccessTokenProvider tokens, IRegistryCapabilities capabilities, ITranscriptApi api, ISessionLedger ledger,
        IHarnessCatalog catalog)
    {
        _reader = reader;
        _tokens = tokens;
        _capabilities = capabilities;
        _api = api;
        _ledger = ledger;
        _catalog = catalog;
    }

    /// <inheritdoc />
    public async Task<SessionDeleteTarget> FindAsync(
        string? registry, string? harnessId, string? harnessHome, string id, CancellationToken cancellationToken, Guid? registryId = null)
    {
        var opened = registryId is { } byId
            ? await _reader.OpenByIdAsync(registry, byId, cancellationToken)
            : await _reader.OpenAsync(registry, harnessId, id, cancellationToken);
        if (opened.Outcome != SessionOpenOutcome.Found)
            return new SessionDeleteTarget(opened, SessionDeleteRefusal.None, []);

        var found = opened.Session!;
        if (found.Detail.Transcript.Kind != "session")
            return new SessionDeleteTarget(opened, SessionDeleteRefusal.Subagent, []);

        if ((await _tokens.GetSessionAsync(found.Registry, cancellationToken)).ReadOnly)
            return new SessionDeleteTarget(opened, SessionDeleteRefusal.ReadOnlyToken, []);

        var check = await _capabilities.RequireListedAsync(found.Registry, cancellationToken, RegistryCapability.SessionDelete);
        if (!check.Ok)
            return new SessionDeleteTarget(SessionOpenResult.Fail(SessionSyncService.CheckFailure(check), check.Detail, found.Registry), SessionDeleteRefusal.None, []);

        return new SessionDeleteTarget(opened, SessionDeleteRefusal.None, Local(found.Detail.Transcript, harnessHome));
    }

    /// <inheritdoc />
    public async Task<SessionDeleteResult> DeleteAsync(SessionDeleteTarget target, CancellationToken cancellationToken)
    {
        var found = target.Opened.Session!;
        var deleted = await _api.DeleteAsync(found.Registry, found.AccessToken, target.Session.Harness, target.Session.Key, cancellationToken);
        if (!deleted.Ok && !deleted.TranscriptUnknown)
            return new SessionDeleteResult(target, deleted.Error);
        if (deleted.TranscriptUnknown)
            return new SessionDeleteResult(target, "The registry no longer holds it: it may have been deleted from another machine just now.");

        foreach (var transcript in target.Local)
            SessionSyncService.MarkDeleted(_ledger, found.Registry, transcript);
        return new SessionDeleteResult(target, null);
    }

    // The session's transcript and its subagents' on this machine, found the way a backup finds them.
    private List<LocalTranscript> Local(RemoteTranscript session, string? harnessHome) =>
        _catalog.ById(session.Harness) is IHarness harness and ISessionCapability sessions && harness.TryLocate(harnessHome, out var location)
            ? [.. sessions.LocateTranscripts(location).Where(t => t.Key == session.Key || t.ParentKey == session.Key)]
            : [];
}
