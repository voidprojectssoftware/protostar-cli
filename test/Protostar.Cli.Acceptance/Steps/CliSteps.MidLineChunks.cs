using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

// A line larger than one request, sent to a registry that takes a chunk ending in the middle of a line, and to one that does not
// (registry#343, registry ADR 0024).
public sealed partial class CliSteps
{
    private const string ShortLineBefore = """{"type":"user","text":"before the long line"}""";

    [Given("the registry keeps session backups")]
    public void GivenTheRegistryKeepsSessionBackups()
    {
        GivenTheRegistryTakesSessionBackups();
        _registry.KeepTranscripts();
    }

    [Given("the registry keeps session backups, but loses its answer to upload {int}")]
    public void GivenTheRegistryLosesAnAnswer(int upload)
    {
        GivenTheRegistryTakesSessionBackups();
        _registry.KeepTranscripts(keepButFail: upload);
    }

    // A short line, one line of random base64 (about 75% of its size as zstd, as an image in a tool result), and a short line.
    [Given("a session transcript {string} with a line of {int} bytes of random base64 in the harness")]
    public void GivenATranscriptWithALongLine(string key, int bytes)
    {
        var project = Path.Combine(_harness.ConfigDir, "projects", "-fixture-project");
        Directory.CreateDirectory(project);
        _transcript = Path.Combine(project, key + ".jsonl");
        var random = new byte[bytes * 3 / 4];
        new Random(343).NextBytes(random);
        using var file = new StreamWriter(_transcript);
        file.Write(ShortLineBefore + "\n");
        file.Write("""{"type":"user","text":""" + "\"" + Convert.ToBase64String(random)[..(bytes - 26)] + "\"}\n");
        file.Write("""{"type":"assistant","text":"after the long line"}""" + "\n");
    }

    [Then("the registry holds the transcript byte for byte")]
    public void ThenTheRegistryHoldsTheTranscript()
    {
        var file = File.ReadAllBytes(_transcript!);
        var stored = _registry.Stored(Path.GetFileNameWithoutExtension(_transcript!));
        Assert.Equal(file.Length, stored.Length);
        Assert.True(file.AsSpan().SequenceEqual(stored), "The bytes the registry holds differ from the file.");
    }

    [Then("the registry holds the transcript only up to its long line")]
    public void ThenTheRegistryHoldsUpToTheLongLine() =>
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(ShortLineBefore + "\n"), _registry.Stored(Path.GetFileNameWithoutExtension(_transcript!)));

    [Then("more than {int} uploads ended in the middle of a line")]
    public void ThenUploadsEndedMidLine(int fewest) =>
        Assert.True(_registry.Appends.Count(a => a.EndsMidLine && a.Status == 200) > fewest,
            $"{_registry.Appends.Count(a => a.EndsMidLine && a.Status == 200)} uploads ended mid-line.");

    [Then("no upload ended in the middle of a line")]
    public void ThenNoUploadEndedMidLine() => Assert.DoesNotContain(_registry.Appends, a => a.EndsMidLine);

    // The registry kept the upload whose answer was lost, so it holds more than the ledger says. The next push learns its length (from
    // the registration, or a 409) and carries on from there, in the middle of the long line, sending nothing twice.
    [Then("the next push carried on from the registry's length in the middle of the line, sending nothing twice")]
    public void ThenThePushResumedFromTheRegistrysLength()
    {
        var appends = _registry.Appends;
        var lost = Assert.Single(appends, a => a.Status == 500);
        Assert.True(lost.EndsMidLine, "The upload whose answer was lost ended at a line's end.");
        var resumed = appends.Skip(appends.ToList().IndexOf(lost) + 1).First(a => a.Status == 200);
        Assert.Equal(lost.Offset + lost.Length, resumed.Offset);
        var kept = appends.Where(a => a.Status is 200 or 500).ToList();
        Assert.Equal(kept.Select(a => a.Offset), kept.Select(a => a.Offset).Distinct());
    }
}
