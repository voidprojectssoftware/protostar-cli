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
    public void GivenAReceiverNoVariableNames() => _otlp.Start();

    [When("I time protostar with {string}")]
    public async Task WhenITimeProtostarWith(string argLine)
    {
        var started = Stopwatch.StartNew();
        _result = await CliRunner.RunAsync(SubstituteArgs(argLine));
        _elapsed = started.Elapsed;
        Console.WriteLine($"Exited {_result.ExitCode} after {_elapsed.TotalMilliseconds:0} ms.");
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

    // {otlp} is the receiver; {closed} is a loopback port that nothing listens on.
    private string SubstituteText(string text) => text
        .Replace("{otlp}", _otlp.Url, StringComparison.Ordinal)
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
