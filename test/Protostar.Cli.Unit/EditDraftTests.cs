using Protostar.Cli.Agents;
using Protostar.Cli.Infrastructure;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The draft <c>create</c> and <c>edit</c> hand to the editor, and the names <c>create</c> accepts.</summary>
public sealed class EditDraftTests
{
    [Fact]
    public void A_draft_keeps_the_item_file_name_and_its_bytes_in_a_folder_of_its_own()
    {
        var path = Draft.Create("planner.md", [1, 2, 3]);
        try
        {
            Assert.Equal("planner.md", Path.GetFileName(path));
            Assert.StartsWith("protostar-edit-", Path.GetFileName(Path.GetDirectoryName(path)));
            Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        }
        finally
        {
            Draft.Discard(path);
        }

        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [Fact]
    public void An_editor_that_saves_by_renaming_a_new_file_over_the_draft_is_read_back_by_its_path()
    {
        var path = Draft.Create("SKILL.md", "old"u8.ToArray());
        try
        {
            // What vim and VS Code do: write beside the file, then rename over it, so the inode changes.
            File.WriteAllText(path + ".swp", "new");
            File.Move(path + ".swp", path, overwrite: true);
            Assert.Equal("new", File.ReadAllText(path));
        }
        finally
        {
            Draft.Discard(path);
        }
    }

    [Fact]
    public void Discard_leaves_alone_a_file_outside_a_draft_folder()
    {
        var folder = Directory.CreateTempSubdirectory("not-a-draft-");
        var path = Path.Combine(folder.FullName, "keep.md");
        File.WriteAllText(path, "keep");
        try
        {
            Draft.Discard(path);
            Assert.True(File.Exists(path));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("planner")]
    [InlineData("code-review")]
    [InlineData("my agent")]
    public void A_plain_name_can_be_created(string name) => Assert.Null(AgentEditService.NameProblem(name));

    [Theory]
    [InlineData("")]
    [InlineData(" padded")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData(".hidden")]
    [InlineData("ends.")]
    [InlineData("what?")]
    public void A_name_that_cannot_be_a_file_name_is_refused(string name) => Assert.NotNull(AgentEditService.NameProblem(name));
}
