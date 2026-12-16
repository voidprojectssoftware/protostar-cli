using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <c>memories list</c> and <c>memories show</c>, over a fixture Claude Code home and the real <see cref="RegistryApi"/> against a fake HTTP handler.</summary>
public sealed class MemoryBrowseTests : IDisposable
{
    private const string Registry = "https://registry.test";
    private static readonly Guid Alpha = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Beta = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid Laptop = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    private static readonly Guid StandIn = Guid.Parse("dddddddd-0000-0000-0000-000000000004");

    private readonly string _root = Directory.CreateTempSubdirectory("pstar-browse-").FullName;
    private readonly ClaudeCodeHarness _harness = new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand());
    private readonly FakeRegistry _registry = new();
    private readonly FakeLedger _ledger = new();
    private readonly FakeMachine _machine = new();
    private StoredToken? _token = new() { Registry = Registry, AccessToken = "tok", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) };

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private Task<MemoryListResult> List(string? project = null, bool local = false, string directory = "/elsewhere")
    {
        var api = new RegistryApi(_registry);
        var sut = new MemorySyncService(
            new Catalog(_harness), new Tokens(() => SessionLookups.Of(_token)), new RegistryCapabilities(api), api, api, _ledger, _machine, new NotGit(), api, new EncodedDirectorySearch([_root], Directory.EnumerateDirectories));
        return sut.ListAsync(new MemoryListRequest(Registry, _root, project, local, directory), CancellationToken.None);
    }

    private Task<MemoryReadResult> Show(string path, string project = ".", int? version = null, string directory = "/src/alpha", Guid? id = null)
    {
        var api = new RegistryApi(_registry);
        var sut = new MemoryReader(new Tokens(() => SessionLookups.Of(_token)), new RegistryCapabilities(api), api, new NotGit(), api, _machine);
        return sut.ReadAsync(new MemoryReadRequest(Registry, project, path, version, directory, id), CancellationToken.None);
    }

    // A memory file of `directory`'s project folder, whose one transcript records the directory unless `matched` is false.
    private void Local(string directory, string path, string text, int? syncedAt = null, bool matched = true)
    {
        var folder = Path.Combine(_root, "projects", _harness.ProjectFolderName(directory));
        var file = Path.Combine(folder, "memory", path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        if (matched && Directory.GetFiles(folder, "*.jsonl").Length == 0)
            File.WriteAllText(Path.Combine(folder, Guid.NewGuid() + ".jsonl"), JsonSerializer.Serialize(new { type = "user", cwd = directory }) + "\n");
        if (syncedAt is { } version)
            _ledger.Synced(Path.Combine(folder, "memory"), path, file, version);
    }

    private static IEnumerable<string> Shape(MemoryListResult result) =>
        from p in result.Projects
        from f in p.Files
        from c in f.Copies
        select $"{p.Name}/{f.Path} {c.MachineName} v{c.Version} {c.State}".TrimEnd();

    [Fact]
    public async Task Every_project_is_listed_with_each_machines_version_though_none_is_checked_out_here()
    {
        _registry.File(Alpha, "dns.md", versions: 2, (Laptop, "laptop", "/home/a/alpha", 2, false), (Guid.NewGuid(), "desktop", "/src/alpha", 1, false));
        _registry.File(Beta, "MEMORY.md", versions: 1, (Laptop, "laptop", "/home/a/beta", 1, true));

        var result = await List();

        Assert.Equal(SessionSyncFailure.None, result.Failure);
        Assert.Equal(["example/alpha/dns.md laptop v2", "example/alpha/dns.md desktop v1", "example/beta/MEMORY.md laptop v1"], Shape(result));
        Assert.NotNull(result.Projects[1].Files[0].Copies[0].DeletedAt);
    }

    [Fact]
    public async Task Listing_changes_nothing_and_downloads_no_content()
    {
        _registry.File(Alpha, "dns.md", versions: 1, (Laptop, "laptop", "/home/a/alpha", 1, false));
        Local("/src/alpha", "new.md", "x");

        await List();

        Assert.DoesNotContain(_registry.Asked, r => r.StartsWith("PUT", StringComparison.Ordinal) || r.Contains("/content", StringComparison.Ordinal));
        Assert.Equal(["POST /v1/projects/resolve"], _registry.Asked.Where(r => !r.StartsWith("GET", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task This_machines_file_replaces_the_registrys_record_of_the_same_folder_and_says_its_state()
    {
        _registry.Resolve("/src/alpha", Alpha);
        _registry.File(Alpha, "changed.md", versions: 2, (Laptop, "laptop", "/home/a/alpha", 2, false), (FakeMachine.Id, "here", "/src/alpha", 1, false));
        _registry.File(Alpha, "pulled.md", versions: 2, (Laptop, "laptop", "/home/a/alpha", 2, false));
        Local("/src/alpha", "changed.md", "before", syncedAt: 1);
        Local("/src/alpha", "changed.md", "edited since");
        Local("/src/alpha", "pulled.md", "same", syncedAt: 2);
        Local("/src/alpha", "lost.md", "same", syncedAt: 3);
        Local("/src/alpha", "new.md", "x");
        Local("/src/alpha", "port.from-laptop.md", "theirs");

        var result = await List();

        Assert.Equal(
            [
                "example/alpha/changed.md laptop v2", "example/alpha/changed.md here v1 Changed", "example/alpha/lost.md here v3 Missing",
                "example/alpha/new.md here v New", "example/alpha/port.from-laptop.md here v ConflictCopy", "example/alpha/pulled.md laptop v2",
                "example/alpha/pulled.md here v2 BackedUp",
            ],
            Shape(result));
    }

    [Fact]
    public async Task A_memory_folder_nobody_can_place_is_listed_under_its_folder_name_and_never_as_skipped()
    {
        Local("/src/orphan", "MEMORY.md", "x", matched: false);

        var result = await List();

        Assert.Empty(result.Skipped);
        Assert.Equal(["-src-orphan/MEMORY.md here v New"], Shape(result));
        Assert.Empty((await List(project: "alpha")).Projects);
    }

    [Fact]
    public async Task A_memory_folder_backed_up_under_a_stand_in_is_listed_under_the_stand_in_with_the_registrys_record()
    {
        _registry.File(StandIn, "MEMORY.md", versions: 1, (FakeMachine.Id, "here", "-src-orphan", 1, false));
        Local("/src/orphan", "MEMORY.md", "x", syncedAt: 1, matched: false);
        _ledger.StandIns[Path.Combine(_root, "projects", "-src-orphan", "memory")] = StandIn;

        var result = await List(project: "not found");

        Assert.Equal(["src-orphan (folder not found)/MEMORY.md here v1 BackedUp"], Shape(result));
        Assert.Equal(StandIn, Assert.Single(result.Projects).ProjectId);
        Assert.DoesNotContain(_registry.Asked, r => r.StartsWith("POST /v1/projects/resolve", StringComparison.Ordinal));
    }

    [Fact]
    public void A_skipped_folders_json_record_says_whether_it_is_a_worktree_share_or_of_an_unknown_project()
    {
        var shared = MemoryJson.SkippedRecord(new SkippedMemoryFolder("-src-beta-wt", "shares") { Shared = true });
        var unknown = MemoryJson.SkippedRecord(new SkippedMemoryFolder("-src-orphan", "unknown"));

        Assert.Equal(("skippedFolder", "shared"), (shared["type"]!.GetValue<string>(), shared["kind"]!.GetValue<string>()));
        Assert.Equal(("skippedFolder", "unknown"), (unknown["type"]!.GetValue<string>(), unknown["kind"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Offline_this_machines_files_are_listed_with_why_the_rest_are_missing()
    {
        Local("/src/alpha", "dns.md", "x", syncedAt: 1);
        _registry.Down = true;

        var result = await List();

        Assert.Equal(SessionSyncFailure.RegistryUnreachable, result.Failure);
        Assert.Equal(["alpha/dns.md here v1 BackedUp"], Shape(result));
    }

    [Fact]
    public async Task When_one_project_cannot_be_read_no_part_of_the_registrys_answer_is_shown_as_the_whole()
    {
        _registry.File(Alpha, "dns.md", versions: 1, (Laptop, "laptop", "/home/a/alpha", 1, false));
        _registry.File(Beta, "dns.md", versions: 1, (Laptop, "laptop", "/home/a/beta", 1, false));
        _registry.Broken = Beta;

        var result = await List();

        Assert.Equal(SessionSyncFailure.RegistryUnreachable, result.Failure);
        Assert.Empty(result.Projects);
    }

    [Fact]
    public async Task Local_lists_this_machine_without_a_request_or_a_sign_in()
    {
        Local("/src/alpha", "dns.md", "x");
        _token = null;

        var result = await List(local: true);

        Assert.Equal(SessionSyncFailure.None, result.Failure);
        Assert.Equal(["alpha/dns.md here v New"], Shape(result));
        Assert.Empty(_registry.Asked);
    }

    [Theory]
    [InlineData("aaaaaaaa-0000-0000-0000-000000000001", "/elsewhere")]
    [InlineData("ALPHA", "/elsewhere")]
    [InlineData(".", "/src/alpha")]
    public async Task A_project_filter_takes_an_id_name_text_or_this_folder(string project, string directory)
    {
        // As `.` is resolved: on Windows "/src/alpha" becomes a path with a drive.
        var here = Path.GetFullPath(directory);
        _registry.Resolve(here, directory == "/elsewhere" ? null : Alpha);
        _registry.File(Alpha, "dns.md", versions: 1, (Laptop, "laptop", "/home/a/alpha", 1, false));
        _registry.File(Beta, "dns.md", versions: 1, (Laptop, "laptop", "/home/a/beta", 1, false));
        Local("/src/other", "dns.md", "x");

        var result = await List(project, directory: directory);

        Assert.Equal(["example/alpha/dns.md laptop v1"], Shape(result));
    }

    [Fact]
    public async Task Offline_this_folders_project_is_still_found_by_its_checkout()
    {
        var here = Path.GetFullPath("/src/alpha");
        Local(here, "dns.md", "x");
        Local("/src/other", "dns.md", "x");
        _token = null;

        var result = await List(".", directory: here);

        Assert.Equal(SessionSyncFailure.NotLoggedIn, result.Failure);
        Assert.Equal(["alpha/dns.md here v New"], Shape(result));
    }

    [Fact]
    public async Task Show_asks_for_redacted_content_of_this_folders_project_at_the_version_given()
    {
        _registry.Resolve(Path.GetFullPath("/src/alpha"), Alpha);

        var result = await Show("dns.md", version: 2);

        Assert.Equal(MemoryReadOutcome.Found, result.Outcome);
        Assert.Contains($"GET /v1/memory/{Alpha}/content?redacted=true&path=dns.md&version=2", _registry.Asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Show_refuses_a_registry_that_does_not_say_it_redacts_and_asks_it_for_no_memory(bool listsCapabilities)
    {
        _registry.Capabilities = listsCapabilities ? ["memory", "memory-content"] : null;

        var result = await Show("dns.md", "alpha");

        Assert.Equal(SessionSyncFailure.Incompatible, result.Failure);
        Assert.Equal(["GET /v1/meta"], _registry.Asked);
    }

    [Fact]
    public async Task Each_listed_file_carries_its_registry_id_into_the_json_record()
    {
        var id = _registry.File(Alpha, "dns.md", versions: 1, (Laptop, "laptop", "/home/a/alpha", 1, false));

        var result = await List();

        var file = Assert.Single(Assert.Single(result.Projects).Files);
        Assert.Equal(id, file.Id);
        Assert.Equal(id, MemoryJson.FileRecord(result.Projects[0], file)["id"]!.GetValue<Guid>());
    }

    [Fact]
    public async Task Show_by_id_asks_where_the_file_is_filed_and_reads_it_there()
    {
        _registry.Capabilities = ["memory", "memory-content", "memory-redacted-read", "memory-file-ids"];
        var id = _registry.File(Beta, "dns.md", versions: 2);

        var result = await Show("", id: id);

        Assert.Equal(MemoryReadOutcome.Found, result.Outcome);
        Assert.Equal(
            ["GET /v1/meta", $"GET /v1/memories/{id}", $"GET /v1/memory/{Beta}/content?redacted=true&path=dns.md"],
            _registry.Asked);
    }

    [Fact]
    public async Task Show_by_an_id_nobody_has_is_not_found()
    {
        _registry.Capabilities = ["memory", "memory-content", "memory-redacted-read", "memory-file-ids"];

        var result = await Show("", id: Guid.NewGuid());

        Assert.Equal(MemoryReadOutcome.NotFound, result.Outcome);
        Assert.StartsWith("No memory file has the id", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Show_by_id_refuses_a_registry_without_ids_and_asks_it_for_no_memory()
    {
        var result = await Show("", id: Guid.NewGuid());

        Assert.Equal(SessionSyncFailure.Incompatible, result.Failure);
        Assert.Contains("naming memory files by id", result.Detail, StringComparison.Ordinal);
        Assert.Equal(["GET /v1/meta"], _registry.Asked);
    }

    [Fact]
    public async Task Show_in_a_folder_the_registry_has_no_project_for_is_not_found()
    {
        var result = await Show("dns.md", directory: "/src/unknown");

        Assert.Equal(MemoryReadOutcome.NotFound, result.Outcome);
        Assert.Contains("--project", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Show_of_a_missing_file_names_the_project_by_name_not_by_id()
    {
        _registry.File(Alpha, "dns.md", versions: 1);

        var result = await Show("nope.md", "alpha");

        Assert.Equal(MemoryReadOutcome.NotFound, result.Outcome);
        Assert.Equal("Project example/alpha has no memory file nope.md.", result.Detail);
    }

    [Fact]
    public async Task Show_with_a_name_matching_two_projects_gives_both_to_choose_from()
    {
        _registry.File(Alpha, "dns.md", versions: 1);
        _registry.File(Beta, "dns.md", versions: 1);

        var result = await Show("dns.md", "example");

        Assert.Equal(MemoryReadOutcome.Ambiguous, result.Outcome);
        Assert.Equal(2, result.Candidates.Count);
    }

    [Fact]
    public async Task List_with_a_whole_short_name_lists_only_that_project_and_text_in_an_origin_finds_others()
    {
        _registry.ShortNames = true;
        _registry.File(Alpha, "dns.md", versions: 1);
        _registry.File(Beta, "dns.md", versions: 1);

        Assert.Equal([Alpha], (await List(project: "Web")).Projects.Select(p => p.ProjectId));
        Assert.Equal([Beta], (await List(project: "example/websi")).Projects.Select(p => p.ProjectId));
        Assert.Equal(2, (await List(project: "we")).Projects.Count);
    }

    [Fact]
    public async Task A_whole_short_name_picks_that_project_though_another_name_contains_it()
    {
        _registry.ShortNames = true;
        _registry.File(Alpha, "dns.md", versions: 1);
        _registry.File(Beta, "dns.md", versions: 1);

        var result = await Show("dns.md", "WEB");

        Assert.Equal(MemoryReadOutcome.Found, result.Outcome);
        Assert.Equal(Alpha, result.Content!.ProjectId);
    }

    [Fact]
    public async Task Text_in_a_project_origin_finds_it_by_its_origin()
    {
        _registry.ShortNames = true;
        _registry.File(Alpha, "dns.md", versions: 1);
        _registry.File(Beta, "dns.md", versions: 1);

        var result = await Show("dns.md", "example/websi");

        Assert.Equal(MemoryReadOutcome.Found, result.Outcome);
        Assert.Equal(Beta, result.Content!.ProjectId);
    }

    private void LooksProjectsUp() =>
        _registry.Capabilities = ["memory", "memory-content", "memory-redacted-read", "project-lookup"];

    [Fact]
    public async Task Show_asks_the_registrys_lookup_among_projects_with_memory_where_it_lists_project_lookup()
    {
        LooksProjectsUp();
        _registry.ShortNames = true;
        _registry.File(Alpha, "dns.md", versions: 1);
        _registry.File(Beta, "dns.md", versions: 1);

        var found = await Show("dns.md", "WEB");
        var ambiguous = await Show("dns.md", "we");
        var unknown = await Show("dns.md", "nothing-like-it");

        Assert.Equal((MemoryReadOutcome.Found, Alpha), (found.Outcome, found.Content!.ProjectId));
        Assert.Equal(MemoryReadOutcome.Ambiguous, ambiguous.Outcome);
        Assert.Equal([Alpha, Beta], ambiguous.Candidates.Select(c => c.ProjectId).Order());
        Assert.Equal(MemoryReadOutcome.NotFound, unknown.Outcome);
        Assert.Equal(2, unknown.Candidates.Count);
        Assert.Equal([("WEB", true), ("we", true), ("nothing-like-it", true)], _registry.LookUps);
        Assert.DoesNotContain("GET /v1/memory", _registry.Asked);
    }

    [Fact]
    public async Task Show_matches_projects_itself_where_the_registry_does_not_list_project_lookup()
    {
        _registry.ShortNames = true;
        _registry.File(Alpha, "dns.md", versions: 1);

        var result = await Show("dns.md", "WEB");

        Assert.Equal(MemoryReadOutcome.Found, result.Outcome);
        Assert.Empty(_registry.LookUps);
        Assert.Contains("GET /v1/memory", _registry.Asked);
    }

    [Fact]
    public async Task List_resolves_its_project_with_the_lookup_and_stops_on_text_several_projects_share()
    {
        LooksProjectsUp();
        _registry.ShortNames = true;
        _registry.File(Alpha, "dns.md", versions: 1);
        _registry.File(Beta, "dns.md", versions: 1);

        var whole = await List(project: "Web");
        var shared = await List(project: "we");

        Assert.Equal([Alpha], whole.Projects.Select(p => p.ProjectId));
        Assert.Null(whole.Refused);
        Assert.Equal(NameLookupOutcome.Ambiguous, shared.Refused);
        Assert.Equal(2, shared.Candidates.Count);
        Assert.Empty(shared.Projects);
        Assert.Equal([("Web", false), ("we", false)], _registry.LookUps);
    }

    [Fact]
    public async Task List_of_a_project_with_no_memory_lists_nothing_rather_than_no_match()
    {
        LooksProjectsUp();
        _registry.File(Alpha, "dns.md", versions: 1);
        _registry.WithoutMemory.Add(Beta);

        var result = await List(project: Beta.ToString());

        Assert.Null(result.Refused);
        Assert.Empty(result.Projects);
    }

    // The registry's project and memory routes, answering as it does on the wire; records each request as "GET /path?query".
    private sealed class FakeRegistry : HttpMessageHandler
    {
        private readonly Dictionary<Guid, JsonArray> _files = [];
        private readonly Dictionary<string, Guid?> _folders = [];

        public List<string> Asked { get; } = [];
        public string[]? Capabilities { get; set; } = ["memory", "memory-content", "memory-redacted-read"];
        public bool Down { get; set; }

        /// <summary>A project whose files the registry fails to list.</summary>
        public Guid? Broken { get; set; }

        public void Resolve(string folder, Guid? project) => _folders[folder] = project;

        /// <summary>Adds a file to the project and returns its id.</summary>
        public Guid File(Guid project, string path, int versions, params (Guid Id, string Name, string Folder, int Version, bool Deleted)[] copies)
        {
            if (!_files.TryGetValue(project, out var files))
                _files[project] = files = [];
            var id = Guid.NewGuid();
            files.Add(new JsonObject
            {
                ["id"] = id,
                ["path"] = path,
                ["updatedAt"] = "2026-11-19T10:00:00Z",
                ["versions"] = new JsonArray([.. Enumerable.Range(1, versions).Select(v => (JsonNode)new JsonObject { ["version"] = v })]),
                ["copies"] = new JsonArray([.. copies.Select(c => (JsonNode)new JsonObject
                {
                    ["machineId"] = c.Id, ["machineName"] = c.Name, ["folder"] = c.Folder, ["version"] = c.Version,
                    ["deletedAt"] = c.Deleted ? "2026-11-19T10:00:00Z" : null,
                })]),
            });
            return id;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down)
                throw new HttpRequestException("Connection refused");
            var url = request.RequestUri!;
            Asked.Add($"{request.Method} {url.PathAndQuery}");

            if (url.AbsolutePath == "/v1/meta")
            {
                var meta = new JsonObject { ["service"] = "protostar-registry", ["apiMajors"] = new JsonArray(1) };
                if (Capabilities is not null)
                    meta["capabilities"] = new JsonArray([.. Capabilities.Select(c => (JsonNode)c)]);
                return Json(meta);
            }

            if (url.AbsolutePath == "/v1/projects/resolve")
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                var folder = (body["project"] ?? body["facts"])!["directory"]!.GetValue<string>();
                var id = _folders.GetValueOrDefault(folder);
                return Json(new JsonObject { ["projectId"] = id, ["name"] = id is { } known ? Name(known) : Path.GetFileName(folder), ["folder"] = folder });
            }

            if (url.AbsolutePath == "/v1/projects/lookup")
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                var withMemory = body["withMemory"]?.GetValue<bool>() == true;
                LookUps.Add((body["project"]!.GetValue<string>(), withMemory));
                var considered = _files.Keys.Concat(withMemory ? [] : WithoutMemory).Select(id => (id, Name(id), Origin(id)));
                var found = FakeProjectLookup.Of(considered, body["project"]!.GetValue<string>());
                if (found.Project is { } looked)
                    return Json(new JsonObject { ["id"] = looked.Id, ["name"] = looked.Name, ["origin"] = looked.Origin, ["folders"] = new JsonArray() });
                var ambiguous = found.Outcome == NameLookupOutcome.Ambiguous;
                var problem = new JsonObject
                {
                    ["type"] = ambiguous ? "https://protostar.dev/problems/ambiguous-project" : "https://protostar.dev/problems/unknown-project",
                    ["title"] = found.Error,
                    ["candidates"] = new JsonArray([.. found.Candidates.Select(c => (JsonNode)new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["origin"] = c.Origin })]),
                };
                return new HttpResponseMessage(ambiguous ? HttpStatusCode.Conflict : HttpStatusCode.NotFound)
                {
                    Content = new StringContent(problem.ToJsonString(), Encoding.UTF8, "application/problem+json"),
                };
            }

            if (url.AbsolutePath == "/v1/memory")
                return Json(new JsonArray([.. _files.Select(f => (JsonNode)new JsonObject { ["projectId"] = f.Key, ["projectName"] = Name(f.Key), ["projectOrigin"] = Origin(f.Key), ["files"] = f.Value.Count })]));

            if (url.AbsolutePath.StartsWith("/v1/memories/", StringComparison.Ordinal))
            {
                var id = Guid.Parse(url.AbsolutePath.Split('/')[3]);
                var held = _files.SelectMany(f => f.Value.Select(file => (Project: f.Key, File: file!))).Where(f => f.File["id"]!.GetValue<Guid>() == id).ToList();
                if (held.Count == 0)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = new StringContent(
                            $$"""{"type":"https://protostar.dev/problems/unknown-memory-file","title":"No memory file {{id}}."}""", Encoding.UTF8, "application/problem+json"),
                    };
                }
                var (owner, found) = held[0];
                return Json(new JsonObject { ["id"] = id, ["projectId"] = owner, ["projectName"] = Name(owner), ["path"] = found["path"]!.GetValue<string>() });
            }

            var project = Guid.Parse(url.AbsolutePath.Split('/')[3]);
            if (project == Broken)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            if (url.Query.Contains("path=nope.md", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent(
                        $$"""{"type":"https://protostar.dev/problems/unknown-memory-file","title":"Project {{project}} has no memory file nope.md."}""", Encoding.UTF8, "application/problem+json"),
                };
            }
            var files = url.AbsolutePath.EndsWith("/content", StringComparison.Ordinal)
                ? new JsonArray(new JsonObject { ["path"] = "dns.md", ["version"] = 2, ["content"] = Convert.ToBase64String("[redacted:github-token]"u8) })
                : _files[project].DeepClone();
            return Json(new JsonObject { ["projectId"] = project, ["projectName"] = Name(project), ["files"] = files });
        }

        /// <summary>Each project lookup: the text and whether only projects with memory were considered.</summary>
        public List<(string Project, bool WithMemory)> LookUps { get; } = [];

        /// <summary>Projects with no memory, which a lookup without <c>withMemory</c> considers too.</summary>
        public List<Guid> WithoutMemory { get; } = [];

        /// <summary>Answers as a registry with project names (ADR 0010): Alpha is <c>web</c> and Beta <c>website</c>, each with its origin.</summary>
        public bool ShortNames { get; set; }

        private string Name(Guid project) => ShortNames
            ? project == Alpha ? "web" : "website"
            : project == Alpha ? "example/alpha" : project == StandIn ? "src-orphan (folder not found)" : "example/beta";

        private string? Origin(Guid project) => ShortNames ? project == Alpha ? "github.com/example/web" : "github.com/example/website" : null;

        private static HttpResponseMessage Json(JsonNode body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    private sealed class NotGit : IProjectFactsResolver
    {
        public ProjectFacts Resolve(string workingDirectory) => ProjectFacts.NotGit(workingDirectory, workingDirectory);
    }

    private sealed class FakeLedger : IMemoryLedger
    {
        private readonly Dictionary<string, Dictionary<string, MemoryLedgerEntry>> _folders = [];

        /// <summary>Records <paramref name="file"/>, as it is now, as synced at <paramref name="version"/>.</summary>
        public void Synced(string folder, string path, string file, int version)
        {
            if (!_folders.TryGetValue(folder, out var entries))
                _folders[folder] = entries = [];
            var bytes = File.ReadAllBytes(file);
            entries[path] = new MemoryLedgerEntry(
                Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), bytes.Length, File.GetLastWriteTimeUtc(file), version, DateTimeOffset.UtcNow);
        }

        public IReadOnlyDictionary<string, MemoryLedgerEntry> Get(Uri registry, string memoryFolder) => _folders.GetValueOrDefault(memoryFolder) ?? [];

        public MemoryCheckout? Checkout(Uri registry, string memoryFolder) => null;

        public IReadOnlyList<MemoryLedgerEntry> All(Uri registry) => [.. _folders.Values.SelectMany(f => f.Values)];

        /// <summary>The stand-in each memory folder was last pushed under.</summary>
        public Dictionary<string, Guid> StandIns { get; } = [];

        public Guid? StandIn(Uri registry, string memoryFolder) => StandIns.TryGetValue(memoryFolder, out var id) ? id : null;

        public void Save(Uri registry, string memoryFolder, IReadOnlyDictionary<string, MemoryLedgerEntry> entries, MemoryCheckout? checkout = null, Guid? standIn = null) =>
            throw new InvalidOperationException("Browsing must not write the ledger.");

        public void Place(Uri registry, string memoryFolder) => throw new InvalidOperationException("Browsing must not write the ledger.");

        public IDisposable? TryLock(Uri registry, string memoryFolder) => throw new InvalidOperationException("Browsing must not lock the ledger.");
    }

    private sealed class FakeMachine : IMachineIdentity
    {
        public static readonly Guid Id = Guid.Parse("11111111-2222-3333-4444-555555555555");

        public MachineInfo Get() => new(Id, "here", "linux");

        public bool IsRegisteredWith(Uri registry) => false;

        public void ForgetRegistration(Uri registry) => throw new NotSupportedException();

        public void Rename(string name) => throw new NotSupportedException();

        public void MarkRegistered(Uri registry) => throw new InvalidOperationException("Browsing must not register the machine.");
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
}
