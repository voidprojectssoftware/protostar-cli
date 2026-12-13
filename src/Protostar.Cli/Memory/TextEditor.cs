using System.ComponentModel;
using System.Diagnostics;

namespace Protostar.Cli.Memory;

/// <summary>Opens a file in the user's text editor and waits for it to close.</summary>
internal interface ITextEditor
{
    /// <summary>Opens <paramref name="file"/> and returns once the editor exits: <c>null</c> when it exited cleanly, else why not.</summary>
    /// <remarks>
    /// Says nothing about whether the file changed: the caller reads the file again by its path, so an editor that saves by
    /// writing a new file and renaming it over the old one still counts.
    /// </remarks>
    string? Open(string file);
}

/// <summary>Production <see cref="ITextEditor"/>: <c>$VISUAL</c>, then <c>$EDITOR</c>, then the system's plain editor.</summary>
/// <remarks>
/// The command is run by the shell, as git runs its editor, so a value with arguments (<c>code --wait</c>) works. The
/// default is <c>vi</c>, or <c>notepad</c> on Windows. The editor shares the terminal, so the waiting line is paused
/// while it runs.
/// </remarks>
internal sealed class TextEditor : ITextEditor
{
    /// <inheritdoc />
    public string? Open(string file)
    {
        var command = Command();
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", $"{command} \"{file}\"" } }
            // "$0" is the editor command, which may hold arguments; "$1" is the file, passed apart so no quoting is needed.
            : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", command + " \"$1\"", command, file } };
        start.UseShellExecute = false;

        using var paused = Waiting.Pause();
        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            return process.ExitCode == 0 ? null : $"The editor ({command}) exited with code {process.ExitCode}.";
        }
        catch (Win32Exception ex)
        {
            return $"Could not start the editor ({command}): {ex.Message}. Set VISUAL or EDITOR, or give the content with --from.";
        }
    }

    private static string Command()
    {
        foreach (var variable in new[] { "VISUAL", "EDITOR" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { } value && !string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return OperatingSystem.IsWindows() ? "notepad" : "vi";
    }
}
