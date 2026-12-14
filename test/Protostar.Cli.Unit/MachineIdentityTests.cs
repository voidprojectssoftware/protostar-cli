using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Naming this machine (cli#309): the name is kept in <c>machine.json</c> and sent at the next registration.</summary>
[Collection("ProtostarConfigDir")]
public sealed class MachineIdentityTests : IDisposable
{
    private static readonly Uri Registry = new("https://registry.test");

    private readonly string _dir = Directory.CreateTempSubdirectory("pstar-machine-").FullName;
    private readonly string? _previous = Environment.GetEnvironmentVariable("PROTOSTAR_CONFIG_DIR");

    public MachineIdentityTests() => Environment.SetEnvironmentVariable("PROTOSTAR_CONFIG_DIR", _dir);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PROTOSTAR_CONFIG_DIR", _previous);
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void A_new_machine_is_named_after_the_host()
    {
        Assert.Equal(Environment.MachineName, Signed().Get().Name);
    }

    [Fact]
    public void A_rename_keeps_the_id_survives_a_new_run_and_registers_again()
    {
        var machine = Signed();
        var id = machine.Get().Id;
        machine.MarkRegistered(Registry);

        machine.Rename("work-laptop");

        var next = Signed();
        Assert.Equal((id, "work-laptop"), (next.Get().Id, next.Get().Name));
        Assert.False(next.IsRegisteredWith(Registry));
    }

    [Fact]
    public void A_tokens_machine_keeps_the_tokens_name_until_it_is_given_one()
    {
        var info = new AccessTokenInfo { Name = "council-3", MachineId = Guid.NewGuid() };
        var machine = Token(info);
        Assert.Equal("council-3", machine.Get().Name);
        Assert.False(File.Exists(Path.Combine(_dir, "machine.json")));

        machine.MarkRegistered(Registry);
        machine.Rename("sofia-desktop");

        Assert.False(machine.IsRegisteredWith(Registry));
        Assert.Equal((info.MachineId, "sofia-desktop"), (Token(info).Get().Id, Token(info).Get().Name));
        Assert.Equal("ci", Token(new AccessTokenInfo { Name = "ci", MachineId = Guid.NewGuid() }).Get().Name);
    }

    private static MachineIdentity Signed() => new(EnvironmentTokens.None, AccessTokenChecks.Unused);

    private static MachineIdentity Token(AccessTokenInfo info) => new(EnvironmentTokens.Set(), AccessTokenChecks.Described(info));
}
