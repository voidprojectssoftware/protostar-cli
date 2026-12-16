using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Protostar.Cli.Acceptance.Support;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

/// <summary>Steps for <c>protostar telemetry</c> (story 11.8): a config folder of the scenario's own, and what the receiver was sent.</summary>
public sealed partial class CliSteps
{
    // A saved endpoint turns telemetry on for every later run that shares the folder, so each scenario has its own.
    [Given("a config folder of this scenario's own")]
    public void GivenAConfigFolderOfItsOwn()
    {
        var dir = Path.Combine(Path.GetTempPath(), "protostar-accept-telemetry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        CliRunner.ConfigDirOverride.Value = dir;
    }

    [Given("its config file holds {string}")]
    public void GivenItsConfigFileHolds(string text) =>
        File.WriteAllText(ConfigFile, SubstituteText(text));

    [Given("an OTLP receiver that no variable names")]
    public void GivenAReceiverNoVariableNames()
    {
        _otlp.Start();
        AllowALongExportDeadline();
    }

    [When("I time protostar with {string}")]
    public async Task WhenITimeProtostarWith(string argLine)
    {
        var started = Stopwatch.StartNew();
        _result = await CliRunner.RunAsync(SubstituteArgs(argLine));
        _elapsed = started.Elapsed;
        Console.WriteLine($"Exited {_result.ExitCode} after {_elapsed.TotalMilliseconds:0} ms: {_result.StandardOutput.Trim()}");
    }

    // A refused connection is reported at once on Linux, held to well under a second here. Windows retries a connection to a closed port before
    // it gives up (about 2 s, longer on a loaded machine), and the command's own trace meets the same wait at exit, so
    // there the refusal comes later and may come after the deadline, which is then rightly reported as timedOut.
    [Then("the test span was refused well within the deadline")]
    public void ThenTheTestSpanWasRefused()
    {
        var record = System.Text.Json.Nodes.JsonNode.Parse(Result.StandardOutput)!;
        var outcome = record["outcome"]!.GetValue<string>();
        var elapsed = record["elapsedMs"]!.GetValue<long>();
        var deadline = record["deadlineMs"]!.GetValue<long>();
        Assert.False(record["accepted"]!.GetValue<bool>());

        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(outcome, new[] { "refused", "timedOut" });
            Assert.InRange(elapsed, 0, deadline + 500);
            Assert.True(_elapsed < TimeSpan.FromSeconds(12), $"It ran for {_elapsed.TotalSeconds:0.0} s.");
            return;
        }

        Assert.Equal("refused", outcome);
        Assert.InRange(elapsed, 0, 1000);
        Assert.True(_elapsed < TimeSpan.FromSeconds(5), $"It ran for {_elapsed.TotalSeconds:0.0} s.");
    }

    // A hook waits at most 300 ms at exit, building the exporter included (ADR 0006), and what is not sent by then is
    // dropped by design. On a Windows runner, start-up alone can use that up (cli#282: nothing arrived in 15 s), so a
    // hook's span is only asserted where the budget can be met. The setting reaching every process is proved on all
    // systems by the command scenario beside this one, which reads it the same way with a 2 s deadline. With cli#302's
    // warmed connection it passed 9 of 11 Windows CI runs, not all: once the receiver got nothing at all, once only the
    // start-up probe, before the loaded runner's hook ended.
    // cli#282: the scenario that proves a command still drops an export at its default deadline. On Linux, where start-up
    // does not eat into what is timed; a loaded Windows runner proves nothing about the deadline either way.
    [Given("a command's 2 s flush deadline can be timed on this machine")]
    public void GivenTheCommandDeadlineCanBeTimed()
    {
        if (OperatingSystem.IsWindows())
            _runtime.TestIgnore("A loaded Windows runner's start-up times nothing about the deadline; Linux proves it (cli#282).");
    }

    [Given("a hook's 300 ms flush deadline can be met on this machine")]
    public void GivenTheHookDeadlineCanBeMet()
    {
        if (OperatingSystem.IsWindows())
            _runtime.TestIgnore("A Windows runner's start-up can use up a hook's 300 ms flush deadline, after which its spans are dropped by design (cli#282).");
    }

    // Windows starts a process more slowly, and its runners are often loaded.
    [Then("it finished within {int} seconds, or {int} on Windows")]
    public void ThenItFinishedWithinOrOnWindows(int seconds, int onWindows)
    {
        var limit = TimeSpan.FromSeconds(OperatingSystem.IsWindows() ? onWindows : seconds);
        Assert.True(_elapsed < limit, $"It ran for {_elapsed.TotalSeconds:0.0} s.");
    }

    [Then("its config file holds {string}")]
    public void ThenItsConfigFileHolds(string text) => Assert.Contains(SubstituteText(text), File.ReadAllText(ConfigFile));

    [Then("its config file does not hold {string}")]
    public void ThenItsConfigFileDoesNotHold(string text) => Assert.DoesNotContain(text, File.ReadAllText(ConfigFile));

    [Then("its config file is still {string}")]
    public void ThenItsConfigFileIsStill(string text) => Assert.Equal(SubstituteText(text), File.ReadAllText(ConfigFile));

    [Then("there is no config file")]
    public void ThenThereIsNoConfigFile() => Assert.False(File.Exists(ConfigFile), "A config file was written.");

    [Then("its config file can be read only by its owner")]
    public void ThenItsConfigFileIsOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
            return; // The per-user profile's ACL keeps others out.
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(ConfigFile));
    }

    [Then("neither standard output nor standard error holds {string}")]
    public void ThenNeitherStreamHolds(string text)
    {
        Assert.DoesNotContain(text, Result.StandardOutput);
        Assert.DoesNotContain(text, Result.StandardError);
    }

    [Then("the receiver was sent the header {string} with {string}")]
    public void ThenTheReceiverWasSentTheHeader(string name, string value) =>
        Assert.Contains(value, _otlp.HeaderValues(name));

    [Then("the receiver was never sent the header {string}")]
    public void ThenTheReceiverWasNeverSentTheHeader(string name) =>
        Assert.Empty(_otlp.HeaderValues(name));

    private static string ConfigFile => Path.Combine(CliRunner.ConfigDirOverride.Value ?? CliRunner.ConfigDir, "config.json");

    // {otlp} is the receiver; {registry} the stub registry; {closed} is a loopback port that nothing listens on.
    private string SubstituteText(string text) => text
        .Replace("{otlp}", _otlp.Url, StringComparison.Ordinal)
        .Replace("{registry}", _registry.Url, StringComparison.Ordinal)
        .Replace("{closed}", ClosedUrl.Value, StringComparison.Ordinal);

    // A port the system gave out and took back at once, so a connection to it is refused.
    private static readonly Lazy<string> ClosedUrl = new(() =>
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return $"http://127.0.0.1:{port}";
    });
}
