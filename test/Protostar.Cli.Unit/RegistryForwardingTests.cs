using System.Text.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Mcp;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary><c>protostar mcp</c> as a proxy (cli#226, registry ADR 0007): when it forwards, with which token, and the one argument it rewrites.</summary>
public sealed class RegistryForwardingTests
{
    private const string Url = "http://registry.test";
    private static readonly Guid FolderProjectId = Guid.Parse("05839cde-47ab-4dc6-b7a4-8f1060c9d1a0");

    private static readonly StoredToken BrowserSession = new()
    {
        Registry = Url,
        AccessToken = "api-token",
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
    };

    private static RegistryMeta Lists(params string[] capabilities) => new() { ApiMajors = [1], Capabilities = capabilities };

    // A registry this CLI uses (cli#372): 0.14.0, listing every capability that release lists, mcp-endpoint among them.
    private static RegistryMeta Current => new() { Version = "0.14.0", ApiMajors = [1], Capabilities = [.. MinimumRegistry.Capabilities] };

    [Fact]
    public async Task A_registry_older_than_0_14_0_is_not_forwarded_to_and_the_local_server_says_why()
    {
        // It lists mcp-endpoint, but is a release this CLI refuses (cli#372): nothing is connected, and every tool refuses with the reason.
        var forwarding = Forwarding(Current with { Version = "0.13.0" }, SessionLookups.Of(BrowserSession));

        var plan = await forwarding.ConnectAsync(Url, CancellationToken.None);

        Assert.Null(plan.Client);
        Assert.Contains("needs registry 0.14.0 or newer", plan.Reason);
    }

    [Fact]
    public async Task A_registry_that_does_not_answer_runs_the_local_server_and_says_so()
    {
        var forwarding = Forwarding(null, SessionLookups.Of(BrowserSession));

        var plan = await forwarding.ConnectAsync(Url, CancellationToken.None);

        Assert.Null(plan.Client);
        Assert.Contains("did not answer", plan.Reason);
    }

    [Fact]
    public async Task A_browser_sign_in_from_before_the_mcp_token_runs_the_local_server_and_says_to_sign_in_again()
    {
        // No token for /mcp, and no refresh token to offer with the resource: nothing is sent, and the person is told what to run.
        var forwarding = Forwarding(Current, SessionLookups.Of(BrowserSession));

        var plan = await forwarding.ConnectAsync(Url, CancellationToken.None);

        Assert.Null(plan.Client);
        Assert.Equal(McpTokenProvider.SignInAgain, plan.Reason);
    }

    [Fact]
    public async Task An_access_token_is_sent_to_mcp_as_it_is()
    {
        var token = BrowserSession with { AccessToken = "protostar_pat_abc", IsAccessToken = true };
        var lookup = await Tokens(new SessionLookup(SessionState.Current, token)).GetAsync(new Uri(Url), CancellationToken.None);

        Assert.Equal("protostar_pat_abc", lookup.Token);
        Assert.Null(lookup.ExpiresAtUtc);
    }

    [Fact]
    public async Task A_browser_sign_in_sends_its_token_for_mcp_not_its_api_token()
    {
        var expires = DateTimeOffset.UtcNow.AddMinutes(50);
        var session = BrowserSession with { Mcp = new McpSignIn { AccessToken = "mcp-token", RefreshToken = "mcp-refresh", ExpiresAtUtc = expires } };

        var lookup = await Tokens(SessionLookups.Of(session)).GetAsync(new Uri(Url), CancellationToken.None);

        Assert.Equal("mcp-token", lookup.Token);
        Assert.Equal(expires, lookup.ExpiresAtUtc);
    }

    [Fact]
    public async Task Signed_out_is_told_to_sign_in()
    {
        var lookup = await Tokens(SessionLookups.Of(null)).GetAsync(new Uri(Url), CancellationToken.None);

        Assert.Null(lookup.Token);
        Assert.Contains("protostar auth login", lookup.Problem);
    }

    [Theory]
    [InlineData("\".\"", true)]
    [InlineData("\" . \"", true)]
    [InlineData("\"web\"", false)]
    [InlineData("\"./web\"", false)]
    [InlineData("1", false)]
    public void Only_a_project_of_dot_names_the_folder(string value, bool names)
    {
        var arguments = new Dictionary<string, JsonElement> { ["project"] = JsonDocument.Parse(value).RootElement.Clone() };

        Assert.Equal(names, FolderArgument.NamesFolder(arguments));
    }

    [Fact]
    public void Another_argument_of_dot_is_left_alone()
    {
        var arguments = new Dictionary<string, JsonElement> { ["path"] = JsonSerializer.SerializeToElement(".") };

        Assert.False(FolderArgument.NamesFolder(arguments));
        Assert.False(FolderArgument.NamesFolder(null));
    }

    [Fact]
    public void The_rewrite_changes_project_and_nothing_else()
    {
        var arguments = new Dictionary<string, JsonElement>
        {
            ["project"] = JsonSerializer.SerializeToElement("."),
            ["path"] = JsonSerializer.SerializeToElement("notes/deploy.md"),
            ["confirm"] = JsonSerializer.SerializeToElement("."),
        };

        var rewritten = FolderArgument.WithProject(arguments, FolderProjectId);

        Assert.Equal(FolderProjectId.ToString(), rewritten["project"].GetString());
        Assert.Equal("notes/deploy.md", rewritten["path"].GetString());
        Assert.Equal(".", rewritten["confirm"].GetString());
        Assert.Equal(".", arguments["project"].GetString());
    }

    [Fact]
    public async Task The_folder_is_resolved_once_with_the_api_session()
    {
        var projects = new Projects(FolderProjectId);
        var forwarding = Forwarding(Lists(RegistryCapability.McpEndpoint), SessionLookups.Of(BrowserSession), projects);

        var first = await forwarding.ResolveFolderAsync(new Uri(Url), Path.GetTempPath(), CancellationToken.None);
        var second = await forwarding.ResolveFolderAsync(new Uri(Url), Path.GetTempPath(), CancellationToken.None);

        Assert.Equal(FolderProjectId, first.Id);
        Assert.Equal(first, second);
        Assert.Equal(["api-token"], projects.Tokens);
    }

    [Fact]
    public async Task A_folder_with_no_project_yet_says_so_and_is_asked_again_next_time()
    {
        var projects = new Projects(null);
        var forwarding = Forwarding(Lists(RegistryCapability.McpEndpoint), SessionLookups.Of(BrowserSession), projects);

        var folder = await forwarding.ResolveFolderAsync(new Uri(Url), Path.GetTempPath(), CancellationToken.None);
        await forwarding.ResolveFolderAsync(new Uri(Url), Path.GetTempPath(), CancellationToken.None);

        Assert.Null(folder.Id);
        Assert.Contains("no project in the registry yet", folder.Problem);
        Assert.Equal(2, projects.Tokens.Count);
    }

    [Fact]
    public async Task A_registry_that_lists_mcp_machine_is_told_this_registered_machine()
    {
        var machine = new Machine(registered: true);
        var registration = new Registration(machine, succeeds: true);
        var forwarding = Forwarding(Lists(RegistryCapability.McpEndpoint, RegistryCapability.McpMachine), SessionLookups.Of(BrowserSession), machine: machine, registration: registration);

        var named = await forwarding.MachineForMcpAsync(new Uri(Url), Lists(RegistryCapability.McpEndpoint, RegistryCapability.McpMachine), CancellationToken.None);

        Assert.Equal(machine.Id, named);
    }

    [Fact]
    public async Task A_machine_not_yet_registered_registers_with_the_api_session_and_then_is_named()
    {
        var machine = new Machine(registered: false);
        var registration = new Registration(machine, succeeds: true);
        var forwarding = Forwarding(null, SessionLookups.Of(BrowserSession), machine: machine, registration: registration);

        var named = await forwarding.MachineForMcpAsync(new Uri(Url), Lists(RegistryCapability.McpEndpoint, RegistryCapability.McpMachine), CancellationToken.None);

        Assert.Equal(machine.Id, named);
        Assert.Equal(["api-token"], registration.Tokens);
    }

    [Fact]
    public async Task A_machine_the_registry_would_not_register_is_not_named()
    {
        // Naming a machine the registry does not know is 400 unknown-machine on every call, so the header is left off.
        var machine = new Machine(registered: false);
        var registration = new Registration(machine, succeeds: false);
        var forwarding = Forwarding(null, SessionLookups.Of(BrowserSession), machine: machine, registration: registration);

        var named = await forwarding.MachineForMcpAsync(new Uri(Url), Lists(RegistryCapability.McpEndpoint, RegistryCapability.McpMachine), CancellationToken.None);

        Assert.Null(named);
        Assert.Single(registration.Tokens);
    }

    [Fact]
    public async Task A_signed_out_machine_not_registered_is_not_named()
    {
        var machine = new Machine(registered: false);
        var registration = new Registration(machine, succeeds: true);
        var forwarding = Forwarding(null, SessionLookups.Of(null), machine: machine, registration: registration);

        var named = await forwarding.MachineForMcpAsync(new Uri(Url), Lists(RegistryCapability.McpEndpoint, RegistryCapability.McpMachine), CancellationToken.None);

        Assert.Null(named);
        Assert.Empty(registration.Tokens);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_registry_without_mcp_machine_is_not_told_the_machine_nor_asked_to_register_it(bool listsCapabilities)
    {
        var machine = new Machine(registered: false);
        var registration = new Registration(machine, succeeds: true);
        var forwarding = Forwarding(null, SessionLookups.Of(BrowserSession), machine: machine, registration: registration);
        var meta = listsCapabilities ? Lists(RegistryCapability.McpEndpoint, RegistryCapability.Search) : new RegistryMeta { ApiMajors = [1] };

        var named = await forwarding.MachineForMcpAsync(new Uri(Url), meta, CancellationToken.None);

        Assert.Null(named);
        Assert.Empty(registration.Tokens);
    }

    [Fact]
    public async Task An_access_token_names_no_machine_since_its_writes_are_its_own_machines()
    {
        var machine = new Machine(registered: true);
        var registration = new Registration(machine, succeeds: true);
        var forwarding = Forwarding(null, SessionLookups.ReadOnlyToken(Url), machine: machine, registration: registration);

        var named = await forwarding.MachineForMcpAsync(new Uri(Url), Lists(RegistryCapability.McpEndpoint, RegistryCapability.McpMachine), CancellationToken.None);

        Assert.Null(named);
        Assert.Empty(registration.Tokens);
    }

    [Fact]
    public async Task Every_mcp_request_carries_the_machine_it_is_given()
    {
        var machine = Guid.Parse("a3f1c2d4-5b6e-4f70-8a91-b2c3d4e5f607");
        var seen = new Seen(_ => Ok());
        using var http = RegistryApi.McpHttp(new Uri(Url), new FixedMcpToken(), new McpMachineName(machine, NeverRegisteredAgain), seen);

        await http.PostAsync(new Uri(Url + "/mcp"), new StringContent("{}"));
        await http.PostAsync(new Uri(Url + "/mcp"), new StringContent("{}"));

        Assert.Equal(2, seen.Sent.Count);
        Assert.All(seen.Sent, r =>
        {
            Assert.Equal(machine.ToString(), r.Machine);
            Assert.Equal(["Authorization", RegistryApi.McpMachineHeader], r.Headers);
            Assert.Equal("Bearer mcp-token", r.Authorization);
        });
    }

    [Fact]
    public async Task Without_a_machine_the_mcp_requests_carry_only_the_token_as_before()
    {
        var seen = new Seen(_ => Ok());
        using var http = RegistryApi.McpHttp(new Uri(Url), new FixedMcpToken(), null, seen);

        await http.PostAsync(new Uri(Url + "/mcp"), new StringContent("{}"));

        var request = Assert.Single(seen.Sent);
        Assert.Null(request.Machine);
        Assert.Equal(["Authorization"], request.Headers);
    }

    [Fact]
    public async Task A_machine_the_registry_no_longer_knows_is_registered_again_and_the_request_sent_again_with_it()
    {
        var machine = Guid.NewGuid();
        var again = new RegisterAgain(true);
        var seen = new Seen(i => i == 0 ? UnknownMachine() : Ok());
        using var http = RegistryApi.McpHttp(new Uri(Url), new FixedMcpToken(), new McpMachineName(machine, again.Async), seen);

        using var first = await http.PostAsync(new Uri(Url + "/mcp"), new StringContent("{\"id\":1}"));
        using var second = await http.PostAsync(new Uri(Url + "/mcp"), new StringContent("{\"id\":2}"));

        Assert.Equal(System.Net.HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(1, again.Calls);
        Assert.Equal([machine.ToString(), machine.ToString(), machine.ToString()], seen.Sent.Select(r => r.Machine));
        Assert.Equal(["{\"id\":1}", "{\"id\":1}", "{\"id\":2}"], seen.Sent.Select(r => r.Body));
    }

    [Fact]
    public async Task A_machine_that_cannot_be_registered_again_is_left_off_this_request_and_every_later_one()
    {
        var machine = Guid.NewGuid();
        var again = new RegisterAgain(false);
        var seen = new Seen(i => i == 0 ? UnknownMachine() : Ok());
        using var http = RegistryApi.McpHttp(new Uri(Url), new FixedMcpToken(), new McpMachineName(machine, again.Async), seen);

        using var first = await http.PostAsync(new Uri(Url + "/mcp"), new StringContent("{\"id\":1}"));
        using var second = await http.PostAsync(new Uri(Url + "/mcp"), new StringContent("{\"id\":2}"));

        Assert.Equal(System.Net.HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(1, again.Calls);
        Assert.Equal([machine.ToString(), null, null], seen.Sent.Select(r => r.Machine));
        Assert.Equal(["{\"id\":1}", "{\"id\":1}", "{\"id\":2}"], seen.Sent.Select(r => r.Body));
        Assert.All(seen.Sent, r => Assert.Equal("Bearer mcp-token", r.Authorization));
    }

    [Fact]
    public async Task Unknown_machine_is_settled_once_a_process_and_never_sends_a_request_more_than_twice()
    {
        // Registered again, yet the registry still does not know it: the request sent again is answered as it came, and a later
        // request is not sent again, nor the machine registered again.
        var machine = Guid.NewGuid();
        var again = new RegisterAgain(true);
        var seen = new Seen(_ => UnknownMachine());
        using var http = RegistryApi.McpHttp(new Uri(Url), new FixedMcpToken(), new McpMachineName(machine, again.Async), seen);

        using var first = await http.PostAsync(new Uri(Url + "/mcp"), new StringContent("{\"id\":1}"));
        using var second = await http.PostAsync(new Uri(Url + "/mcp"), new StringContent("{\"id\":2}"));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, first.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains("unknown-machine", await second.Content.ReadAsStringAsync());
        Assert.Equal(1, again.Calls);
        Assert.Equal(["{\"id\":1}", "{\"id\":1}", "{\"id\":2}"], seen.Sent.Select(r => r.Body));
    }

    [Fact]
    public async Task Another_400_is_passed_on_and_not_sent_again()
    {
        var again = new RegisterAgain(true);
        var seen = new Seen(_ => new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"type":"https://protostar.dev/problems/invalid-request","title":"No."}""", System.Text.Encoding.UTF8, "application/problem+json"),
        });
        using var http = RegistryApi.McpHttp(new Uri(Url), new FixedMcpToken(), new McpMachineName(Guid.NewGuid(), again.Async), seen);

        using var response = await http.PostAsync(new Uri(Url + "/mcp"), new StringContent("{}"));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalid-request", await response.Content.ReadAsStringAsync());
        Assert.Single(seen.Sent);
        Assert.Equal(0, again.Calls);
    }

    [Fact]
    public async Task Registering_again_forgets_the_registration_and_registers_with_the_api_session()
    {
        var machine = new Machine(registered: true);
        var registration = new Registration(machine, succeeds: true);
        var forwarding = Forwarding(null, SessionLookups.Of(BrowserSession), machine: machine, registration: registration);

        Assert.True(await forwarding.RegisterAgainAsync(new Uri(Url), CancellationToken.None));
        Assert.Equal(["api-token"], registration.Tokens);
        Assert.True(machine.IsRegisteredWith(new Uri(Url)));
    }

    [Fact]
    public async Task Registering_again_that_fails_leaves_the_machine_unregistered()
    {
        var machine = new Machine(registered: true);
        var registration = new Registration(machine, succeeds: false);
        var forwarding = Forwarding(null, SessionLookups.Of(BrowserSession), machine: machine, registration: registration);

        Assert.False(await forwarding.RegisterAgainAsync(new Uri(Url), CancellationToken.None));
        Assert.Single(registration.Tokens);
        Assert.False(machine.IsRegisteredWith(new Uri(Url)));
    }

    private static Task<bool> NeverRegisteredAgain(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Nothing refused the machine, so it must not be registered again.");

    private static HttpResponseMessage Ok() => new(System.Net.HttpStatusCode.OK);

    private static HttpResponseMessage UnknownMachine() => new(System.Net.HttpStatusCode.BadRequest)
    {
        Content = new StringContent(
            """{"type":"https://protostar.dev/problems/unknown-machine","title":"The Protostar-Machine header must name one of your registered machines.","status":400}""",
            System.Text.Encoding.UTF8,
            "application/problem+json"),
    };

    private sealed class RegisterAgain(bool succeeds)
    {
        public int Calls { get; private set; }

        public Task<bool> Async(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(succeeds);
        }
    }

    private static McpTokenProvider Tokens(SessionLookup lookup) => new(new SessionOf(lookup), new NoStore());

    private static RegistryForwarding Forwarding(
        RegistryMeta? meta, SessionLookup lookup, Projects? projects = null, Machine? machine = null, Registration? registration = null)
    {
        machine ??= new Machine(registered: true);
        return new(
            new Probe(meta),
            new RegistryApi(new HttpClientHandler()),
            Tokens(lookup),
            new SessionOf(lookup),
            new NotGit(),
            projects ?? new Projects(FolderProjectId),
            machine,
            registration ?? new Registration(machine, succeeds: true));
    }

    // Registers as MachineRegistration does: once, and only when the machine is not registered yet.
    private sealed class Registration : IMachineRegistration
    {
        private readonly Machine _machine;
        private readonly bool _succeeds;

        public Registration(Machine machine, bool succeeds)
        {
            _machine = machine;
            _succeeds = succeeds;
        }

        public List<string> Tokens { get; } = [];

        public Task EnsureAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
        {
            if (_machine.IsRegisteredWith(registry))
                return Task.CompletedTask;
            Tokens.Add(accessToken);
            if (_succeeds)
                _machine.MarkRegistered(registry);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedMcpToken : IMcpTokenProvider
    {
        public Task<McpTokenLookup> GetAsync(Uri registry, CancellationToken cancellationToken) =>
            Task.FromResult(new McpTokenLookup("mcp-token", null));
    }

    // What each request that reached the wire carried, at the moment it was sent, answered by its index with answer.
    private sealed class Seen(Func<int, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string? Machine, string? Authorization, string[] Headers, string Body)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var machine = request.Headers.TryGetValues(RegistryApi.McpMachineHeader, out var values) ? string.Join(",", values) : null;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Sent.Add((machine, request.Headers.Authorization?.ToString(), [.. request.Headers.Select(h => h.Key)], body));
            return answer(Sent.Count - 1);
        }
    }

    private sealed class Projects(Guid? id) : IProjectApi
    {
        public List<string> Tokens { get; } = [];

        public Task<ApiResult<RemoteProject>> ResolveProjectAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken)
        {
            Tokens.Add(accessToken);
            return Task.FromResult(ApiResult<RemoteProject>.Success(new RemoteProject { ProjectId = id, Name = "web" }));
        }

        public Task<ApiResult<ProjectLinkChange>> LinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, string project, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<ProjectLinkChange>> UnlinkFolderAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts facts, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<IReadOnlyList<RemoteProjectListing>>> ListProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ApiResult<ProjectRename>> RenameProjectAsync(Uri registry, string accessToken, string project, string name, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Probe(RegistryMeta? meta) : IRegistryProbe
    {
        public Task<RegistryMeta?> GetMetaAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(meta);
    }

    private sealed class NotGit : IProjectFactsResolver
    {
        public ProjectFacts Resolve(string workingDirectory) => ProjectFacts.NotGit(workingDirectory, workingDirectory);
    }

    private sealed class Machine : IMachineIdentity
    {
        private bool _registered;

        public Machine(bool registered) => _registered = registered;

        public Guid Id { get; } = Guid.NewGuid();

        public MachineInfo Get() => new(Id, "test", "linux");

        public bool IsRegisteredWith(Uri registry) => _registered;

        public void MarkRegistered(Uri registry) => _registered = true;

        public void ForgetRegistration(Uri registry) => _registered = false;

        public void Rename(string name)
        {
        }
    }

    private sealed class NoStore : ITokenStore
    {
        public bool Save(StoredToken token, bool replaceCorrupt = false) => throw new InvalidOperationException("Nothing should be saved.");

        public StoredToken? Load(Uri registry) => null;

        public bool Delete(Uri registry) => true;
    }
}
