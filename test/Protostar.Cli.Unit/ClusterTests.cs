using System.Net;
using System.Text;
using Protostar.Cli.Auth;
using Protostar.Cli.Clusters;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>How <c>clusters add</c> and <c>remove</c> read items, what they send, and the commands they suggest.</summary>
public sealed class ClusterTests
{
    private const string Url = "https://registry.example";
    private static readonly Guid ProjectId = Guid.Parse("84ae7ab4-363a-4328-b80c-81c5f6495764");

    [Theory]
    [InlineData("notes", null, "notes")]
    [InlineData("skill:notes", "Skill", "notes")]
    [InlineData("Agent:planner", "Agent", "planner")]
    [InlineData("project:github.com/example/demo", "Project", "github.com/example/demo")]
    [InlineData("skill:agent:odd", "Skill", "agent:odd")]
    [InlineData("plugin:notes", null, "plugin:notes")]
    public void Only_the_three_kinds_are_prefixes(string typed, string? kind, string name)
    {
        var item = ClusterItemSyntax.Parse(typed);

        Assert.Equal((kind, name), (item.Kind?.ToString(), item.Name));
    }

    [Theory]
    [InlineData("Skill", "notes", true, "skill:notes")]
    [InlineData("Agent", "two words", true, "agent:two words")]
    [InlineData("Project", "github.com/example/demo", true, "project:github.com/example/demo")]
    [InlineData("Project", "github.com/example/demo", false, "project:84ae7ab4-363a-4328-b80c-81c5f6495764")]
    [InlineData("Project", "demo (/home/alice/demo)", true, "project:84ae7ab4-363a-4328-b80c-81c5f6495764")]
    public void A_candidate_is_written_so_that_it_names_one_item(string kind, string name, bool unique, string expected) =>
        Assert.Equal(expected, ClusterItemSyntax.Write(new ClusterCandidate(Enum.Parse<ClusterItemKind>(kind), ProjectId, name, unique)));

    [Fact]
    public void The_suggested_command_is_the_typed_one_with_only_that_item_changed()
    {
        var typed = new ClusterMembersCommandLine("add", "laptop", ["notes", "reviewer", "agent:two words"], Url);

        var line = typed.With(new ClusterItem(null, "reviewer"), new ClusterCandidate(ClusterItemKind.Agent, ProjectId, "reviewer", true));

        Assert.Equal($"protostar clusters add laptop notes agent:reviewer 'agent:two words' --registry {Url}", ShellWord.Line(line));
    }

    [Fact]
    public async Task Adding_sends_names_with_the_kinds_that_were_typed_and_this_folders_project_by_id()
    {
        var registry = new Handler(HttpStatusCode.OK, """{"cluster":{"name":"laptop","skills":[{"id":"84ae7ab4-363a-4328-b80c-81c5f6495764","name":"notes"}]},"changed":[{"kind":"skill","name":"notes"}],"unchanged":[]}""");

        var run = await Service(registry, new Projects(ProjectId)).AddAsync(Url, "laptop", ["notes", "agent:planner", "project:."], ".", default);

        Assert.Equal("POST /v1/clusters/laptop/members", registry.Asked);
        Assert.Equal("""{"items":[{"name":"notes"},{"kind":"agent","name":"planner"},{"kind":"project","name":"84ae7ab4-363a-4328-b80c-81c5f6495764"}]}""", registry.Body);
        Assert.True(run.Ok);
        Assert.Equal("notes", Assert.Single(run.Value!.Cluster.Skills).Name);
        Assert.Equal(new ClusterItem(ClusterItemKind.Skill, "notes"), Assert.Single(run.Value.Changed));
    }

    [Fact]
    public async Task A_folder_with_no_project_in_the_registry_changes_nothing()
    {
        var registry = new Handler(HttpStatusCode.OK, "{}");

        var run = await Service(registry, new Projects(null)).AddAsync(Url, "laptop", ["notes", "project:."], ".", default);

        Assert.False(run.Ok);
        Assert.Contains("not in the registry yet", run.Refusal!.Title);
        Assert.Null(registry.Asked);
    }

    [Fact]
    public async Task A_refused_item_comes_back_with_its_candidates()
    {
        var registry = new Handler(HttpStatusCode.Conflict, """
            {"type":"https://protostar.dev/problems/cluster-item-ambiguous","title":"Say which.","item":{"kind":null,"name":"x"},
             "candidates":[{"kind":"project","id":"84ae7ab4-363a-4328-b80c-81c5f6495764","name":"x","nameIsUnique":false}]}
            """);

        var run = await Service(registry).RemoveAsync(Url, "laptop", ["x"], ".", default);

        Assert.Equal("POST /v1/clusters/laptop/members/remove", registry.Asked);
        Assert.Equal(new ClusterItem(null, "x"), run.Refusal!.Item);
        Assert.Equal(new ClusterCandidate(ClusterItemKind.Project, ProjectId, "x", false), Assert.Single(run.Refusal.Candidates!));
    }

    private const string UnknownCluster = """{"type":"https://protostar.dev/problems/unknown-cluster","title":"You have no cluster named 'desk'."}""";

