using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CliWrap.Buffered;
using Protostar.Cli.Acceptance.Support;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

/// <summary>
/// Step definitions that drive the real protostar binary as a user would and assert on its
/// stdout/stderr, exit code, and filesystem side effects. One <see cref="Sandbox"/> and one
/// <see cref="HarnessSandbox"/> per scenario.
/// </summary>
[Binding]
public sealed partial class CliSteps : IDisposable
{
    private readonly HarnessSandbox _harness;
    private readonly StubRegistry _registry;
    private readonly OtlpReceiver _otlp;
    private readonly Reqnroll.UnitTestProvider.IUnitTestRuntimeProvider _runtime;
    private Sandbox? _sandbox;
    private BufferedCommandResult? _result;
    private TimeSpan _elapsed;

    // Reqnroll resolves one HarnessSandbox, one StubRegistry and one OtlpReceiver per scenario and injects them here.
    public CliSteps(HarnessSandbox harness, StubRegistry registry, OtlpReceiver otlp, Reqnroll.UnitTestProvider.IUnitTestRuntimeProvider runtime)
    {
        _harness = harness;
        _registry = registry;
        _otlp = otlp;
        _runtime = runtime;
    }

    private Sandbox Sandbox => _sandbox ??= new Sandbox();

    private BufferedCommandResult Result =>
        _result ?? throw new InvalidOperationException("No protostar invocation has run in this scenario yet.");

    // Assertions read plain text, with stderr merged in case a command writes there. Spectre usually
    // drops colour when stdout is redirected, but it detects CI (GITHUB_ACTIONS and others) and emits
    // ANSI anyway, so a phrase that spans two styles ("[bold]Sign-in[/]: [red]failed[/]") only matches
    // once the escape sequences are stripped. Stripping here keeps every scenario independent of the
    // machine's environment.
    private string Output => AnsiEscape().Replace(Result.StandardOutput + Result.StandardError, string.Empty);

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex AnsiEscape();

    [Given("a clean install sandbox")]
    public void GivenACleanInstallSandbox() => _ = Sandbox;

    [Given("PROTOSTAR_TOKEN is {string}")]
    public void GivenTheAccessToken(string value) => CliRunner.AccessToken.Value = value;

    [Given("PROTOSTAR_CONFIG_DIR is {string}")]
    public void GivenTheConfigDir(string value) => CliRunner.ConfigDirOverride.Value = value;

    [Given("NO_COLOR is set")]
    public void GivenNoColor() => CliRunner.NoColor.Value = true;

    // CI or PROTOSTAR_NO_INPUT, which every run otherwise has unset (cli#337).
    [Given(@"^(CI|PROTOSTAR_NO_INPUT) is ""(.*)""$")]
    public void GivenANoInputVariable(string name, string value) =>
        CliRunner.NoInput.Value = new Dictionary<string, string>(CliRunner.NoInput.Value ?? new Dictionary<string, string>()) { [name] = value };

    [When("I run protostar with {string} on a terminal")]
    public Task WhenIRunOnATerminal(string argLine) => WhenIRunOnATerminalTyping(argLine, "");

    // A pseudo-terminal, as `docker -t` gives a container: standard input and output are a terminal, held open (cli#337).
    [When("I run protostar with {string} on a terminal, typing {string}")]
    public async Task WhenIRunOnATerminalTyping(string argLine, string typed)
    {
        if (!OperatingSystem.IsLinux())
            _runtime.TestIgnore("A pseudo-terminal comes from util-linux's script, which only Linux has.");
        (_result, _elapsed) = await CliRunner.RunOnTerminalAsync(SubstituteArgs(argLine), typed.Replace("\\r", "\r", StringComparison.Ordinal), TimeSpan.FromSeconds(60));
        Console.WriteLine($"Exited {_result.ExitCode} after {_elapsed.TotalSeconds:0.0} s:\n{_result.StandardOutput}{_result.StandardError}");
    }

    [When("I run protostar with no arguments")]
    public async Task WhenIRunWithNoArguments() =>
        _result = await CliRunner.RunAsync([]);

    [When("I run protostar with {string}")]
    public async Task WhenIRunWith(string argLine) =>
        _result = await CliRunner.RunAsync(SubstituteArgs(argLine));

    // The command line the last run printed after "Run:", run as printed: its words split on spaces, so it must need no quoting.
    [When("I run the line it suggests, with {string} on standard input")]
    public async Task WhenIRunTheSuggestedLine(string stdin)
    {
        var line = WhitespaceRun().Replace(Output, " ").Split("Run: protostar ", 2)[1].Trim();
        _result = await CliRunner.RunAsync(line.Split(' '), stdin);
    }

