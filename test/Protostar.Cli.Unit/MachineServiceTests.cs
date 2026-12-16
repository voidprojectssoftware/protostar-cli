using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Machines;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary><c>protostar machines</c>: each machine with what the registry holds from it (cli#259).</summary>
public sealed class MachineServiceTests
{
    private const string Registry = "https://registry.test";

    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-14T10:00:00Z");
    private static readonly RemoteMachine Laptop = new(Guid.NewGuid(), "laptop", "linux", Now.AddDays(-30), Now.AddMinutes(-5));
    private static readonly RemoteMachine Desktop = new(Guid.NewGuid(), "desktop", "windows", Now.AddDays(-60), Now.AddDays(-2));
    private static readonly Guid Acme = Guid.NewGuid();
    private static readonly Guid Notes = Guid.NewGuid();

    [Fact]
    public async Task Each_machine_has_its_sessions_snapshot_and_memory_and_this_one_is_marked()
    {
        var transcripts = new Transcripts([Laptop, Desktop]) { Sessions = { [Laptop.Id] = 3, [Desktop.Id] = 0 } };
        var snapshots = new Snapshots { Listed = [Snapshot(Desktop, 4)] };
        var memory = new Memory
        {
            Projects =
            {
                [Acme] =
                [
                    File("a.md", Copy(Laptop), Copy(Desktop)),
                    File("b.md", Copy(Laptop), Copy(Desktop, deleted: true)),
                    File("gone.md", Copy(Laptop)) with { DeletedAt = Now },
                ],
                [Notes] = [File("c.md", Copy(Laptop))],
            },
        };

        var result = await Sut(transcripts, snapshots, memory, thisMachine: Laptop.Id).ListAsync(Registry, CancellationToken.None);

        Assert.Equal(SessionSyncFailure.None, result.Failure);
        Assert.True(result.SnapshotsKnown);
        var (laptop, desktop) = (result.Machines[0], result.Machines[1]);
        Assert.Equal(("laptop", true, 3, (int?)3, 2), (laptop.Machine.Name, laptop.ThisMachine, laptop.Sessions, laptop.MemoryFiles, laptop.MemoryProjects));
        Assert.Null(laptop.Snapshot);
        Assert.Equal(("desktop", false, 0, (int?)1, 1), (desktop.Machine.Name, desktop.ThisMachine, desktop.Sessions, desktop.MemoryFiles, desktop.MemoryProjects));
        Assert.Equal(4, desktop.Snapshot!.Version);
        Assert.All(transcripts.Queries, q => Assert.Equal(MachineService.SessionLimit, q.Limit));
    }

    [Fact]
    public async Task Memory_a_machine_only_pulled_is_counted_apart_from_what_it_backed_up()
    {
        var memory = new Memory
        {
            Projects =
            {
                [Acme] = [Pulled("a.md", [Desktop], Copy(Laptop), Copy(Desktop)), Pulled("b.md", [Desktop], Copy(Laptop), Copy(Desktop))],
                [Notes] = [File("c.md", Copy(Desktop))],
            },
        };

        var result = await Sut(new Transcripts([Laptop, Desktop]), memory: memory).ListAsync(Registry, CancellationToken.None);

        var (laptop, desktop) = (result.Machines[0], result.Machines[1]);
        Assert.Equal(((int?)2, 1, 0), (laptop.MemoryFiles, laptop.MemoryProjects, laptop.MemoryPulled));
        Assert.Equal(((int?)1, 1, 2), (desktop.MemoryFiles, desktop.MemoryProjects, desktop.MemoryPulled));
        Assert.Equal(2, MachinesPresenter.Record(desktop)["memory"]!["pulled"]!.GetValue<int>());
    }

    [Fact]
    public async Task Rename_sends_the_new_name_under_the_same_id_and_keeps_it_here()
    {
        var transcripts = new Transcripts([Laptop, Desktop]);
        var machine = new Machine(Laptop.Id);

        var result = await Sut(transcripts, machine: machine).RenameAsync(Registry, "work-laptop", null, CancellationToken.None);

        Assert.True(result.Renamed);
        Assert.True(result.ThisMachine);
        Assert.Equal("laptop", result.Before!.Name);
        Assert.Equal([(Laptop.Id, "work-laptop", "linux")], transcripts.Registered);
        Assert.Equal(["work-laptop"], machine.Renames);
    }

    [Theory]
    [InlineData("desktop")]
    [InlineData("DESKTOP")]
    public async Task Rename_with_machine_renames_another_by_name_and_leaves_this_one_alone(string wanted)
    {
        var transcripts = new Transcripts([Laptop, Desktop]);
        var machine = new Machine(Laptop.Id);

        var result = await Sut(transcripts, machine: machine).RenameAsync(Registry, "gaming-pc", wanted, CancellationToken.None);

        Assert.True(result.Renamed);
        Assert.False(result.ThisMachine);
        Assert.Equal([(Desktop.Id, "gaming-pc", "windows")], transcripts.Registered);
        Assert.Empty(machine.Renames);
    }

    [Fact]
    public async Task Rename_with_machine_finds_one_by_the_start_of_its_id()
    {
        var transcripts = new Transcripts([Laptop, Desktop]);

        var result = await Sut(transcripts).RenameAsync(Registry, "gaming-pc", Desktop.Id.ToString()[..8], CancellationToken.None);

        Assert.True(result.Renamed);
        Assert.Equal(Desktop.Id, Assert.Single(transcripts.Registered).Id);
    }

    [Fact]
    public async Task Rename_with_a_name_two_machines_share_renames_neither_and_lists_both()
    {
        var twin = Laptop with { Id = Guid.NewGuid() };
        var transcripts = new Transcripts([Laptop, twin, Desktop]);

        var result = await Sut(transcripts).RenameAsync(Registry, "x", "laptop", CancellationToken.None);

        Assert.True(result.NoMatch);
        Assert.Equal([Laptop.Id, twin.Id], result.Candidates.Select(c => c.Id));
        Assert.Empty(transcripts.Registered);
    }

    [Fact]
    public async Task Rename_with_a_read_only_token_is_refused_before_anything_is_sent()
    {
        var transcripts = new Transcripts([Laptop]);

        var result = await Sut(transcripts, readOnly: true).RenameAsync(Registry, "x", null, CancellationToken.None);

        Assert.Equal(SessionSyncFailure.ReadOnlyToken, result.Failure);
        Assert.Equal(0, transcripts.MachineCalls);
    }

    [Fact]
    public void Labels_add_the_start_of_the_id_only_to_names_two_machines_share()
    {
        var twin = Laptop with { Id = Guid.NewGuid() };
        var unnamed = Guid.NewGuid();
        var label = MachineLabels.For([(Laptop.Id, "laptop"), (twin.Id, "LAPTOP"), (Desktop.Id, "desktop"), (unnamed, null)]);

        Assert.Equal($"laptop ({Laptop.Id.ToString()[..8]})", label(Laptop.Id, "laptop"));
        Assert.Equal("desktop", label(Desktop.Id, "desktop"));
        Assert.Equal($"unregistered machine {unnamed.ToString()[..8]}", label(unnamed, null));
    }

    [Fact]
    public async Task A_full_page_of_sessions_reads_as_that_many_or_more()
    {
        var transcripts = new Transcripts([Laptop]) { Sessions = { [Laptop.Id] = MachineService.SessionLimit } };

        var row = Assert.Single((await Sut(transcripts).ListAsync(Registry, CancellationToken.None)).Machines);

        Assert.True(row.MoreSessions);
        Assert.True(MachinesPresenter.Record(row)["sessions"]!["more"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_registry_without_snapshots_or_memory_leaves_those_unknown_and_is_not_asked()
    {
        var snapshots = new Snapshots();
        var memory = new Memory();

        var result = await Sut(new Transcripts([Laptop]), snapshots, memory, capabilities: ["sessions"]).ListAsync(Registry, CancellationToken.None);

        var row = Assert.Single(result.Machines);
        Assert.False(result.SnapshotsKnown);
        Assert.Null(row.MemoryFiles);
        Assert.Equal(0, snapshots.Calls + memory.Calls);
        var json = MachinesPresenter.Record(row);
        Assert.False(json.ContainsKey("snapshot"));
        Assert.False(json.ContainsKey("memory"));
        Assert.Equal(Laptop.Id.ToString(), json["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_failed_part_is_unknown_but_a_failed_machine_list_fails_the_command()
    {
        var parts = await Sut(new Transcripts([Laptop]), new Snapshots { Fails = true }, new Memory { Fails = true }).ListAsync(Registry, CancellationToken.None);
        var listed = await Sut(new Transcripts([Laptop]) { Fails = true }).ListAsync(Registry, CancellationToken.None);

        Assert.Equal(SessionSyncFailure.None, parts.Failure);
        Assert.False(parts.SnapshotsKnown);
        Assert.Null(parts.Machines[0].MemoryFiles);
        Assert.Equal(SessionSyncFailure.RegistryUnreachable, listed.Failure);
    }

    [Fact]
    public async Task Signed_out_asks_the_registry_nothing()
    {
        var transcripts = new Transcripts([Laptop]);

        var result = await Sut(transcripts, signedIn: false).ListAsync(Registry, CancellationToken.None);

        Assert.Equal(SessionSyncFailure.NotLoggedIn, result.Failure);
        Assert.Equal(0, transcripts.MachineCalls);
    }

    private static MachineService Sut(
        Transcripts transcripts, Snapshots? snapshots = null, Memory? memory = null, Guid? thisMachine = null, bool signedIn = true,
        string[]? capabilities = null, Machine? machine = null, bool readOnly = false) =>
        new(new Tokens(signedIn, readOnly), new Capabilities(capabilities ?? ["sessions", "config-snapshots", "memory"]), transcripts, snapshots ?? new Snapshots(),
            memory ?? new Memory(), machine ?? new Machine(thisMachine ?? Guid.NewGuid()));

    private static RemoteSnapshot Snapshot(RemoteMachine m, int version) => new(m.Id, m.Name, m.OperatingSystem, "claude-code", version, "h", 12, 100, Now);

    // Every copy's machine sent a version of the file, unless it is among those that only pulled it.
    private static RemoteMemoryListedFile File(string path, params RemoteMemoryCopy[] copies) => Pulled(path, [], copies);

    private static RemoteMemoryListedFile Pulled(string path, RemoteMachine[] pulledBy, params RemoteMemoryCopy[] copies) => new()
    {
        Path = path,
        Copies = copies,
        Versions = [.. copies.Where(c => pulledBy.All(m => m.Id != c.MachineId)).Select((c, i) => new RemoteMemoryVersion { Version = i + 1, MachineId = c.MachineId })],
        UpdatedAt = Now,
    };

    private static RemoteMemoryCopy Copy(RemoteMachine m, bool deleted = false) =>
        new() { MachineId = m.Id, MachineName = m.Name, Folder = "f", Version = 1, DeletedAt = deleted ? Now : null };

    private sealed class Tokens(bool signedIn, bool readOnly) : IAccessTokenProvider
    {
        public Task<SessionLookup> GetSessionAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult(signedIn
            ? new SessionLookup(SessionState.Current, new StoredToken { Registry = Registry, AccessToken = "tok" })
            {
                Token = readOnly ? new AccessTokenInfo { Name = "ci", ReadOnly = true } : null,
            }
            : new SessionLookup(SessionState.None, null));
    }

    private sealed class Capabilities(string[] listed) : IRegistryCapabilities
    {
        public Task<RegistryCheck> RequireAsync(Uri registry, CancellationToken cancellationToken, params string[] capabilities) =>
            Task.FromResult(new RegistryCheck(RegistryCheckFailure.None, null, null, new RegistryMeta { ApiMajors = [1], Capabilities = listed }));

        public Task<RegistryCheck> RequireListedAsync(Uri registry, CancellationToken cancellationToken, params string[] capabilities) =>
            RequireAsync(registry, cancellationToken, capabilities);
    }

    private sealed class Machine(Guid id) : IMachineIdentity
    {
        public List<string> Renames { get; } = [];
        public MachineInfo Get() => new(id, "here", "linux");
        public bool IsRegisteredWith(Uri registry) => true;
        public void MarkRegistered(Uri registry) { }
        public void ForgetRegistration(Uri registry) => throw new NotSupportedException();

        public void Rename(string name) => Renames.Add(name);
    }

    private sealed class Transcripts(IReadOnlyList<RemoteMachine> machines) : ITranscriptApi
    {
        public Dictionary<Guid, int> Sessions { get; } = [];
        public List<TranscriptListQuery> Queries { get; } = [];
        public bool Fails { get; init; }
        public int MachineCalls { get; private set; }

        public Task<ApiResult<IReadOnlyList<RemoteMachine>>> ListMachinesAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
        {
            MachineCalls++;
            return Task.FromResult(Fails ? ApiResult<IReadOnlyList<RemoteMachine>>.Fail("down") : ApiResult<IReadOnlyList<RemoteMachine>>.Success(machines));
        }

        public Task<ApiResult<IReadOnlyList<RemoteTranscript>>> ListAsync(Uri registry, string accessToken, TranscriptListQuery query, CancellationToken cancellationToken)
        {
            lock (Queries)
                Queries.Add(query);
            var count = Math.Min(query.Limit, Sessions.GetValueOrDefault(query.Machine!.Value));
            IReadOnlyList<RemoteTranscript> page = [.. Enumerable.Range(0, count).Select(i => new RemoteTranscript { Key = $"s{i}", MachineId = query.Machine.Value, LastActivityAt = Now.AddHours(-i) })];
            return Task.FromResult(ApiResult<IReadOnlyList<RemoteTranscript>>.Success(page));
        }

        public List<(Guid Id, string Name, string OperatingSystem)> Registered { get; } = [];

        public Task<ApiResult<bool>> RegisterMachineAsync(Uri registry, string accessToken, Guid id, string name, string operatingSystem, CancellationToken cancellationToken)
        {
            Registered.Add((id, name, operatingSystem));
            return Task.FromResult(ApiResult<bool>.Success(true));
        }
        public Task<ApiResult<TranscriptPosition>> RegisterTranscriptAsync(Uri registry, string accessToken, LocalTranscript transcript, Guid machineId, ProjectFacts? project, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AppendResult> AppendAsync(Uri registry, string accessToken, string harness, string key, int revision, long offset, Guid machineId, ReadOnlyMemory<byte> chunk, ChunkEncoding encoding, bool sessionEnded, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<bool>> EndedAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ApiResult<bool>> DeleteAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<IReadOnlyList<TranscriptLookup>>> LookupAsync(Uri registry, string accessToken, IReadOnlyList<LocalTranscript> transcripts, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<TranscriptDetail>> GetAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<TranscriptDetail>> GetByIdAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<Stream>> OpenRedactedContentAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<IReadOnlyList<SessionSkill>>> GetSkillsAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<IReadOnlyList<SessionAgent>>> GetAgentsAsync(Uri registry, string accessToken, string harness, string key, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Snapshots : IConfigurationApi
    {
        public IReadOnlyList<RemoteSnapshot> Listed { get; init; } = [];
        public bool Fails { get; init; }
        public int Calls { get; private set; }

        public Task<ConfigReply<IReadOnlyList<RemoteSnapshot>>> ListSnapshotsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ConfigReply<IReadOnlyList<RemoteSnapshot>>(Fails ? null : Listed, null, !Fails));
        }

        public Task<ConfigReply<SnapshotPushed>> PushSnapshotAsync(Uri registry, string accessToken, Guid machineId, JsonObject document, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigReply<SnapshotContent>> GetSnapshotAsync(Uri registry, string accessToken, Guid machineId, int? version, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigReply<ConfigDiff>> DiffAsync(Uri registry, string accessToken, JsonObject left, JsonObject right, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigReply<bool>> DeleteSnapshotAsync(Uri registry, string accessToken, Guid machineId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigReply<ConfigurationList>> ListConfigurationsAsync(Uri registry, string accessToken, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigReply<ConfigurationContent>> GetConfigurationAsync(Uri registry, string accessToken, string name, int? version, bool redacted, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigReply<ConfigurationPushed>> PushConfigurationAsync(Uri registry, string accessToken, string name, int baseVersion, JsonObject? document, Guid? fromMachine, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigReply<bool>> RenameConfigurationAsync(Uri registry, string accessToken, string name, string newName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConfigReply<bool>> DeleteConfigurationAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Memory : IMemoryApi
    {
        public Dictionary<Guid, RemoteMemoryListedFile[]> Projects { get; } = [];
        public bool Fails { get; init; }
        public int Calls { get; private set; }

        public Task<ApiResult<IReadOnlyList<RemoteMemoryProject>>> ListMemoryProjectsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
        {
            Calls++;
            IReadOnlyList<RemoteMemoryProject> listed = [.. Projects.Select(p => new RemoteMemoryProject { ProjectId = p.Key, ProjectName = "p", Files = p.Value.Length })];
            return Task.FromResult(Fails ? ApiResult<IReadOnlyList<RemoteMemoryProject>>.Fail("down") : ApiResult<IReadOnlyList<RemoteMemoryProject>>.Success(listed));
        }

        public Task<ApiResult<RemoteMemoryProjectFiles>> ListMemoryFilesAsync(Uri registry, string accessToken, Guid projectId, CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<RemoteMemoryProjectFiles>.Success(new RemoteMemoryProjectFiles { ProjectId = projectId, ProjectName = "p", Files = Projects[projectId] }));

        public Task<ApiResult<MemoryPushResponse>> PushMemoryAsync(Uri registry, string accessToken, Guid machineId, ProjectFacts? facts, IReadOnlyList<MemoryUpload> files, IReadOnlyList<string> deleted, MemoryHarnessFolder? harnessFolder, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<RemoteMemoryContent>> GetMemoryContentAsync(Uri registry, string accessToken, Guid projectId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<RemoteMemoryContent>> GetRedactedMemoryContentAsync(Uri registry, string accessToken, Guid projectId, string? path, int? version, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<RemoteMemoryFile>> GetMemoryFileAsync(Uri registry, string accessToken, Guid projectId, string path, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<RemoteMemoryFileLocation>> LocateMemoryFileAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<bool>> RecordPulledMemoryAsync(Uri registry, string accessToken, Guid machineId, Guid projectId, ProjectFacts facts, IReadOnlyList<PulledMemoryFile> files, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<MemoryWriteAnswer>> WriteMemoryFileAsync(Uri registry, string accessToken, Guid machineId, Guid projectId, string path, byte[] content, int? baseVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<MemoryDeleteAnswer>> DeleteMemoryFileAsync(Uri registry, string accessToken, Guid projectId, string path, bool allVersions, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ApiResult<MemoryMoveAnswer>> MoveMemoryFileAsync(Uri registry, string accessToken, Guid id, string project, string? path, bool merge, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<IReadOnlyList<MemoryRelationAnswer>>> GetMemoryRelationsAsync(Uri registry, string accessToken, Guid projectId, IReadOnlyList<MemoryRelationQuestion> files, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<string>> GetMemoryTemplateAsync(Uri registry, string accessToken, string path, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
