using System.Diagnostics;
using Protostar.Cli.Infrastructure;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Replacing a file another handle has open, as Windows refuses until the handle closes (issue #202).</summary>
public sealed class FileRetryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("protostar-fileretry-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // Opened as File.ReadAllText opens a file, and as a scanner or another protostar reading the old file would: without
    // FileShare.Delete, which is what a replace-by-move needs on Windows.
    private static FileStream HoldOpen(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    private (string Source, string Target) Files()
    {
        var target = Path.Combine(_dir, "credentials.json");
        File.WriteAllText(target, "old");
        var source = target + ".tmp";
        File.WriteAllText(source, "new");
        return (source, target);
    }

    [Fact]
    public void A_replace_waits_for_a_reader_of_the_old_file_to_let_go()
    {
        var (source, target) = Files();
        var reader = HoldOpen(target);

        // The failure the issue saw: on Windows a plain move over a file someone is reading is refused.
        if (OperatingSystem.IsWindows())
            Assert.Throws<UnauthorizedAccessException>(() => File.Move(source, target, overwrite: true));

        // The reader lets go once the replace has been refused, not after a delay: a delay raced the retries, and on a
        // loaded runner the release came after the last of them (#282).
        var refusals = 0;
        using (FileRetry.OnRefused(() =>
        {
            refusals++;
            reader.Dispose();
        }))
        {
            try
            {
                FileRetry.Replace(source, target);
            }
            finally
            {
                reader.Dispose();
            }
        }

        Assert.Equal("new", File.ReadAllText(target));
        Assert.False(File.Exists(source));
        // On Windows it was refused while the reader held the file and waited for it; elsewhere nothing refuses.
        Assert.Equal(OperatingSystem.IsWindows() ? 1 : 0, refusals);
    }

    [Fact]
    public void A_replace_still_refused_after_the_retries_is_thrown()
    {
        if (!OperatingSystem.IsWindows())
            return; // Elsewhere an open file never stops a move, so there is no refusal to outlast.

        var (source, target) = Files();
        using (HoldOpen(target))
            Assert.Throws<UnauthorizedAccessException>(() => FileRetry.Replace(source, target));

        Assert.Equal("old", File.ReadAllText(target));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public void A_source_that_is_gone_fails_at_once()
    {
        var clock = Stopwatch.StartNew();

        Assert.Throws<FileNotFoundException>(() => FileRetry.Replace(Path.Combine(_dir, "missing"), Path.Combine(_dir, "target")));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"Took {clock.Elapsed}, so it waited for a file that is not there.");
    }
}
