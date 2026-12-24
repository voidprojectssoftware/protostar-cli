using Protostar.Cli.Acceptance.Support;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

// A backup over a slow uplink to a registry that adds a wait to every request, or refuses past a number at once (cli#418).
public sealed partial class CliSteps
{
    private const double MB = 1024 * 1024;

    [BeforeScenario("benchmark")]
    public void SkipBenchmarkUnlessAsked()
    {
        // Measures wall-clock throughput, which a busy CI runner cannot promise. Run with PROTOSTAR_BENCHMARK=1.
        if (Environment.GetEnvironmentVariable("PROTOSTAR_BENCHMARK") != "1")
            _runtime.TestIgnore("A benchmark: set PROTOSTAR_BENCHMARK=1 to run it.");
    }

    [Given("the registry takes session backups over a {double} MB\\/s uplink, answering each upload {int} ms after it arrives")]
    public void GivenTheRegistryTakesSessionBackupsOverAnUplink(double megabytesPerSecond, int milliseconds)
    {
        GivenTheRegistryTakesSessionBackups();
        _registry.ShapeUploads(megabytesPerSecond * MB, TimeSpan.FromMilliseconds(milliseconds));
    }

    [Given("the registry runs at most {int} uploads at once and answers 429 past that")]
    public void GivenTheRegistryRunsAtMost(int uploads) => _registry.RunUploadsAtMost(uploads);

    // Lines of JSON made of words, which compress about as a real transcript does, a few times over.
    [Given("{int} session transcripts of {int} KB each in the harness")]
    public void GivenSessionTranscripts(int count, int kilobytes)
    {
        var random = new Random(418);
        var words = Enumerable.Range(0, 4000).Select(_ => new string([.. Enumerable.Range(0, random.Next(2, 11)).Select(_ => (char)('a' + random.Next(26)))])).ToArray();
        var now = DateTime.UtcNow;
        for (var i = 0; i < count; i++)
        {
            var project = Path.Combine(_harness.ConfigDir, "projects", $"-fixture-{i}");
            Directory.CreateDirectory(project);
            var path = Path.Combine(project, $"7d3c9a52-1f4e-4b8a-9c0d-{i:D12}.jsonl");
            using (var file = new StreamWriter(path))
            {
                for (var written = 0; written < kilobytes * 1024;)
                {
                    var text = string.Join(' ', Enumerable.Range(0, 120).Select(_ => words[random.Next(words.Length)]));
                    var line = $$$"""{"type":"assistant","uuid":"{{{Guid.NewGuid()}}}","message":{"text":"{{{text}}}"}}""";
                    file.Write(line + "\n");
                    written += line.Length + 1;
                }
            }

            File.SetLastWriteTimeUtc(path, now.AddMinutes(-i));
        }
    }

    [Then("the registry received more than {int} and at most {int} uploads at once")]
    public void ThenTheRegistryReceivedUploadsAtOnce(int fewest, int most)
    {
        Report();
        Assert.InRange(_registry.PeakUploads, fewest + 1, most);
    }

    [Then("the registry answered 429 to some uploads, and the backup still finished")]
    public void ThenTheRegistryAnswered429()
    {
        Report();
        Assert.True(_registry.RefusedUploads > 0);
        Assert.Equal(0, _result!.ExitCode);
    }

    [Then("the uploads arrived at {int}% or more of the uplink's {double} MB\\/s")]
    public void ThenTheUploadsArrivedAtLeast(int percent, double megabytesPerSecond)
    {
        var rate = Report();
        Assert.True(rate >= megabytesPerSecond * MB * percent / 100, $"{rate / MB:0.00} MB/s");
    }

    // Prints what the registry saw, for the benchmark's report, and returns the rate it received uploads at.
    private double Report()
    {
        var (bytes, took) = _registry.Uploaded;
        var rate = took > TimeSpan.Zero ? bytes / took.TotalSeconds : 0;
        Console.WriteLine(
            $"Uploads: {bytes / MB:0.0} MB as sent in {took.TotalSeconds:0.0} s = {rate / MB:0.00} MB/s; " +
            $"peak {_registry.PeakUploads} at once; {_registry.RefusedUploads} answered 429; exit {_result?.ExitCode}.");
        return rate;
    }
}
