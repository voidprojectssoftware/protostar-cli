namespace Protostar.Cli.Infrastructure;

/// <summary>File moves and deletes that wait out the short locks Windows takes on a file someone else has open.</summary>
/// <remarks>
/// Windows refuses to replace, rename or delete a file while another handle has it open without sharing delete: a
/// virus scanner or the search indexer reading a file just written, another protostar reading its config, or an
/// executable for a moment after it ran. The refusal comes as <see cref="UnauthorizedAccessException"/> (access
/// denied) or <see cref="IOException"/> (sharing violation) and passes once the other handle closes, so these retry
/// for up to about two seconds before giving up. Elsewhere a move or delete does not fail for an open file, so the
/// retries only cost time when the failure is a real one.
/// </remarks>
internal static class FileRetry
{
    private const int Attempts = 20;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    // Told of each refused attempt, on the caller's flow only; null outside a test.
    private static readonly AsyncLocal<Action?> Refused = new();

    /// <summary>For tests: calls <paramref name="onRefused"/> each time an attempt is refused, before the pause that follows it.</summary>
    /// <remarks>
    /// Lets a test release the handle it holds at the moment the refusal it set up has happened, rather than after a
    /// delay that a loaded machine may stretch past the retries. Applies only to retries on the calling flow, so tests
    /// running in parallel never see each other's callbacks. Dispose the result to stop.
    /// </remarks>
    internal static IDisposable OnRefused(Action onRefused)
    {
        var previous = Refused.Value;
        Refused.Value = onRefused;
        return new Restore(() => Refused.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    /// <summary>Moves <paramref name="source"/> over <paramref name="target"/>, replacing the target if it exists.</summary>
    /// <remarks>The way every temp-file-then-move save puts its file in place, so a reader never sees half a file.</remarks>
    /// <exception cref="IOException">The move still fails after the retries.</exception>
    /// <exception cref="UnauthorizedAccessException">The move is still refused after the retries.</exception>
    public static void Replace(string source, string target) =>
        Run(source, () => File.Move(source, target, overwrite: true));

    /// <summary>Moves <paramref name="source"/> to <paramref name="target"/>, which must not exist.</summary>
    public static void Move(string source, string target) => Run(source, () => File.Move(source, target));

    /// <summary>Runs <paramref name="action"/> on <paramref name="path"/>, again while it fails and the file is still there.</summary>
    /// <remarks>Once <paramref name="path"/> is gone there is nothing left to wait for, and the failure is thrown.</remarks>
    public static void Run(string path, Action action)
    {
        for (var left = Attempts; ; left--)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (left > 1 && ex is IOException or UnauthorizedAccessException && File.Exists(path))
            {
                Refused.Value?.Invoke();
                Thread.Sleep(Pause);
            }
        }
    }
}
