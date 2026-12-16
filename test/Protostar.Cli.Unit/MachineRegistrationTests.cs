using Protostar.Cli.Harness;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

public sealed class MachineRegistrationTests
{
    private static readonly Uri Registry = new("https://registry.example");
    private static readonly Guid Id = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [Fact]
    public async Task A_machine_not_yet_registered_is_registered_under_its_own_id_name_and_system_and_remembered()
    {
        var machine = new Machine(registered: false);
        var api = new Transcripts(ok: true);

        await new MachineRegistration(api, machine).EnsureAsync(Registry, "tok", CancellationToken.None);

        Assert.Equal((Id, "laptop", "linux"), Assert.Single(api.Registered));
        Assert.True(machine.IsRegisteredWith(Registry));
    }

    [Fact]
    public async Task A_machine_already_registered_is_not_registered_again()
    {
        var api = new Transcripts(ok: true);

        await new MachineRegistration(api, new Machine(registered: true)).EnsureAsync(Registry, "tok", CancellationToken.None);

        Assert.Empty(api.Registered);
    }

    [Fact]
    public async Task A_registration_that_fails_is_not_remembered_so_the_next_push_tries_again()
    {
        var machine = new Machine(registered: false);

        await new MachineRegistration(new Transcripts(ok: false), machine).EnsureAsync(Registry, "tok", CancellationToken.None);

        Assert.False(machine.IsRegisteredWith(Registry));
    }

    private sealed class Machine(bool registered) : IMachineIdentity
    {
        private bool _registered = registered;

        public MachineInfo Get() => new(Id, "laptop", "linux");
        public bool IsRegisteredWith(Uri registry) => _registered;
        public void ForgetRegistration(Uri registry) => throw new NotSupportedException();

        public void Rename(string name) => throw new NotSupportedException();

        public void MarkRegistered(Uri registry) => _registered = true;
    }

    private sealed class Transcripts(bool ok) : ITranscriptApi
    {
        public List<(Guid Id, string Name, string OperatingSystem)> Registered { get; } = [];

        public Task<ApiResult<bool>> RegisterMachineAsync(Uri registry, string accessToken, Guid id, string name, string operatingSystem, CancellationToken cancellationToken)
        {
            Registered.Add((id, name, operatingSystem));
            return Task.FromResult(ok ? ApiResult<bool>.Success(true) : ApiResult<bool>.Fail("down"));
        }

        public Task<ApiResult<IReadOnlyList<RemoteMachine>>> ListMachinesAsync(Uri registry, string accessToken, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApiResult<IReadOnlyList<RemoteTranscript>>> ListAsync(Uri registry, string accessToken, TranscriptListQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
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
}
