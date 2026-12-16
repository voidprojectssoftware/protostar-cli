using Protostar.Cli.Acceptance.Support;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

// Upload limits a registry serves, and a registry waking up (cli#385, registry#254, registry ADR 0015).
public sealed partial class CliSteps
{
    [Given("the registry serves the limits {string}")]
    public void GivenTheRegistryServesTheLimits(string limits) => _registry.ServeLimits(limits);

    [Given("the registry is waking up, and answers its first request after {int} seconds")]
    public void GivenTheRegistryAnswersItsFirstRequestLate(int seconds) => _registry.AnswerFirstAfter(TimeSpan.FromSeconds(seconds));

    [Given("the registry is waking up, and answers its first request with status {int}")]
    public void GivenTheRegistryAnswersItsFirstRequestWith(int status) => _registry.AnswerFirstWith(status);

    // The routes a session backup uses: the machine and transcript registrations, and the appends, each taken as it comes.
    [Given("the registry takes session backups")]
    public void GivenTheRegistryTakesSessionBackups()
    {
        _registry.Answer("PUT /v1/machines/", _ => new StubAnswer(200, "application/json", """{"id":"029f00ae-6573-4b1f-a3e7-2da9dcce17ca"}"""));
        _registry.Answer("PUT /v1/transcripts/", _ => new StubAnswer(200, "application/json", """{"revision":1,"length":0}"""));
        _registry.Answer("POST /v1/transcripts/", _ => new StubAnswer(200, "application/json", """{"revision":1,"length":0}"""));
        _registry.Answer("POST /v1/projects/resolve ", _ => new StubAnswer(200, "application/json", """{"projectId":null,"name":"fixture"}"""));
    }

    // Lines of random base64, which compress little, so a chunk's size as sent is close to its size on disk.
    [Given("a session transcript {string} of {int} KB of random lines in the harness")]
    public void GivenARandomSessionTranscript(string key, int kilobytes)
    {
        var project = Path.Combine(_harness.ConfigDir, "projects", "-fixture-project");
        Directory.CreateDirectory(project);
        _transcript = Path.Combine(project, key + ".jsonl");
        var random = new Random(385);
        using var file = new StreamWriter(_transcript);
        for (var written = 0; written < kilobytes * 1024;)
        {
            var bytes = new byte[600];
            random.NextBytes(bytes);
            var line = $$"""{"type":"user","text":"{{Convert.ToBase64String(bytes)}}"}""";
            file.Write(line + "\n");
            written += line.Length + 1;
        }
    }

    [Then("every {string} request had a body of at most {int} bytes")]
    public void ThenEveryRequestHadABodyOfAtMost(string request, int bytes)
    {
        var bodies = _registry.Requests.Zip(_registry.Bodies).Where(r => r.First.StartsWith(request, StringComparison.Ordinal)).Select(r => r.Second.Length).ToList();
        Assert.NotEmpty(bodies);
        Assert.All(bodies, length => Assert.InRange(length, 1, bytes));
    }

    [Then("the registry was asked for {string} more than {int} times")]
    public void ThenTheRegistryWasAskedForMoreThan(string request, int times) =>
        Assert.True(_registry.Requests.Count(r => r.StartsWith(request, StringComparison.Ordinal)) > times,
            $"The registry was asked for {request} {_registry.Requests.Count(r => r.StartsWith(request, StringComparison.Ordinal))} times.");
}
