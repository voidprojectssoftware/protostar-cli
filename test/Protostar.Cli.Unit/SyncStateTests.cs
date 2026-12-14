using System.Net;
using System.Text;
using System.Text.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="ISyncStateAnswers"/>: when the registry is asked, how often, and what is kept.</summary>
public sealed class SyncStateAnswersTests
{
    private static readonly Uri Registry = new("https://registry.test");

    private static SyncStateQuestion Copy(string name, int version = 1, string hash = "ab") =>
        SyncStateQuestion.Of(SyncItemKind.Skill, name, null, version, hash.PadRight(64, '0'));

    [Fact]
    public async Task A_registry_without_sync_state_is_not_asked_and_gives_no_book()
    {
        var api = new FakeSyncStateApi();
        var sut = new SyncStateAnswers(api, MetaOnlyRegistry.Capabilities(MetaOnlyRegistry.Current));

        var book = await sut.AskAsync(Registry, "tok", [Copy("tidy")], CancellationToken.None);

        Assert.Null(book);
        Assert.Empty(api.Requests);
        Assert.False(await sut.DecidesAsync(Registry, CancellationToken.None));
    }

    [Fact]
    public async Task A_registry_that_lists_no_capabilities_is_not_asked()
    {
        var api = new FakeSyncStateApi();
        var sut = new SyncStateAnswers(api, MetaOnlyRegistry.Capabilities(new RegistryMeta { ApiMajors = [1] }));

        Assert.Null(await sut.AskAsync(Registry, "tok", [Copy("tidy")], CancellationToken.None));
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task Every_question_goes_in_one_request_and_is_not_asked_again()
    {
        var api = new FakeSyncStateApi();
        var sut = new SyncStateAnswers(api, FakeSyncStateApi.Capabilities());

        var first = await sut.AskAsync(Registry, "tok", [Copy("tidy"), Copy("notes"), Copy("tidy")], CancellationToken.None);
        var second = await sut.AskAsync(Registry, "tok", [Copy("notes"), Copy("tidy"), Copy("race")], CancellationToken.None);

        Assert.Equal([["tidy", "notes"], ["race"]], api.Requests.Select(r => r.Select(q => q.Name).ToArray()).ToArray());
        Assert.Equal(RegistrySyncState.UpToDate, first!.Of(Copy("tidy"))!.State);
        Assert.Equal(RegistrySyncState.UpToDate, second!.Of(Copy("race"))!.State);
        Assert.Null(second.Of(Copy("never-asked")));
    }

    [Fact]
    public async Task A_question_is_the_same_whatever_case_its_hash_is_in()
    {
        var api = new FakeSyncStateApi();
        var sut = new SyncStateAnswers(api, FakeSyncStateApi.Capabilities());

        await sut.AskAsync(Registry, "tok", [Copy("tidy", hash: "ab")], CancellationToken.None);
        var book = await sut.AskAsync(Registry, "tok", [Copy("tidy", hash: "AB")], CancellationToken.None);

        Assert.Single(api.Requests);
        Assert.NotNull(book!.Of(Copy("tidy", hash: "Ab")));
    }

    [Fact]
    public async Task A_failed_request_gives_no_book_and_a_later_ask_tries_again()
    {
        var api = new FakeSyncStateApi { Fail = true };
        var sut = new SyncStateAnswers(api, FakeSyncStateApi.Capabilities());

        Assert.Null(await sut.AskAsync(Registry, "tok", [Copy("tidy")], CancellationToken.None));
        api.Fail = false;
        Assert.NotNull((await sut.AskAsync(Registry, "tok", [Copy("tidy")], CancellationToken.None))!.Of(Copy("tidy")));
        Assert.Equal(2, api.Requests.Count);
    }

    [Fact]
    public async Task More_copies_than_one_request_takes_go_in_as_few_requests_as_fit()
    {
        var api = new FakeSyncStateApi();
        var sut = new SyncStateAnswers(api, FakeSyncStateApi.Capabilities());

        var book = await sut.AskAsync(Registry, "tok", Enumerable.Range(0, ISyncStateApi.MaxQuestions + 1).Select(i => Copy($"s{i}")), CancellationToken.None);

        Assert.Equal([ISyncStateApi.MaxQuestions, 1], api.Requests.Select(r => r.Count).ToArray());
        Assert.NotNull(book!.Of(Copy($"s{ISyncStateApi.MaxQuestions}")));
    }

    [Fact]
    public async Task A_copy_a_push_recorded_reads_as_it_was_learned_without_asking()
    {
        var api = new FakeSyncStateApi();
        var sut = new SyncStateAnswers(api, FakeSyncStateApi.Capabilities());
        await sut.AskAsync(Registry, "tok", [Copy("tidy")], CancellationToken.None);

        sut.Learned(Registry, Copy("tidy", version: 2, hash: "cd"), new SyncStateAnswer(RegistrySyncState.UpToDate, false));
        var book = await sut.AskAsync(Registry, "tok", [Copy("tidy", version: 2, hash: "cd")], CancellationToken.None);

        Assert.Single(api.Requests);
        Assert.Equal((RegistrySyncState.UpToDate, false), (book!.Of(Copy("tidy", version: 2, hash: "cd"))!.State, book.Of(Copy("tidy", version: 2, hash: "cd"))!.Edited));
    }
}

/// <summary>Contract tests for <see cref="RegistryApi.GetSyncStateAsync"/>: the request body and the answer, as the registry's <c>POST /v1/sync-state</c> has them.</summary>
public sealed class SyncStateApiTests
{
    private static readonly Uri Registry = new("https://registry.test");

