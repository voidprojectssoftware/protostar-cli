namespace Protostar.Cli.Update;

/// <summary>The folder of the installed binary cannot be written by this user.</summary>
internal sealed class FolderNotWritableException : Exception
{
    public FolderNotWritableException(string directory)
        : base($"You cannot write to {directory}, where this protostar is installed.")
    {
    }
}

/// <summary>The installed executable and the files an update makes beside it.</summary>
/// <remarks>
/// Everything stays in the executable's own folder, because a rename is only atomic within one file system. For
/// <c>protostar.exe</c> the files are <c>protostar.new-ID.exe</c> (a download), <c>protostar.old-ID.exe</c> (the previous
/// version, on Windows) and <c>protostar.update-lock</c>.
/// </remarks>
internal sealed class InstalledBinary
{
    private readonly string _directory;
    private readonly string _name;
    private readonly string _extension;

    /// <param name="path">The executable.</param>
    /// <param name="followLink">
    /// When the executable is a symbolic link, true means the file it points at, so that an update keeps the link, and false
    /// means the link itself, so that an uninstall touches nothing outside the install folder.
    /// </param>
    public InstalledBinary(string path, bool followLink = true)
    {
        Path = (followLink ? File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName : null) ?? System.IO.Path.GetFullPath(path);
        _directory = System.IO.Path.GetDirectoryName(Path)!;
        _extension = OperatingSystem.IsWindows() ? System.IO.Path.GetExtension(Path) : "";
        _name = System.IO.Path.GetFileName(Path)[..^_extension.Length];
    }

    public string Path { get; }

    /// <summary>A new name beside the executable for a download.</summary>
    public string NewDownloadPath() => Beside("new");

    /// <summary>Takes the folder's update lock, held until the result is disposed.</summary>
    /// <remarks>
    /// The lock saves a second update the work and lets the holder delete leftovers. It is not what keeps the binary
    /// whole: every update downloads to a name of its own and ends in a rename, so even two at once leave a whole binary.
    /// </remarks>
    /// <exception cref="UpdateException">Another update holds it.</exception>
    /// <exception cref="FolderNotWritableException">The folder cannot be written, so nothing in it can be replaced.</exception>
    public IDisposable Lock()
    {
        var path = System.IO.Path.Combine(_directory, $"{_name}.update-lock");
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException) when (File.Exists(path))
        {
            throw new UpdateException("Another update is running.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FolderNotWritableException(_directory);
        }
    }

    /// <summary>Puts <paramref name="replacement"/>, a file made by <see cref="NewDownloadPath"/>, in place of the executable.</summary>
    /// <exception cref="Exception">The file system refused; the old version is in place.</exception>
    public void ReplaceWith(string replacement)
    {
        if (OperatingSystem.IsWindows())
            ReplaceByMovingAside(replacement);
        else
            File.Move(replacement, Path, overwrite: true);
    }

    /// <summary>The Windows swap: a running executable cannot be overwritten or deleted there, only renamed.</summary>
    internal void ReplaceByMovingAside(string replacement)
    {
        var aside = Beside("old");
        MoveWithRetries(Path, aside);
        try
        {
            MoveWithRetries(replacement, Path);
        }
        catch
        {
            MoveWithRetries(aside, Path);
            throw;
        }

        TryDelete(aside);
    }

    /// <summary>Deletes a download that was not installed, or leaves it for the next update when the system will not let go of it.</summary>
    public static void DeleteDownload(string path)
    {
        try
        {
            WithRetries(path, () => File.Delete(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Deletes previous versions that nothing runs any more.</summary>
    public void DeleteOldVersions() => DeleteAll("old");

    /// <summary>Deletes downloads that a killed update left behind. Only for the holder of <see cref="Lock"/>.</summary>
    public void DeleteStaleDownloads() => DeleteAll("new");

    /// <summary>The files an update may have left beside the executable, for an uninstall to remove.</summary>
    public IEnumerable<string> Leftovers() => Find("old").Concat(Find("new"));

    private string Beside(string kind) => System.IO.Path.Combine(_directory, $"{_name}.{kind}-{Guid.NewGuid():N}{_extension}");

    private string[] Find(string kind) =>
        Directory.Exists(_directory) ? Directory.GetFiles(_directory, $"{_name}.{kind}-*{_extension}") : [];

    private void DeleteAll(string kind)
    {
        try
        {
            foreach (var file in Find(kind))
                TryDelete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only tidying; a folder that cannot be listed is reported by whatever needs it.
        }
    }

    /// <summary>Deletes a file, or leaves it for a later run when it is in use.</summary>
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void MoveWithRetries(string from, string to) => WithRetries(from, () => File.Move(from, to));

    // Windows refuses to rename or delete an executable for a moment after it ran, and while a virus scanner reads it.
    private static void WithRetries(string path, Action action)
    {
        for (var left = 20; ; left--)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (left > 0 && ex is IOException or UnauthorizedAccessException && File.Exists(path))
            {
                Thread.Sleep(100);
            }
        }
    }
}
