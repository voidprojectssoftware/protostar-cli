using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>A memory file named by its id's first 8 characters, as a session is by its key's (council wave 6).</summary>
public sealed class MemoryFileIdTests
{
    private static readonly Uri Registry = new("https://registry.test");

    [Theory]
    [InlineData("b1b6a869", true)]
    [InlineData("B1B6A869-9F11", true)]
    [InlineData("b1b6a869-9f11-4968-93a7-00cb241d761d", true)]
    [InlineData("b1b6a86", false)]
    [InlineData("notes.md", false)]
    [InlineData("deploy-notes", false)]
    [InlineData("", false)]
    public void An_id_or_its_first_8_characters_is_one(string text, bool parses) =>
        Assert.Equal(parses, MemoryFileId.TryParse(text, out _));

    [Fact]
    public void The_short_form_is_the_first_8_characters_and_matches_its_id()
    {
        var id = Guid.Parse("b1b6a869-9f11-4968-93a7-00cb241d761d");

        Assert.Equal("b1b6a869", MemoryFileId.Short(id));
        Assert.True(MemoryFileId.TryParse("B1B6A869", out var start) && start.Matches(id));
        Assert.Null(start.Whole);
        Assert.Equal(id, ((MemoryFileId)id).Whole);
    }

    [Fact]
    public async Task The_start_of_an_id_finds_the_one_file_whose_id_starts_with_it_in_any_project()
    {
        var wanted = Guid.Parse("b1b6a869-9f11-4968-93a7-00cb241d761d");
        var api = new Memory();
        api.Projects[Guid.NewGuid()] = [new RemoteMemoryListedFile { Id = Guid.NewGuid(), Path = "MEMORY.md" }];
        api.Projects[Guid.NewGuid()] = [new RemoteMemoryListedFile { Id = wanted, Path = "polars.md" }];
        MemoryFileId.TryParse("b1b6a869", out var start);

        var (located, stopped) = await MemoryProjects.LocateAsync(api, Registry, "token", start, CancellationToken.None);

        Assert.Null(stopped);
        Assert.Equal("polars.md", located!.Path);
    }

    [Fact]
    public async Task A_start_no_file_has_or_several_have_stops_with_why()
    {
        var api = new Memory();
        api.Projects[Guid.NewGuid()] =
        [
            new RemoteMemoryListedFile { Id = Guid.Parse("b1b6a869-0000-4968-93a7-00cb241d761d"), Path = "a.md" },
            new RemoteMemoryListedFile { Id = Guid.Parse("b1b6a869-1111-4968-93a7-00cb241d761d"), Path = "b.md" },
        ];
        MemoryFileId.TryParse("b1b6a869", out var several);
        MemoryFileId.TryParse("ffffffff", out var none);

        var (_, ambiguous) = await MemoryProjects.LocateAsync(api, Registry, "token", several, CancellationToken.None);
        var (_, missing) = await MemoryProjects.LocateAsync(api, Registry, "token", none, CancellationToken.None);

        Assert.Equal("2 memory files have an id starting b1b6a869. Give more of it.", ambiguous!.Detail);
        Assert.Equal("No memory file has an id starting ffffffff.", missing!.Detail);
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
        public Task<ApiResult<RemoteMemoryFileLocation>> LocateMemoryFileAsync(Uri registry, string accessToken, Guid id, CancellationToken cancellationToken)
        {
            var (project, file) = Projects.SelectMany(p => p.Value.Select(f => (p.Key, f))).Single(x => x.f.Id == id);
            return Task.FromResult(ApiResult<RemoteMemoryFileLocation>.Success(new RemoteMemoryFileLocation { Id = id, ProjectId = project, ProjectName = "p", Path = file.Path }));
        }
        public Task<ApiResult<bool>> RecordPulledMemoryAsync(Uri registry, string accessToken, Guid machineId, Guid projectId, ProjectFacts facts, IReadOnlyList<PulledMemoryFile> files, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<MemoryWriteAnswer>> WriteMemoryFileAsync(Uri registry, string accessToken, Guid machineId, Guid projectId, string path, byte[] content, int? baseVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<MemoryDeleteAnswer>> DeleteMemoryFileAsync(Uri registry, string accessToken, Guid projectId, string path, bool allVersions, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ApiResult<MemoryMoveAnswer>> MoveMemoryFileAsync(Uri registry, string accessToken, Guid id, string project, string? path, bool merge, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<IReadOnlyList<MemoryRelationAnswer>>> GetMemoryRelationsAsync(Uri registry, string accessToken, Guid projectId, IReadOnlyList<MemoryRelationQuestion> files, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<string>> GetMemoryTemplateAsync(Uri registry, string accessToken, string path, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

}
