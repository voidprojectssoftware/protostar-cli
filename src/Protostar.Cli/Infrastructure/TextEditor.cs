using System.Diagnostics;

namespace Protostar.Cli.Infrastructure;

/// <summary>Opens a file in the user's text editor and waits for it to close: the editor step of <c>create</c> and <c>edit</c> (ADR 0002).</summary>
internal interface ITextEditor
{
    /// <summary>Opens <paramref name="path"/> and waits until the editor exits.</summary>
    /// <returns><c>null</c> when the editor exited cleanly; otherwise why the file could not be edited.</returns>
    /// <remarks>
    /// The caller reads the file back by its path afterwards, so an editor that saves by writing a new file and renaming it
    /// over the old one (vim, VS Code) is seen the same as one that writes in place.
    /// </remarks>
    string? Edit(string path);
}

/// <summary>Production <see cref="ITextEditor"/>: <c>$VISUAL</c>, then <c>$EDITOR</c>, then a default for the system.</summary>
/// <remarks>
/// A command named by the environment may carry arguments (<c>code --wait</c>), so it runs through the shell with the file as
/// its last argument. The system default (nano or vi, Notepad on Windows, TextEdit on macOS) is only used on a terminal; a
/// script names its editor in <c>EDITOR</c> or passes <c>--from</c>.
/// </remarks>
internal sealed class TextEditor : ITextEditor
{
    /// <inheritdoc />
    public string? Edit(string path)
    {
        var named = Environment.GetEnvironmentVariable("VISUAL") is { Length: > 0 } visual ? visual
            : Environment.GetEnvironmentVariable("EDITOR") is { Length: > 0 } editor ? editor
            : null;
        if (named is null && !Terminal.CanType)
            return $"{(Terminal.NoInput is null ? "There is no terminal to open an editor in" : $"No editor opens, as {Terminal.WhyNotAsked}")}. Set EDITOR, or pass --from FILE (or {Draft.FromStandardInput} for standard input).";

        var start = named is not null ? Shell(named, path) : Default(path);
        if (start is null)
            return "No text editor was found. Set EDITOR, or pass --from FILE.";

        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return "The editor could not be started.";
            process.WaitForExit();
            return process.ExitCode == 0 ? null : $"The editor exited with code {process.ExitCode}, so nothing was used.";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"The editor could not be started: {ex.Message}";
        }
    }

    // The user's command line with the file appended, as their shell would run it.
    private static ProcessStartInfo Shell(string command, string path)
    {
        if (OperatingSystem.IsWindows())
            return new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", $"{command} \"{path}\"" }, UseShellExecute = false };

        // "$@" passes the path as one argument whatever it holds; the command itself is left for the shell to split.
        return new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", $"{command} \"$@\"", "protostar-editor", path }, UseShellExecute = false };
    }

    private static ProcessStartInfo? Default(string path)
    {
        if (OperatingSystem.IsWindows())
            return new ProcessStartInfo("notepad.exe") { ArgumentList = { path }, UseShellExecute = false };
        if (OperatingSystem.IsMacOS())
            return new ProcessStartInfo("open") { ArgumentList = { "-W", "-n", "-t", path }, UseShellExecute = false };

        foreach (var candidate in new[] { "nano", "vi" })
        {
            var found = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => Path.Combine(d, candidate)).FirstOrDefault(File.Exists);
            if (found is not null)
                return new ProcessStartInfo(found) { ArgumentList = { path }, UseShellExecute = false };
        }

        return null;
    }
}

/// <summary>A file the user edits outside the registry and this machine's harness folders: one per <c>create</c> or <c>edit</c>.</summary>
/// <remarks>
/// Each draft has a folder of its own under the system's temporary folder, so the file keeps the item's own name (and an
/// editor its syntax colouring). It is removed once its content was used or nothing changed, and kept, with its path
/// printed, when the registry refused it, so the work is never lost.
/// </remarks>
internal static class Draft
{
    /// <summary>How <c>--from</c> is written to read standard input: as one word, since Spectre refuses a <c>-</c> on its own as an option with no name.</summary>
    public const string FromStandardInput = "--from=-";

    /// <summary>Writes <paramref name="content"/> to a new draft named <paramref name="fileName"/> and returns its full path.</summary>
    public static string Create(string fileName, byte[] content)
    {
        var folder = Directory.CreateTempSubdirectory("protostar-edit-").FullName;
        var path = Path.Combine(folder, fileName);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>Deletes the draft at <paramref name="path"/> and its folder; never throws.</summary>
    public static void Discard(string path)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { } folder && Path.GetFileName(folder).StartsWith("protostar-edit-", StringComparison.Ordinal))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in the temporary folder, which the system clears.
        }
    }

    /// <summary>Returns <paramref name="path"/> when the draft differs from <paramref name="original"/>, so work in it is kept; otherwise discards it and returns <c>null</c>.</summary>
    public static string? KeepIfChanged(string path, byte[] original)
    {
        try
        {
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original))
                return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path;
        }

        Discard(path);
        return null;
    }

    /// <summary>The bytes <c>--from</c> names: a file, or standard input for <c>-</c>; <c>null</c> with the reason when it cannot be read.</summary>
    public static (byte[]? Content, string? Problem) ReadFrom(string from)
    {
        try
        {
            if (from == "-")
            {
                using var input = Console.OpenStandardInput();
                using var buffer = new MemoryStream();
                input.CopyTo(buffer);
                return (buffer.ToArray(), null);
            }

            return (File.ReadAllBytes(from), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, $"Could not read {from}: {ex.Message}");
        }
    }
}

/// <summary>How an <c>edit</c> of a skill or agent ended.</summary>
internal enum EditOutcome
{
    /// <summary>The draft was unchanged; nothing was sent.</summary>
    Unchanged,

    /// <summary>The draft's <c>name</c> line changed, which is a rename; nothing was sent and the draft is kept.</summary>
    NameChanged,

    /// <summary>The registry stored the edit as a new version.</summary>
    Pushed,

    /// <summary>The registry refused the edit, or it could not be sent; the draft is kept.</summary>
    Refused,

    /// <summary>The draft could not be read back.</summary>
    Unreadable,
}