    [Fact]
    public async Task Adding_to_a_cluster_you_do_not_have_creates_it_then_adds()
    {
        // cli#326: a tester expected `clusters add` to make the cluster, and was told only that it did not exist.
        var registry = new Script(
            (HttpStatusCode.NotFound, UnknownCluster),
            (HttpStatusCode.Created, """{"name":"desk"}"""),
            (HttpStatusCode.OK, """{"cluster":{"name":"desk","skills":[{"id":"84ae7ab4-363a-4328-b80c-81c5f6495764","name":"notes"}]},"changed":[{"kind":"skill","name":"notes"}],"unchanged":[]}"""));

        var run = await Service(registry).AddAsync(Url, "desk", ["notes"], ".", default);

        Assert.Equal(["POST /v1/clusters/desk/members", "POST /v1/clusters", "POST /v1/clusters/desk/members"], registry.Asked);
        Assert.True(run.Ok);
        Assert.True(run.Value!.Created);
        Assert.Equal(new ClusterItem(ClusterItemKind.Skill, "notes"), Assert.Single(run.Value.Changed));
    }

    [Fact]
    public async Task A_cluster_created_for_items_the_registry_then_refuses_is_deleted_again()
    {
        var registry = new Script(
            (HttpStatusCode.NotFound, UnknownCluster),
            (HttpStatusCode.Created, """{"name":"desk"}"""),
            (HttpStatusCode.NotFound, """{"type":"https://protostar.dev/problems/cluster-item-ambiguous","title":"You have no skill named 'nope'.","item":{"kind":null,"name":"nope"},"candidates":[]}"""),
            (HttpStatusCode.NoContent, ""));

        var run = await Service(registry).AddAsync(Url, "desk", ["nope"], ".", default);

        Assert.Equal(["POST /v1/clusters/desk/members", "POST /v1/clusters", "POST /v1/clusters/desk/members", "DELETE /v1/clusters/desk"], registry.Asked);
        Assert.False(run.Ok);
        Assert.Equal(new ClusterItem(null, "nope"), run.Refusal!.Item);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public async Task A_name_that_would_lead_to_another_endpoint_is_never_sent(string name)
    {
        var registry = new Handler(HttpStatusCode.OK, "[]");

        var run = await Service(registry).DeleteAsync(Url, name, default);

        Assert.Equal(ClusterRefusal.UnknownCluster, run.Refusal!.Type);
        Assert.Null(registry.Asked);
    }

    [Fact]
    public async Task A_registry_that_lists_no_capabilities_is_too_old()
    {
        var run = await Service(new Handler(HttpStatusCode.OK, "[]"), meta: new RegistryMeta { ApiMajors = [1] }).ListAsync(Url, default);

        Assert.Equal((false, SessionSyncFailure.Incompatible), (run.Ok, run.Failure));
        Assert.Contains("too old for clusters", run.Detail);
    }

    private static ClusterService Service(HttpMessageHandler registry, Projects? projects = null, RegistryMeta? meta = null) => new(
        new Tokens(), MetaOnlyRegistry.Capabilities(meta ?? new RegistryMeta { ApiMajors = [1], Capabilities = [RegistryCapability.Clusters] }),
        new RegistryApi(registry), projects ?? new Projects(null), new NotGit(), new Machine());

    private sealed class Handler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? Asked { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = $"{request.Method} {request.RequestUri!.AbsolutePath}";
            Body = request.Content is { } content ? await content.ReadAsStringAsync(cancellationToken) : null;
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, status == HttpStatusCode.OK ? "application/json" : "application/problem+json"),
            };
        }
    }

    // Answers each request with the next of the answers, in order, and keeps every request line.
    private sealed class Script(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        private int _next;

        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            var (status, body) = answers[_next++];
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, (int)status < 300 ? "application/json" : "application/problem+json"),
            });
        }
    }

    private sealed class Projects(Guid? id) : IProjectApi
    {
        public Task<ApiResult<RemoteProject>> ResolveProjectAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<RemoteProject>.Success(new RemoteProject { ProjectId = id, Name = "demo" }));

        public Task<ApiResult<ProjectLinkChange>> LinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, string project, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<ProjectLinkChange>> UnlinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<RemoteProjectListing>>> ListProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<ProjectRename>> RenameProjectAsync(Uri registry, string accessToken, string project, string name, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NotGit : IProjectFactsResolver
    {
        public ProjectFacts Resolve(string workingDirectory) => ProjectFacts.NotGit(workingDirectory, workingDirectory);
    }

    private sealed class Machine : IMachineIdentity
    {
        public MachineInfo Get() => new(ProjectId, "test", "linux");

        public bool IsRegisteredWith(Uri registry) => true;

        public void ForgetRegistration(Uri registry) => throw new NotSupportedException();

        public void Rename(string name) => throw new NotSupportedException();

        public void MarkRegistered(Uri registry)
        {
        }
    }

    private sealed class Tokens : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) =>
            Task.FromResult(new SessionLookup(SessionState.Current, new StoredToken { Registry = Url, AccessToken = "token", ExpiresAtUtc = DateTimeOffset.MaxValue }));
    }
}