    [Fact]
    public async Task Sends_each_copy_and_reads_every_field_of_each_answer()
    {
        var project = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        var folder = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
        var handler = new Handler(
            """
            {"items":[
              {"kind":"skill","name":"tidy","projectId":null,"baseVersion":1,"state":"stale","edited":true,
               "current":{"name":"tidy","projectId":null,"version":2,"contentHash":"CC","firstVersion":1},
               "movedTo":null,"lastVersion":null,"renamedTo":null,"copyOfVersion":null,"leftBehind":null},
              {"kind":"agent","name":"helper","projectId":"aaaaaaaa-0000-0000-0000-000000000001","baseVersion":1,"state":"removed","edited":null,
               "current":null,"movedTo":null,"lastVersion":2,"renamedTo":"critic","copyOfVersion":null,"leftBehind":"removed"},
              {"kind":"agent","name":"notes","projectId":"aaaaaaaa-0000-0000-0000-000000000001","baseVersion":1,"state":"movedToProject","edited":false,
               "current":{"name":"notes","projectId":"bbbbbbbb-0000-0000-0000-000000000002","version":1,"contentHash":"DD","firstVersion":1},
               "movedTo":{"id":"bbbbbbbb-0000-0000-0000-000000000002","name":"demo"},"lastVersion":null,"renamedTo":null,"copyOfVersion":null,"leftBehind":null}
            ]}
            """);
        using var api = new RegistryApi(handler);

        var result = await api.GetSyncStateAsync(Registry, "tok",
        [
            SyncStateQuestion.Of(SyncItemKind.Skill, "tidy", null, 1, new string('a', 64)),
            SyncStateQuestion.Of(SyncItemKind.Agent, "helper", project, 1, new string('b', 64), folder),
            SyncStateQuestion.Of(SyncItemKind.Agent, "notes", project, null, new string('c', 64)),
        ], CancellationToken.None);

        Assert.Equal((HttpMethod.Post, "/v1/sync-state", "Bearer tok"), (handler.Method, handler.Path, handler.Authorization));
        using var sent = JsonDocument.Parse(handler.Body!);
        var items = sent.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(
            ["skill|tidy||1|" + new string('A', 64) + "|", "agent|helper|" + project + "|1|" + new string('B', 64) + "|" + folder, "agent|notes|" + project + "|0|" + new string('C', 64) + "|"],
            items.Select(i => string.Join('|', i.GetProperty("kind").GetString(), i.GetProperty("name").GetString(),
                i.TryGetProperty("projectId", out var p) ? p.GetString() : "", i.GetProperty("baseVersion").GetInt32(), i.GetProperty("contentHash").GetString(),
                i.TryGetProperty("folderProjectId", out var f) ? f.GetString() : "")).ToArray());

        var answers = result.Value!;
        Assert.Equal(new SyncStateAnswer(RegistrySyncState.Stale, true, new SyncStateCurrent("tidy", null, 2, "CC", 1)), answers[0]);
        Assert.Equal(new SyncStateAnswer(RegistrySyncState.Removed, null, LastVersion: 2, RenamedTo: "critic", LeftBehind: LeftBehindFate.Removed), answers[1]);
        Assert.Equal(new SyncStateAnswer(RegistrySyncState.MovedToProject, false, new SyncStateCurrent("notes", folder, 1, "DD", 1), new SyncStateProject(folder, "demo")), answers[2]);
    }