    [When("I run the installed protostar with {string}")]
    public async Task WhenIRunTheInstalledProtostarWith(string argLine) =>
        _result = await CliRunner.RunBinaryAsync(Sandbox.InstalledBinary, SubstituteArgs(argLine));

    // Split on spaces, then substitute placeholders as whole tokens so a sandbox path containing
    // spaces still arrives as a single argument.
    private List<string> SubstituteArgs(string argLine) =>
        argLine
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(token => token switch
            {
                "{installDir}" => Sandbox.InstallDir,
                "{harnessHome}" => _harness.ConfigDir,
                "{protostar}" => CliRunner.BinaryPath,
                "{registry}" => _registry.Url,
                "{transcript}" => _transcript ?? throw new InvalidOperationException("Write a session transcript in the harness first."),
                "{otlp}" or "{closed}" => SubstituteText(token),
                _ => token,
            })
            .ToList();

    [Given(@"a fake (\S+) harness")]
    public void GivenAFakeHarness(string harness)
    {
        // The HarnessSandbox ctor already created an empty config dir; the id is captured for the
        // Scenario Outline (one row per harness) and reserved for future per-harness layouts.
        _ = harness;
    }

    [Given(@"a fake (\S+) harness with settings:")]
    public void GivenAFakeHarnessWithSettings(string harness, string settings) =>
        _harness.WriteSettings(settings);

