using Protostar.Cli.Install;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Tests for <see cref="InstalledFiles"/>: an uninstall removes protostar's files and never anyone else's.</summary>
public sealed class InstalledFilesTests : IDisposable
{
    private static readonly string Exe = OperatingSystem.IsWindows() ? "protostar.exe" : "protostar";
    private static readonly string Ext = OperatingSystem.IsWindows() ? ".exe" : "";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "protostar-installedfiles-" + Guid.NewGuid().ToString("N"));
    private readonly string _bin;

    public InstalledFilesTests()
    {
        _bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(_bin);
    }

    [Fact]
    public void A_shared_folder_keeps_the_other_files_and_itself()
    {
        Touch(Exe, $"protostar.old-1{Ext}", $"protostar.new-2{Ext}", "protostar.dll", "protostar.update-lock-not-ours");
        Touch("claude" + Ext, "uv" + Ext, "protostar-helper" + Ext);

        Uninstall();

        Assert.Equal(
            new[] { "claude" + Ext, "protostar-helper" + Ext, "protostar.update-lock-not-ours", "uv" + Ext }.Order(),
            Directory.GetFileSystemEntries(_bin).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void A_folder_left_empty_is_removed()
    {
        Touch(Exe, $"protostar.old-1{Ext}", "protostar.deps.json");

        Assert.False(InstalledFiles.HoldsOthers(_bin, InstalledFiles.Files(_bin), InstalledFiles.Folders(_bin)));
        Uninstall();

        Assert.False(Directory.Exists(_bin));
    }

    [Fact]
    public void A_framework_dependent_install_removes_what_it_listed_and_nothing_outside()
    {
        Touch(Exe, "Spectre.Console.dll", Path.Combine("de", "Spectre.Console.resources.dll"), "mine.txt");
        File.WriteAllText(Path.Combine(_root, "outside.txt"), "");
        InstalledFiles.Record(_bin, ["Spectre.Console.dll", "de/Spectre.Console.resources.dll", "../outside.txt", Path.Combine(_root, "outside.txt")]);

        Assert.True(InstalledFiles.HoldsOthers(_bin, InstalledFiles.Files(_bin), InstalledFiles.Folders(_bin)));
        Uninstall();

        Assert.Equal(["mine.txt"], Directory.GetFileSystemEntries(_bin).Select(Path.GetFileName));
        Assert.True(File.Exists(Path.Combine(_root, "outside.txt")));
    }

    [Fact]
    public void A_linked_launcher_removes_the_link_and_nothing_beside_its_target()
    {
        var real = Path.Combine(_root, "real");
        Directory.CreateDirectory(real);
        var target = Path.Combine(real, Exe);
        var targetLeftover = Path.Combine(real, $"protostar.old-1{Ext}");
        File.WriteAllText(target, "");
        File.WriteAllText(targetLeftover, "");
        if (!TryLink(Path.Combine(_bin, Exe), target))
            return; // Windows without the right to make links.

        Uninstall();

        Assert.False(Directory.Exists(_bin));
        Assert.True(File.Exists(target));
        Assert.True(File.Exists(targetLeftover));
    }

    [Fact]
    public void A_linked_folder_is_emptied_of_protostar_but_the_link_stays()
    {
        var linked = Path.Combine(_root, "linked");
        try
        {
            Directory.CreateSymbolicLink(linked, _bin);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        Touch(Exe);

        Assert.DoesNotContain(InstalledFiles.Folders(linked), f => f.TrimEnd(Path.DirectorySeparatorChar) == linked);
        var files = InstalledFiles.Files(linked);
        foreach (var file in files)
            File.Delete(file);
        InstalledFiles.RemoveEmptyFolders(InstalledFiles.Folders(linked));

        Assert.True(Directory.Exists(linked));
        Assert.True(Directory.Exists(_bin));
    }

    [Fact]
    public void The_current_folder_and_the_home_folder_are_never_removed()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.DoesNotContain(home, InstalledFiles.Folders(home));

        // A user who runs the uninstall from inside the install folder keeps standing in it.
        var current = Directory.GetCurrentDirectory();
        Assert.DoesNotContain(current, InstalledFiles.Folders(current));
    }

    private void Uninstall()
    {
        var files = InstalledFiles.Files(_bin);
        var folders = InstalledFiles.Folders(_bin);
        foreach (var file in files)
            File.Delete(file);
        InstalledFiles.RemoveEmptyFolders(folders);
    }

    private void Touch(params string[] names)
    {
        foreach (var name in names)
        {
            var path = Path.Combine(_bin, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
        }
    }

    private static bool TryLink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
