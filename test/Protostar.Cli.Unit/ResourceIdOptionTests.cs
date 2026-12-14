using Protostar.Cli.Commands;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for the <c>--id</c> options (registry ADR 0009): a resource is named by its name or by its whole id, never both.</summary>
public sealed class ResourceIdOptionTests
{
    private static readonly string Id = Guid.NewGuid().ToString();

    [Fact]
    public void A_name_or_a_whole_id_alone_is_accepted()
    {
        Assert.True(ResourceId.Validate(null, "notes", "skill", "protostar skills remote").Successful);
        Assert.True(ResourceId.Validate(Id, "", "skill", "protostar skills remote").Successful);
    }

    [Fact]
    public void Neither_both_nor_part_of_an_id_is_accepted()
    {
        Assert.False(ResourceId.Validate(null, "", "skill", "protostar skills remote").Successful);
        Assert.False(ResourceId.Validate(Id, "notes", "skill", "protostar skills remote").Successful);
        Assert.False(ResourceId.Validate(Id[..8], "", "skill", "protostar skills remote").Successful);
    }

    [Fact]
    public void A_rename_by_id_takes_only_the_new_name()
    {
        Assert.Equal("journal", new SkillsRenameCommand.Settings { Id = Id, OldName = "journal" }.Renamed);
        Assert.True(new SkillsRenameCommand.Settings { Id = Id, OldName = "journal" }.Validate().Successful);
        Assert.False(new SkillsRenameCommand.Settings { Id = Id, OldName = "notes", NewName = "journal" }.Validate().Successful);
        Assert.True(new AgentsRenameCommand.Settings { OldName = "notes", NewName = "journal" }.Validate().Successful);
        Assert.False(new AgentsRenameCommand.Settings { Id = Id }.Validate().Successful);
    }

    [Fact]
    public void A_session_is_named_by_its_id_or_its_registry_id_and_a_snapshot_by_its_machine_or_its_id()
    {
        Assert.True(new SessionsShowCommand.Settings { RegistryId = Id }.Validate().Successful);
        Assert.False(new SessionsDeleteCommand.Settings { Id = "7d3c", RegistryId = Id }.Validate().Successful);
        Assert.True(new ConfigShowCommand.Settings { Id = Id }.Validate().Successful);
        Assert.False(new ConfigDeleteCommand.Settings { Id = Id, Machine = "laptop" }.Validate().Successful);
        Assert.Equal(Id, new ConfigShowCommand.Settings { Id = Id }.Snapshot);
        Assert.False(new ConfigShowCommand.Settings { Id = Id, Name = "work" }.Validate().Successful);
        Assert.False(new ConfigShowCommand.Settings { Id = "130dabf2" }.Validate().Successful);
    }
}