    [Given("a global skill named {string} in the harness")]
    public void GivenAGlobalSkillInTheHarness(string name)
    {
        var dir = Path.Combine(_harness.ConfigDir, "skills", name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), $"---\nname: {name}\ndescription: test skill\n---\nBody.\n");
    }

    // The skill "a global skill named ... in the harness" wrote, untouched.
    [Then("the global skill {string} in the harness is as it was written")]
    public void ThenTheGlobalSkillIsAsWritten(string name) =>
        Assert.Equal($"---\nname: {name}\ndescription: test skill\n---\nBody.\n", File.ReadAllText(Path.Combine(_harness.ConfigDir, "skills", name, "SKILL.md")));

    [Given("an agent named {string} in the harness")]
    public void GivenAnAgentInTheHarness(string name)
    {
        Directory.CreateDirectory(Path.Combine(_harness.ConfigDir, "agents"));
        File.WriteAllText(Path.Combine(_harness.ConfigDir, "agents", $"{name}.md"), $"---\nname: {name}\ndescription: test agent\n---\nBody.\n");
    }

    [Given("an agent file {string} with no name in the harness")]
    public void GivenAnAgentFileWithNoName(string file)
    {
        Directory.CreateDirectory(Path.Combine(_harness.ConfigDir, "agents"));
        File.WriteAllText(Path.Combine(_harness.ConfigDir, "agents", file), "---\ndescription: test agent\n---\nBody.\n");
    }

    // Features run in parallel and all add to the one credentials file: unlocked, one scenario's write drops another's session.
    internal static readonly Lock Credentials = new();

    // Shared by every scenario through the one config dir, so each scenario that stores a session uses its own registry.
    [Given(@"a stored session for ""(\S+)"" whose access token is (current|expired)")]
    public void GivenAStoredSession(string registry, string state)
    {
        using var held = Credentials.EnterScope();
        // In the scenario's own config folder when it has one, so a sign-out there touches no other scenario's sessions.
        var path = Path.Combine(CliRunner.ConfigDirOverride.Value ?? CliRunner.ConfigDir, "credentials.json");
        var file = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : new JsonObject();
        var registries = file["Registries"] as JsonObject ?? (JsonObject)(file["Registries"] = new JsonObject());
        registries[registry] = new JsonObject
        {
            ["Registry"] = registry,
            ["AccessToken"] = "access",
            ["RefreshToken"] = "refresh",
            ["ExpiresAtUtc"] = DateTimeOffset.UtcNow.AddHours(state == "expired" ? -1 : 1).ToString("O"),
            ["Login"] = "octocat",
        };
        // Moved into place whole, so a protostar another scenario is running never reads a half-written file. On Windows
        // the move is refused while that protostar has the file open, so it is retried as the CLI's own saves are.
        File.WriteAllText(path + ".new", file.ToJsonString());
        FileRetry.Replace(path + ".new", path);
    }

    // A registry whose /v1/meta lists only the given capabilities (comma-separated), with a current session stored for it.
    [Given("I am signed in to a registry whose capabilities are {string}")]
    public void GivenARegistryWithCapabilities(string capabilities)
    {
        var listed = new JsonArray([.. capabilities.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(c => (JsonNode)JsonValue.Create(c.Trim()))]);
        _registry.Start(new JsonObject { ["service"] = "protostar-registry", ["apiMajors"] = new JsonArray(1), ["capabilities"] = listed }.ToJsonString());
        GivenAStoredSession(_registry.Url, "current");
    }

    // A registry that answers /v1/access-tokens/current with 401 for every token, as for one revoked, expired or unknown.
    [Given("a registry that refuses every access token")]
    public void GivenARegistryThatRefusesEveryAccessToken()
    {
        _registry.Answer("GET /v1/access-tokens/current ", _ => new StubAnswer(401, "application/problem+json", """{"title":"The access token is not valid."}"""));
        _registry.Start("""{"service":"protostar-registry","apiMajors":[1],"capabilities":["access-tokens","search","skills","sessions"]}""");
    }

    // A registry that takes any access token as a read-only one.
    [Given("a registry that takes the access token as read-only")]
    public void GivenARegistryThatTakesTheTokenAsReadOnly()
    {
        _registry.Answer("GET /v1/access-tokens/current ", _ => new StubAnswer(200, "application/json",
            """{"accessToken":{"id":"7f1c2d9e-0000-4000-8000-000000000001","name":"ci","readOnly":true,"machineId":"7f1c2d9e-0000-4000-8000-000000000002","expiresAt":"2099-01-01T00:00:00+00:00"},"login":"dev"}"""));
        _registry.Start("""{"service":"protostar-registry","apiMajors":[1],"capabilities":["access-tokens","search","skills","sessions"]}""");
    }

    // A registry from before the capability list (registry#15): its /v1/meta has no capabilities at all.
    [Given("I am signed in to a registry that lists no capabilities")]
    public void GivenARegistryWithoutCapabilities()
    {
        _registry.StartAsIs(new JsonObject { ["service"] = "protostar-registry", ["apiMajors"] = new JsonArray(1) }.ToJsonString());
        GivenAStoredSession(_registry.Url, "current");
    }

    // A registry that reports the given version and lists every capability a 0.14.0 registry lists (cli#372).
    [Given("I am signed in to a registry that reports version {string} and lists every 0.14.0 capability")]
    public void GivenARegistryAtVersion(string version) => GivenARegistryAtVersionWithout(version, "");

    // The same, without the capabilities named (comma-separated): a dev build from before one of them, say.
    [Given("I am signed in to a registry that reports version {string} and lists every 0.14.0 capability but {string}")]
    public void GivenARegistryAtVersionWithout(string version, string without)
    {
        var left = without.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var listed = new JsonArray([.. MinimumRegistry.Capabilities.Where(c => !left.Contains(c)).Select(c => (JsonNode)JsonValue.Create(c))]);
        _registry.StartAsIs(new JsonObject
        {
            ["service"] = "protostar-registry", ["version"] = version, ["apiMajors"] = new JsonArray(1), ["capabilities"] = listed,
        }.ToJsonString());
        GivenAStoredSession(_registry.Url, "current");
    }

    // A registry on another API major (cli#394): a release new enough, listing every 0.14.0 capability, that speaks only that major.
    [Given("I am signed in to a registry that speaks only API v{int}")]
    public void GivenARegistryOnApiMajor(int major)
    {
        var listed = new JsonArray([.. MinimumRegistry.Capabilities.Select(c => (JsonNode)JsonValue.Create(c))]);
        _registry.StartAsIs(new JsonObject
        {
            ["service"] = "protostar-registry", ["version"] = "0.20.0", ["apiMajors"] = new JsonArray(major), ["capabilities"] = listed,
        }.ToJsonString());
        GivenAStoredSession(_registry.Url, "current");
    }

    // A registry whose /v1/meta lists the given capabilities and these limits, as one that lists meta-limits sends them.
    [Given("I am signed in to a registry whose capabilities are {string} and whose limits are {string}")]
    public void GivenARegistryWithCapabilitiesAndLimits(string capabilities, string limits)
    {
        var listed = new JsonArray([.. capabilities.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(c => (JsonNode)JsonValue.Create(c.Trim()))]);
        _registry.Start(new JsonObject
        {
            ["service"] = "protostar-registry", ["apiMajors"] = new JsonArray(1), ["capabilities"] = listed, ["limits"] = JsonNode.Parse(limits),
        }.ToJsonString());
        GivenAStoredSession(_registry.Url, "current");
    }

    // A canned 200 for requests whose line starts with the given text, for routes a scenario needs past /v1/meta.
    [Given("the registry answers {string} with {string}")]
    public void GivenTheRegistryAnswers(string request, string body) => _registry.Answer(request, _ => new StubAnswer(200, "application/json", body));

    // A canned answer, status and JSON body, for requests whose line starts with the given text.
    [Given("the registry answers {string} with status {int} and {string}")]
    public void GivenTheRegistryAnswersWithStatus(string request, int status, string body) =>
        _registry.Answer(request, _ => new StubAnswer(status, status < 400 ? "application/json" : "application/problem+json", body));

    // The same, with the JSON as a doc string, for a body too long for one line.
    [Given("the registry answers {string} with:")]
    public void GivenTheRegistryAnswersWithDocString(string request, string json) => GivenTheRegistryAnswers(request, json);

    [Then("the registry was asked only for its capabilities")]
    public void ThenTheRegistryWasAskedOnlyForMeta() =>
        Assert.All(_registry.Requests, r => Assert.StartsWith("GET /v1/meta ", r, StringComparison.Ordinal));

    // A request line of the stub registry's, by its start: "GET /v1/skills/lookup?name=notes".
    [Then("the registry was asked for {string}")]
    public void ThenTheRegistryWasAskedFor(string request) =>
        Assert.Contains(_registry.Requests, r => r.StartsWith(request, StringComparison.Ordinal));

    [Then("the registry was asked for {string} {int} time(s)")]
    public void ThenTheRegistryWasAskedForTimes(string request, int times) =>
        Assert.Equal(times, _registry.Requests.Count(r => r.StartsWith(request, StringComparison.Ordinal)));

    // The body of the first request whose line starts with the given text, to show what was and was not sent.
    [Then("the registry's {string} request contains {string}")]
    public void ThenTheRegistrysRequestContains(string request, string text) =>
        Assert.Contains(text, BodyOf(request), StringComparison.Ordinal);

    [Then("the registry's {string} request does not contain {string}")]
    public void ThenTheRegistrysRequestDoesNotContain(string request, string text) =>
        Assert.DoesNotContain(text, BodyOf(request), StringComparison.Ordinal);

    private string BodyOf(string request)
    {
        var requests = _registry.Requests;
        var bodies = _registry.Bodies;
        var at = requests.ToList().FindIndex(r => r.StartsWith(request, StringComparison.Ordinal));
        Assert.True(at >= 0, $"The registry was not asked for {request}.");
        return bodies[at];
    }

    // cli#372: nothing was written, so no request but reads reached the registry.
    [Then("the registry received no write")]
    public void ThenTheRegistryReceivedNoWrite() =>
        Assert.DoesNotContain(_registry.Requests, r => r.StartsWith("POST ", StringComparison.Ordinal) || r.StartsWith("PUT ", StringComparison.Ordinal) ||
                                                       r.StartsWith("PATCH ", StringComparison.Ordinal) || r.StartsWith("DELETE ", StringComparison.Ordinal));

    [Then("the registry was not asked for {string}")]
    public void ThenTheRegistryWasNotAskedFor(string request) =>
        Assert.DoesNotContain(_registry.Requests, r => r.StartsWith(request, StringComparison.Ordinal));

    [Given("a session transcript {string} in the harness")]
    public void GivenASessionTranscriptInTheHarness(string key)
    {
        var project = Path.Combine(_harness.ConfigDir, "projects", "-fixture-project");
        Directory.CreateDirectory(project);
        _transcript = Path.Combine(project, key + ".jsonl");
        File.WriteAllText(_transcript, "{\"type\":\"user\"}\n{\"type\":\"assistant\"}\n");
    }

    // The last transcript written in the harness, for {transcript} in a command line.
    private string? _transcript;

    [Given("a memory file {string} in the harness that no transcript accounts for")]
    public void GivenAnUnmatchedMemoryFile(string file)
    {
        var memory = Path.Combine(_harness.ConfigDir, "projects", "-fixture-project", "memory");
        Directory.CreateDirectory(memory);
        File.WriteAllText(Path.Combine(memory, file), "A note.\n");
    }

    // A folder nobody can place goes to a stand-in named after it (cli#219), so it is listed as this machine's file, not skipped.
    [Then("standard output is a JSON array listing {string} under its memory folder's name")]
    public void ThenStandardOutputListsTheFileUnderItsFolder(string path) =>
        AssertFileUnderItsFolder(JsonNode.Parse(Result.StandardOutput)!.AsArray(), path);

    [Then("standard output is the JSON error {string} with {string} in local under its memory folder's name")]
    public void ThenTheErrorListsTheFileUnderItsFolder(string code, string path) =>
        AssertFileUnderItsFolder(FailedList(code), path);

    private static void AssertFileUnderItsFolder(JsonArray records, string path)
    {
        var record = Assert.Single(records)!;
        Assert.Equal(("file", "-fixture-project", path), (record["type"]!.GetValue<string>(), record["project"]!.GetValue<string>(), record["path"]!.GetValue<string>()));
        Assert.Equal("new", Assert.Single(record["copies"]!.AsArray())!["state"]!.GetValue<string>());
    }

    // The --json contract (docs/reference/json-output.md): data alone on stdout, at most one error object on stderr.
    [Then("standard output is a JSON array whose records have keys {string}")]
    public void ThenStandardOutputIsAJsonArrayWithKeys(string keys)
    {
        var records = JsonNode.Parse(Result.StandardOutput)!.AsArray();
        Assert.Equal(keys.Split(',', StringSplitOptions.RemoveEmptyEntries), records.Select(r => r!["key"]!.GetValue<string>()));
        Assert.False(Result.StandardOutput.Contains('\u001b'), "Standard output holds terminal escape codes.");
    }

    [Then("standard output is a JSON array whose records have names {string}")]
    public void ThenStandardOutputIsAJsonArrayWithNames(string names)
    {
        var records = JsonNode.Parse(Result.StandardOutput)!.AsArray();
        Assert.Equal(names.Split(',', StringSplitOptions.RemoveEmptyEntries), records.Select(r => r!["name"]!.GetValue<string>()));
        Assert.False(Result.StandardOutput.Contains('\u001b'), "Standard output holds terminal escape codes.");
    }

    // Raw standard output, not Output: the escape codes are what is checked.
    [Then("standard output holds no escape codes")]
    public void ThenStandardOutputHoldsNoEscapeCodes() =>
        Assert.False(Result.StandardOutput.Contains('\u001b'), "Standard output holds terminal escape codes.");

    // A config folder of the scenario's own whose apply ledger says a pull of SOURCE into the fake harness held these back.
    [Given("a pull from {string} into the harness held back:")]
    public void GivenAPullHeldBack(string source, string heldBack)
    {
        var dir = Path.Combine(Path.GetTempPath(), "protostar-accept-ledger-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var record = new JsonObject
        {
            ["name"] = source,
            ["version"] = 1,
            ["appliedAt"] = "2026-12-14T00:00:00+00:00",
            ["entries"] = new JsonObject(),
            ["heldBack"] = JsonNode.Parse(heldBack),
        };
        var key = $"https://registry.test|{Path.TrimEndingDirectorySeparator(Path.GetFullPath(_harness.ConfigDir))}|machine:{source}";
        File.WriteAllText(Path.Combine(dir, "config-ledger.json"), new JsonObject { [key] = record }.ToJsonString());
        CliRunner.ConfigDirOverride.Value = dir;
    }

    // A config folder of the scenario's own, holding the record WhatsNewNotice keeps (ADR 0005).
    [Given("this machine last ran protostar {string}")]
    public void GivenThisMachineLastRan(string version)
    {
        var dir = Path.Combine(Path.GetTempPath(), "protostar-accept-seen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "version-seen.json"), new JsonObject { ["version"] = version }.ToJsonString());
        CliRunner.ConfigDirOverride.Value = dir;
    }

    [Then("this machine still last ran protostar {string}")]
    public void ThenThisMachineStillLastRan(string version)
    {
        var record = JsonNode.Parse(File.ReadAllText(Path.Combine(CliRunner.ConfigDirOverride.Value!, "version-seen.json")))!;
        Assert.Equal(version, record["version"]!.GetValue<string>());
    }

    // Every release adds one at the top, so a scenario names only the oldest ones, which stay the same for good.
    [Then("standard output is the release notes JSON since {string}, ending with releases {string}")]
    public void ThenStandardOutputIsReleaseNotes(string since, string oldest)
    {
        var notes = JsonNode.Parse(Result.StandardOutput)!;
        Assert.Equal(since, notes["since"]!.GetValue<string>());
        var expected = oldest.Split(',');
        var versions = notes["releases"]!.AsArray().Select(r => r!["version"]!.GetValue<string>()).ToList();
        Assert.Equal(expected, versions.TakeLast(expected.Length));
        Assert.All(notes["releases"]!.AsArray(), r => Assert.NotEmpty(r!["changes"]!.AsArray()));
        Assert.StartsWith("https://github.com/", notes["changelog"]!.GetValue<string>());
        Assert.False(Result.StandardOutput.Contains('\u001b'), "Standard output holds terminal escape codes.");
    }

    [Then("standard output is empty")]
    public void ThenStandardOutputIsEmpty() =>
        Assert.Equal(string.Empty, Result.StandardOutput.Trim());

    [Then(@"^standard output is the JSON object (\{.*\})$")]
    public void ThenStandardOutputIsTheJsonObject(string expected)
    {
        var actual = JsonNode.Parse(Result.StandardOutput);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), $"Standard output was {Result.StandardOutput}");
    }

    // A dotted path into the object, such as "signIn.state"; the value is compared as text.
    [Then("standard output is a JSON object whose {string} is {string}")]
    public void ThenStandardOutputIsAJsonObjectWhose(string path, string expected)
    {
        var node = JsonNode.Parse(Result.StandardOutput);
        // A number names an array's item: "harnesses.0.change".
        foreach (var name in path.Split('.'))
            node = node is JsonArray array && int.TryParse(name, out var index) ? (index < array.Count ? array[index] : null) : node?[name];
        Assert.True(node is not null, $"Standard output has no {path}: {Result.StandardOutput}");
        Assert.Equal(SubstituteText(expected), node is JsonValue value && value.TryGetValue<string>(out var text) ? text : node.ToJsonString());
    }

    // The "step" of each record in the object's "steps", joined with ", ".
    [Then("standard output is a JSON object whose steps are {string}")]
    public void ThenTheJsonStepsAre(string expected)
    {
        var steps = JsonNode.Parse(Result.StandardOutput)!["steps"]!.AsArray();
        Assert.Equal(expected, string.Join(", ", steps.Select(s => s!["step"]!.GetValue<string>())));
    }

    [Then("standard output is a JSON object whose every step has {string} and {string}")]
    public void ThenEveryJsonStepHas(string first, string second)
    {
        var steps = JsonNode.Parse(Result.StandardOutput)!["steps"]!.AsArray();
        Assert.All(steps, s => Assert.True(s![first] is not null && s[second] is not null, $"A step lacks {first} or {second}: {s.ToJsonString()}"));
    }

    // changelog calls a build with a prerelease part "an edge build" (ReleaseVersion.Channel); update must say the same (cli#308).
    [Then("standard output is a JSON object whose \"channel\" is the channel changelog names for this build")]
    public void ThenTheChannelIsThisBuilds()
    {
        var expected = Protostar.Cli.Update.ReleaseVersion.Parse(Protostar.Cli.CliInfo.Version)?.Channel == Protostar.Cli.Update.ReleaseChannel.Edge ? "edge" : "stable";
        Assert.Equal(expected, JsonNode.Parse(Result.StandardOutput)!["channel"]!.GetValue<string>());
    }

    // The one-liner a person on this system pastes: install.ps1 takes -Version, install.sh takes --version.
    [Then("the output offers this system's install script for version {string}")]
    public void ThenTheOutputOffersTheInstallScriptFor(string version) =>
        Assert.Contains(
            OperatingSystem.IsWindows()
                ? $"& ([scriptblock]::Create((irm https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts/install.ps1))) -Version {version}"
                : $"curl -fsSL https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts/install.sh | sh -s -- --version {version}",
            string.Join(' ', Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim())));

    [Then("standard output is the JSON error {string} with local names {string}")]
    public void ThenStandardOutputIsTheErrorWithLocal(string code, string names) =>
        Assert.Equal(names.Split(',', StringSplitOptions.RemoveEmptyEntries), FailedList(code).Select(r => r!["name"]!.GetValue<string>()));

    [Then("standard output is the JSON error {string} with local keys {string}")]
    public void ThenStandardOutputIsTheErrorWithLocalKeys(string code, string keys) =>
        Assert.Equal(keys.Split(',', StringSplitOptions.RemoveEmptyEntries), FailedList(code).Select(r => r!["key"]!.GetValue<string>()));

    // A list the registry could not complete (cli#308): the error object on standard output, with this machine's records as local.
    private JsonArray FailedList(string code)
    {
        var failed = JsonNode.Parse(Result.StandardOutput)!.AsObject();
        Assert.Equal(code, failed["error"]!["code"]!.GetValue<string>());
        Assert.False(Result.StandardOutput.Contains('\u001b'), "Standard output holds terminal escape codes.");
        return failed["local"]!.AsArray();
    }

    [Then("standard output does not contain {string}")]
    public void ThenStandardOutputDoesNotContain(string text) =>
        Assert.DoesNotContain(text, Result.StandardOutput);

    // cli#326: under --json every outcome is one JSON value on standard output; for a failure, the error object.
    [Then("standard output is the JSON error {string}")]
    public void ThenStandardOutputIsTheJsonError(string code)
    {
        var lines = Result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(lines.Length == 1, $"Standard output is not one line: {Result.StandardOutput}");
        var error = JsonNode.Parse(lines[0])!["error"]!;
        Assert.Equal(code, error["code"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(error["message"]!.GetValue<string>()));
    }

    // cli#337: under --json the error object is on standard output only, so a script that merges the two reads it once.
    [Then("standard error is empty")]
    public void ThenStandardErrorIsEmpty() =>
        Assert.True(Result.StandardError.Length == 0, $"Standard error is not empty: {Result.StandardError}");

    [Then("standard error contains {string}")]
    public void ThenStandardErrorContains(string expected) =>
        Assert.True(Result.StandardError.Contains(expected, StringComparison.Ordinal), $"Standard error does not contain '{expected}': {Result.StandardError}");

    [Then("standard output contains {string}")]
    public void ThenStandardOutputContains(string expected) =>
        Assert.True(Result.StandardOutput.Contains(expected, StringComparison.Ordinal), $"Standard output does not contain '{expected}': {Result.StandardOutput}");

    [Then("the harness settings contain {string}")]
    public void ThenTheHarnessSettingsContain(string text) =>
        Assert.Contains(text, _harness.ReadSettings());

    [Then("the harness settings do not contain {string}")]
    public void ThenTheHarnessSettingsDoNotContain(string text) =>
        Assert.DoesNotContain(text, _harness.ReadSettings());

    [Then("the harness has no settings file")]
    public void ThenTheHarnessHasNoSettingsFile() =>
        Assert.False(File.Exists(_harness.SettingsPath),
            $"Did not expect a settings file at '{_harness.SettingsPath}'.");

    [Then("the harness has {int} protostar PostToolUse hooks")]
    public void ThenTheHarnessHasNManagedHooks(int expected)
    {
        var groups = JsonNode.Parse(_harness.ReadSettings())?["hooks"]?["PostToolUse"]?.AsArray();
        var count = groups?.Count(g =>
            g?["hooks"]?.AsArray()?.Any(h =>
                (h?["command"]?.GetValue<string>() ?? string.Empty).Contains("capture --hook")) == true) ?? 0;
        Assert.Equal(expected, count);
    }

    // Every protostar-managed hook command in the harness settings, as event name and the exact command line.
    private List<(string Event, string Command)> InstalledHookCommands() =>
        (JsonNode.Parse(_harness.ReadSettings())?["hooks"]?.AsObject() ?? [])
            .SelectMany(entry => (entry.Value?.AsArray() ?? [])
                .SelectMany(group => group?["hooks"]?.AsArray() ?? [])
                .Select(hook => hook?["command"]?.GetValue<string>() ?? string.Empty)
                .Where(command => command.Contains("capture --hook"))
                .Select(command => (entry.Key, command)))
            .ToList();

    [Then("every installed hook command runs through the shell and names its own event")]
    public async Task ThenEveryInstalledHookCommandNamesItsEvent()
    {
        var hooks = InstalledHookCommands();
        Assert.Equal(["PostToolUse", "SessionEnd", "SessionStart", "Stop"], hooks.Select(h => h.Event).Order());

        foreach (var (hookEvent, command) in hooks)
        {
            var result = await CliRunner.RunShellAsync(command, "{}", _harness.ConfigDir);
            var output = AnsiEscape().Replace(result.StandardOutput + result.StandardError, string.Empty);
            Assert.True(result.ExitCode == 0, $"`{command}` exited {result.ExitCode}: {output}");
            // "unknown" would mean --hook was dropped; the event name proves it reached the capture command.
            Assert.Contains($"protostar capture ({hookEvent})", output);
        }
    }

    [When("I run protostar with {string} and a standard input that never closes")]
    public async Task WhenIRunWithOpenStdin(string argLine)
    {
        (_result, _elapsed) = await CliRunner.RunWithOpenStdinAsync(SubstituteArgs(argLine), TimeSpan.FromSeconds(60));
        Console.WriteLine($"Exited {_result.ExitCode} after {_elapsed.TotalSeconds:0.0} s.");
    }

    [Then("it ran for at least {int} seconds")]
    public void ThenItRanForAtLeast(int seconds) =>
        Assert.True(_elapsed >= TimeSpan.FromSeconds(seconds), $"It ran for only {_elapsed.TotalSeconds:0.0} s.");

    [Then("it finished within {int} seconds")]
    public void ThenItFinishedWithin(int seconds) =>
        Assert.True(_elapsed < TimeSpan.FromSeconds(seconds), $"It ran for {_elapsed.TotalSeconds:0.0} s.");

    [Then("the exit code is {int}")]
    public void ThenTheExitCodeIs(int expected) =>
        Assert.Equal(expected, Result.ExitCode);

    [Then("the exit code is not {int}")]
    public void ThenTheExitCodeIsNot(int unexpected) =>
        Assert.NotEqual(unexpected, Result.ExitCode);

    [When("I run protostar with {string} and {string} on standard input")]
    public async Task WhenIRunWithStandardInput(string argLine, string stdin) =>
        _result = await CliRunner.RunAsync(SubstituteArgs(argLine), stdin);

    // The credentials file is shared by every scenario, so a scenario can only say what it did not store.
    [Then("no stored session holds {string}")]
    public void ThenNoStoredSessionHolds(string text)
    {
        var path = Path.Combine(CliRunner.ConfigDir, "credentials.json");
        using var held = Credentials.EnterScope();
        Assert.DoesNotContain(text, File.Exists(path) ? File.ReadAllText(path) : "");
    }

    [Then("the output contains {string}")]
    public void ThenTheOutputContains(string text) =>
        Assert.Contains(text, Output);

    [Then("the output does not contain {string}")]
    public void ThenTheOutputDoesNotContain(string text) =>
        Assert.DoesNotContain(text, Output);

    // Spectre wraps an error at the console width (80 columns when redirected), so a long suggested command line
    // arrives across several lines; joining them lets a scenario assert on the line as typed.
    [Then("the output, with line breaks joined, contains {string}")]
    public void ThenTheJoinedOutputContains(string text) =>
        Assert.Contains(text, WhitespaceRun().Replace(Output, " "));

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();

    [Then("the output matches {string}")]
    public void ThenTheOutputMatches(string pattern) =>
        Assert.True(Regex.IsMatch(Output, pattern), $"Pattern not found: {pattern}\nOutput, in full:\n{Output}");

    [Then("the output does not match {string}")]
    public void ThenTheOutputDoesNotMatch(string pattern) =>
        Assert.DoesNotMatch(pattern, Output);

    [Then("a protostar binary exists in the install dir")]
    public void ThenABinaryExists() =>
        Assert.True(File.Exists(Sandbox.InstalledBinary),
            $"Expected an installed binary at '{Sandbox.InstalledBinary}'.");

    [Then("no protostar binary exists in the install dir")]
    public void ThenNoBinaryExists() =>
        Assert.False(File.Exists(Sandbox.InstalledBinary),
            $"Did not expect a binary at '{Sandbox.InstalledBinary}'.");

    [Then("within {int} seconds no protostar binary exists in the install dir")]
    public async Task ThenWithinSecondsNoBinaryExists(int seconds)
    {
        // A self-uninstall on Windows finishes deleting its own locked binary from a detached helper
        // after the process exits, so removal is asynchronous; poll until it lands.
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline && File.Exists(Sandbox.InstalledBinary))
            await Task.Delay(250);

        Assert.False(File.Exists(Sandbox.InstalledBinary),
            $"Expected the self-uninstall to remove '{Sandbox.InstalledBinary}' within {seconds}s.");
    }

    [When("the install dir also holds {string} and {string}")]
    public void WhenTheInstallDirAlsoHolds(string first, string second)
    {
        foreach (var name in new[] { first, second })
            File.WriteAllText(Path.Combine(Sandbox.InstallDir, name), "not protostar's");
    }

    [Then("the install dir does not exist")]
    public void ThenTheInstallDirDoesNotExist()
    {
        if (Directory.Exists(Sandbox.InstallDir))
            Assert.Fail($"Expected '{Sandbox.InstallDir}' to be gone, but it holds: {string.Join(", ", InstallDirEntries())}");
    }

    [Then("the install dir holds only {string} and {string}")]
    public void ThenTheInstallDirHoldsOnly(string first, string second) =>
        Assert.Equal(new[] { first, second }.Order(), InstallDirEntries());

    [Then("within {int} seconds the install dir holds only {string} and {string}")]
    public async Task ThenWithinSecondsTheInstallDirHoldsOnly(int seconds, string first, string second)
    {
        // The Windows after-exit helper removes the files after this process has seen the command end.
        var expected = new[] { first, second }.Order().ToList();
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline && !InstallDirEntries().SequenceEqual(expected))
            await Task.Delay(250);

        Assert.Equal(expected, InstallDirEntries());
    }

    private List<string> InstallDirEntries() =>
        Directory.GetFileSystemEntries(Sandbox.InstallDir).Select(e => Path.GetFileName(e)).Order().ToList();

    public void Dispose()
    {
        _sandbox?.Dispose();
        _harness.Dispose();
    }
}
