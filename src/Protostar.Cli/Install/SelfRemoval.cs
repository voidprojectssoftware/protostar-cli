using System.Diagnostics;
using System.Text;

namespace Protostar.Cli.Install;

/// <summary>
/// Removes protostar's own files when an uninstall is deleting the currently running binary.
///
/// On Windows a running executable's image is locked, so a self-uninstall cannot delete its own
/// <c>protostar.exe</c> in-process (it fails with "Access to the path is denied"). The fix: hand the
/// deletion to a detached <c>cmd.exe</c> that retries until the lock releases as we exit, then deletes
/// its own script. Unix can unlink a running binary, so this is Windows-only.
/// </summary>
internal static class SelfRemoval
{
    // Backstop so a genuinely stuck file (some other process holding a handle) can never spin the
    // helper forever. Our process exits within milliseconds of spawning it, so in practice the
    // delete succeeds on the first or second pass; this cap is only ever hit when something is wrong.
    private const int MaxTries = 30;

    /// <summary>True when <paramref name="targetFile"/> is this process's own executable.</summary>
    public static bool IsRunningExecutable(string targetFile)
    {
        var self = Environment.ProcessPath;
        if (self is null)
            return false;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(self), Path.GetFullPath(targetFile), comparison);
    }

    /// <summary>
    /// Schedules removal of <paramref name="files"/> once this process exits, then of each of
    /// <paramref name="emptyFolders"/> in order. Windows only.
    /// </summary>
    /// <remarks>
    /// A detached helper retries the file deletes until the running image is unlocked. The folders are
    /// removed without their contents, so one that still holds a file of someone else's stays.
    /// </remarks>
    public static void ScheduleAfterExit(IReadOnlyList<string> files, IReadOnlyList<string> emptyFolders)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Deferred self-removal is only needed on Windows.");

        var scriptPath = Path.Combine(Path.GetTempPath(), $"protostar-uninstall-{Guid.NewGuid():N}.cmd");
        // ASCII batch, no BOM: cmd.exe mis-parses a UTF-8 BOM on the first line.
        File.WriteAllText(scriptPath, BuildScript(files, emptyFolders), new UTF8Encoding(false));

        var psi = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe",
            // The helper must not run from inside the directory it is about to remove, or that
            // directory would be in use as its working directory and rmdir would fail.
            WorkingDirectory = Path.GetTempPath(),
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        // /D skips any AutoRun command a user profile might have wired into cmd.
        psi.ArgumentList.Add("/D");
        psi.ArgumentList.Add("/C");
        psi.ArgumentList.Add(scriptPath);

        // Detached: .NET does not place the child in a kill-on-close job, so it outlives us.
        Process.Start(psi);
    }

    /// <summary>
    /// Builds the batch the helper runs: delete the files, and while any survive (the running image is
    /// still locked) wait a beat and retry, then remove the folders that are empty and delete the script
    /// itself. Internal for unit testing.
    /// </summary>
    internal static string BuildScript(IReadOnlyList<string> files, IReadOnlyList<string> emptyFolders)
    {
        // Only files are deleted, never a folder with what is in it: the folder may be shared.
        var deletes = string.Join("\n", files.Select(file => $"del /F /Q \"{file}\" 2>nul"));
        var existsChecks = string.Join("\n", files.Select(file => $"if exist \"{file}\" goto wait"));
        // rmdir without /S fails on a folder that is not empty, which is what keeps someone else's files.
        var prune = string.Concat(emptyFolders.Select(folder => $"rmdir \"{folder}\" 2>nul\n"));

        // Notes on the fixed parts:
        //  - ping is a reliable ~1s sleep when detached without a console; `timeout` errors there
        //    because it cannot read the (redirected) console input.
        //  - `(goto)` with no label pops the batch context so cmd stops reading this file, after
        //    which `&` deletes the script itself.
        var script = $"""
            @echo off
            setlocal
            set /a tries=0
            :retry
            {deletes}
            {existsChecks}
            goto done
            :wait
            set /a tries+=1
            if %tries% geq {MaxTries} goto done
            ping -n 2 127.0.0.1 >nul 2>&1
            goto retry
            :done
            {prune}(goto) 2>nul & del /F /Q "%~f0"
            """;

        // cmd.exe wants CRLF line endings; normalise regardless of how this source file is checked out.
        return script.ReplaceLineEndings("\r\n");
    }
}