    [Fact]
    public async Task A_refused_request_says_why()
    {
        var handler = new Handler("""{"title":"items[0] needs `contentHash`."}""", HttpStatusCode.BadRequest, "application/problem+json");
        using var api = new RegistryApi(handler);

        var result = await api.GetSyncStateAsync(Registry, "tok", [SyncStateQuestion.Of(SyncItemKind.Skill, "tidy", null, 0, new string('a', 64))], CancellationToken.None);

        Assert.Null(result.Value);
        Assert.True(result.Refused);
        Assert.Contains("contentHash", result.Error);
    }

    [Fact]
    public async Task An_answer_short_of_the_copies_asked_is_not_used()
    {
        using var api = new RegistryApi(new Handler("""{"items":[]}"""));

        var result = await api.GetSyncStateAsync(Registry, "tok", [SyncStateQuestion.Of(SyncItemKind.Skill, "tidy", null, 0, new string('a', 64))], CancellationToken.None);

        Assert.Null(result.Value);
        Assert.NotNull(result.Error);
    }

    private sealed class Handler(string response, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "application/json") : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }
        public string? Authorization { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri!.AbsolutePath;
            Authorization = request.Headers.Authorization?.ToString();
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(response, Encoding.UTF8, mediaType) };
        }
    }
}

/// <summary>A registry's <c>POST /v1/sync-state</c> in memory: answers each copy with <see cref="Answer"/> and keeps every request.</summary>
internal sealed class FakeSyncStateApi : ISyncStateApi
{
    /// <summary>Every request, in order: the copies it asked about.</summary>
    public List<IReadOnlyList<SyncStateQuestion>> Requests { get; } = [];

    /// <summary>The answer for one copy; up to date unless a test says otherwise.</summary>
    public Func<SyncStateQuestion, SyncStateAnswer> Answer { get; set; } = _ => new SyncStateAnswer(RegistrySyncState.UpToDate, null);

    /// <summary>When true, the registry does not answer.</summary>
    public bool Fail { get; set; }

    /// <summary>Capabilities of a registry that decides sync state, with everything else the commands ask for.</summary>
    public static IRegistryCapabilities Capabilities() =>
        MetaOnlyRegistry.Capabilities(new RegistryMeta
        {
            ApiMajors = [1],
            Capabilities =
            [
                .. MetaOnlyRegistry.Current.Capabilities!, RegistryCapability.SkillTombstoneHashes, RegistryCapability.AgentTombstoneHashes,
                RegistryCapability.SyncState,
            ],
        });

    public Task<ApiResult<IReadOnlyList<SyncStateAnswer>>> GetSyncStateAsync(
        Uri registry, string accessToken, IReadOnlyList<SyncStateQuestion> questions, CancellationToken cancellationToken)
    {
        Requests.Add(questions);
        return Task.FromResult(Fail
            ? ApiResult<IReadOnlyList<SyncStateAnswer>>.Fail("down")
            : ApiResult<IReadOnlyList<SyncStateAnswer>>.Success([.. questions.Select(Answer)]));
    }
}

/// <summary>A registry without <c>sync-state</c>, as far as <see cref="ISyncStateAnswers"/> goes: never asked, so the CLI's own rules decide.</summary>
internal sealed class NoSyncState : ISyncStateAnswers
{
    public static readonly NoSyncState Instance = new();

    public Task<bool> DecidesAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task<SyncStateBook?> AskAsync(Uri registry, string accessToken, IEnumerable<SyncStateQuestion> questions, CancellationToken cancellationToken) =>
        Task.FromResult<SyncStateBook?>(null);

    public void Learned(Uri registry, SyncStateQuestion question, SyncStateAnswer answer)
    {
    }
}

/// <summary>An <see cref="IAccessTokenProvider"/> that always gives <paramref name="lookup"/>.</summary>
internal sealed class SessionOf(SessionLookup lookup) : IAccessTokenProvider
{
    /// <summary>No session: what a step that is never asked for one can be given.</summary>
    public static readonly SessionOf None = new(SessionLookups.Of(null));

    public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(lookup);
}
