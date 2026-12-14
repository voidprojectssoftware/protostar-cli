using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="ISessionDeleteService"/> and the question <see cref="SessionDeletePresenter"/> asks.</summary>
public sealed class SessionDeleteTests : IDisposable
{
    private const string Registry = "https://registry.test";
    private const string SessionId = "6f83525b-790f-4654-944d-ba3b0c96453e";
    private const string SubagentKey = SessionId + ".agent-ae75b028226c93701";
    private static readonly ClaudeCodeHarness Harness = new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand());

    private readonly string _root = Directory.CreateTempSubdirectory("pstar-delete-").FullName;
    private readonly Transcripts _api = new();
    private readonly Ledger _ledger = new();
    private SessionLookup _session = SessionLookups.Of(new StoredToken { Registry = Registry, AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) });
    private RegistryMeta _meta = MetaOnlyRegistry.Current with { Capabilities = [.. MetaOnlyRegistry.Current.Capabilities!, RegistryCapability.SessionDelete] };
    private RemoteTranscript _found = new() { Harness = "claude-code", Key = SessionId, Kind = "session", Title = "Fix the build", Length = 120 };

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ISessionDeleteService Sut() => new SessionDeleteService(
        new Reader(() => _found), new Tokens(() => _session), MetaOnlyRegistry.Capabilities(_meta), _api, _ledger, new Catalog(Harness));

    private Task<SessionDeleteTarget> Find(string id = SessionId) => Sut().FindAsync(Registry, null, _root, id, CancellationToken.None);

    private void WriteLocalSession()
    {
        var project = Path.Combine(_root, "projects", "-home-me-src-demo");
        Directory.CreateDirectory(Path.Combine(project, SessionId, "subagents"));
        File.WriteAllText(Path.Combine(project, SessionId + ".jsonl"), "{\"type\":\"user\"}\n");
        File.WriteAllText(Path.Combine(project, SessionId, "subagents", "agent-ae75b028226c93701.jsonl"), "{\"type\":\"user\"}\n");
    }

    [Fact]
    public async Task Deleting_a_session_records_it_deleted_for_this_machines_transcripts_and_leaves_the_files()
    {
        WriteLocalSession();
        var target = await Find();
        Assert.True(target.Found);
        Assert.Equal(2, target.Local.Count);

        var result = await Sut().DeleteAsync(target, CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal([SessionId], _api.Deleted);
        Assert.True(_ledger.Get(new Uri(Registry), "claude-code", SessionId)!.Deleted);
        Assert.True(_ledger.Get(new Uri(Registry), "claude-code", SubagentKey)!.Deleted);
        Assert.All(target.Local, t => Assert.True(File.Exists(t.Path)));
    }

    [Fact]
    public async Task A_subagent_is_refused_before_anything_is_deleted()
    {
        _found = _found with { Key = SubagentKey, Kind = "subagent", ParentKey = SessionId };

        var target = await Find(SubagentKey);

        Assert.False(target.Found);
        Assert.Equal(SessionDeleteRefusal.Subagent, target.Refusal);
    }

    [Fact]
    public async Task A_read_only_token_is_refused_before_anything_is_deleted()
    {
        _session = SessionLookups.ReadOnlyToken(Registry);

        var target = await Find();

        Assert.False(target.Found);
        Assert.Equal(SessionDeleteRefusal.ReadOnlyToken, target.Refusal);
    }

    [Fact]
    public async Task A_registry_without_session_delete_is_refused_by_name()
    {
        _meta = MetaOnlyRegistry.Current;

        var target = await Find();

        Assert.False(target.Found);
        Assert.Equal(SessionSyncFailure.Incompatible, target.Opened.Failure);
        Assert.Contains("deleting sessions", target.Opened.Detail);
    }

    [Fact]
    public async Task Yes_with_a_short_prefix_is_refused()
    {
        var target = await Find("6f83525b");

        Assert.Equal(1, SessionDeletePresenter.Confirm(target, "6f83525b", yes: true, inputRedirected: true));
        Assert.Equal(0, _api.Calls);
    }

    [Fact]
    public async Task Without_a_terminal_and_without_yes_nothing_is_deleted()
    {
        var target = await Find();

        Assert.Equal(1, SessionDeletePresenter.Confirm(target, SessionId, yes: false, inputRedirected: true));
    }

    [Fact]
    public async Task Yes_with_the_full_id_goes_ahead_whatever_its_case()
    {
        var target = await Find();

        Assert.Null(SessionDeletePresenter.Confirm(target, SessionId.ToUpperInvariant(), yes: true, inputRedirected: true));
    }

    // ── fakes ─────────────────────────────────────────────────────────────────────

    private sealed class Reader(Func<RemoteTranscript> found) : ISessionReader
    {
        public Task<SessionOpenResult> OpenAsync(string? registry, string? harnessId, string id, CancellationToken cancellationToken) =>
            Task.FromResult(new SessionOpenResult(
                SessionOpenOutcome.Found, SessionSyncFailure.None, null, new Uri(Registry),
                new OpenedSession(new Uri(Registry), "tok", new TranscriptDetail(found(), []), Harness), []));

        public IAsyncEnumerable<ShownEntry> ReadAsync(OpenedSession session, bool full, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Tokens(Func<SessionLookup> session) : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(session());
    }

    private sealed class Catalog(params IHarness[] harnesses) : IHarnessCatalog
    {
        public IReadOnlyList<IHarness> All => harnesses;
        public string KnownIds => string.Join(", ", harnesses.Select(h => h.Id));
        public IHarness? ById(string id) => harnesses.FirstOrDefault(h => h.Id == id);
    }

    private sealed class Ledger : ISessionLedger
    {
        private readonly Dictionary<string, SessionLedgerEntry> _entries = [];

        public SessionLedgerEntry? Get(Uri registry, string harness, string key) => _entries.GetValueOrDefault(harness + "/" + key);

        public void Save(Uri registry, string harness, string key, SessionLedgerEntry entry) => _entries[harness + "/" + key] = entry;

        public IDisposable? TryLock(Uri registry, string harness, string key) => throw new NotSupportedException();

        public void MarkFailed(Uri registry, FailedBackup backup) => throw new NotSupportedException();

        public IReadOnlyList<FailedBackup> FailedBackups(Uri registry) => [];

        public void ClearFailed(Uri registry, string harness, string key, DateTimeOffset before) => throw new NotSupportedException();
        public void MarkEnded(Uri registry, string harness, string key) => throw new NotSupportedException();

        public bool IsMarkedEnded(Uri registry, string harness, string key) => false;

        public void ClearEnded(Uri registry, string harness, string key) => throw new NotSupportedException();
    }

    private sealed class Transcripts : ITranscriptApi
    {
        public List<string> Deleted { get; } = [];
        public int Calls { get; private set; }

        public Task<ApiResult<bool>> EndedAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ApiResult<bool>> DeleteAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken)
        {
            Calls++;
            Deleted.Add(key);
            return Task.FromResult(ApiResult<bool>.Success(true));
        }

        public Task<ApiResult<IReadOnlyList<RemoteMachine>>> ListMachinesAsync(Uri registry, string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<bool>> RegisterMachineAsync(Uri registry, string accessToken, Guid id, string name, string operatingSystem, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<TranscriptPosition>> RegisterTranscriptAsync(
            Uri registry, string accessToken, LocalTranscript transcript, Guid machineId, Protostar.Cli.Projects.ProjectFacts? project, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AppendResult> AppendAsync(
            Uri registry, string accessToken, string harness, string key, int revision, long offset, Guid machineId, ReadOnlyMemory<byte> chunk, ChunkEncoding encoding, bool sessionEnded, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<TranscriptLookup>>> LookupAsync(Uri registry, string accessToken, IReadOnlyList<LocalTranscript> transcripts, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<RemoteTranscript>>> ListAsync(Uri registry, string accessToken, TranscriptListQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<TranscriptDetail>> GetAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<TranscriptDetail>> GetByIdAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<Stream>> OpenRedactedContentAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<SessionSkill>>> GetSkillsAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<SessionAgent>>> GetAgentsAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
