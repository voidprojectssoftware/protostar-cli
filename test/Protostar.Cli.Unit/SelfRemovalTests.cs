using Protostar.Cli.Install;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// In-process tests for <see cref="SelfRemoval"/>: the helper that lets a Windows self-uninstall
/// delete its own locked binary by deferring removal to a detached process. These assert detection
/// and the generated batch's shape; the end-to-end "binary actually deletes itself" path is covered
/// by the black-box Uninstall feature.
/// </summary>
public sealed class SelfRemovalTests
{
    [Fact]
    public void IsRunningExecutable_is_true_for_the_current_process_path()
    {
        var self = Environment.ProcessPath;
        Assert.NotNull(self);
        Assert.True(SelfRemoval.IsRunningExecutable(self!));
    }

    [Fact]
    public void IsRunningExecutable_is_false_for_an_unrelated_path()
    {
        var other = Path.Combine(Path.GetTempPath(), "definitely-not-me", "protostar.exe");
        Assert.False(SelfRemoval.IsRunningExecutable(other));
    }

    [Fact]
    public void BuildScript_deletes_only_the_files_and_removes_folders_only_when_empty()
    {
        var dir = Path.Combine(Path.GetTempPath(), "protostar-selfremoval-" + Guid.NewGuid().ToString("N"));
        var exe = Path.Combine(dir, "protostar.exe");
        var dll = Path.Combine(dir, "protostar.dll");
        var sub = Path.Combine(dir, "de");

        var script = SelfRemoval.BuildScript([exe, dll], [sub, dir]);

        Assert.Contains($"del /F /Q \"{exe}\"", script);
        Assert.Contains($"del /F /Q \"{dll}\"", script);
        // Retries until the locked image is released, then self-deletes.
        Assert.Contains($"if exist \"{exe}\" goto wait", script);
        Assert.Contains("(goto) 2>nul & del /F /Q \"%~f0\"", script);
        // Without /S, rmdir fails on a folder that still holds someone else's file, and the subfolder goes first.
        Assert.DoesNotContain("/S", script);
        Assert.True(script.IndexOf($"rmdir \"{sub}\" 2>nul", StringComparison.Ordinal)
            < script.IndexOf($"rmdir \"{dir}\" 2>nul", StringComparison.Ordinal));
    }
}
