using System.Text.Json.Nodes;
using Protostar.Cli.Acceptance.Support;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

// setup against a registry that answers (cli#346): the one other machine's settings offered in the plan, checkouts found
// below the folder setup runs in, and a token that is the run's answer to every question.
public sealed partial class CliSteps
{
    private const string OldLaptop = "8afcf083-5ad4-49d9-b890-be6c8b2e647e";

    // The answers a registry of today gives an access token, captured from one, for a run that starts in a folder of the
    // scenario's own instead of the test run's (which is inside this repository's checkout), with a config folder of its own: the
    // session setup saves and the machine it names must not reach the scenarios that share the one config folder.
    [Given("a registry that takes the access token, where nothing is backed up yet")]
    public void GivenARegistryThatTakesTheToken()
    {
        CliRunner.WorkingDirectory.Value = Folder("here");
        CliRunner.ConfigDirOverride.Value = Folder("config");
        _registry.Answer("GET /v1/access-tokens/current ", _ => Json(
            """{"accessToken":{"id":"1d8509b1-d259-416b-8923-041c0c425976","name":"laptop","readOnly":false,"machineId":"029f00ae-6573-4b1f-a3e7-2da9dcce17ca","expiresAt":"2099-01-01T00:00:00+00:00"},"login":"priya"}"""));
        _registry.Answer("GET /v1/configurations", _ => Json("""{"configurations":[],"removed":[]}"""));
        _registry.Answer("PUT /v1/machines/", _ => Json("""{"id":"029f00ae-6573-4b1f-a3e7-2da9dcce17ca","name":"here","operatingSystem":"linux"}"""));
        _registry.Answer("GET /v1/machines ", _ => Json("""[]"""));
        _registry.Answer("POST /v1/snapshots ",_ => Json("""{"status":"created","version":1,"documentHash":"BB","entries":2}"""));
        _registry.Start("""{"service":"protostar-registry","apiMajors":[1],"capabilities":["skills","project-skills","agents","memory","access-tokens","config-snapshots","config-diff","configurations","projects","project-names","redacted-read"]}""");
    }

    // One other machine's setup in the registry: model and permissions, and a secret it holds back.
    [Given("my one other machine {string} has its settings in the registry")]
    public void GivenMyOtherMachinesSettings(string name)
    {
        var entries = """[{"key":"settings/env/EDITOR_THEME","kind":"env","heldBack":true},{"key":"settings/model","kind":"setting","value":"sonnet"},{"key":"settings/permissions","kind":"setting","value":{"allow":["Bash(git status)"]}}]""";
        _registry.Answer("GET /v1/snapshots ", _ => Json($$"""
            {"snapshots":[{"id":"e81a87f2-251c-4b1e-8b55-e372e8fc1a17","machineId":"{{OldLaptop}}","machineName":"{{name}}","operatingSystem":"linux","harness":"claude-code","version":1,"documentHash":"AA","entries":3,"size":200,"pushedAt":"2026-12-14T09:30:00Z"}]}
            """));
        _registry.Answer($"GET /v1/snapshots/{OldLaptop}/content", _ => Json($$"""
            {"machineId":"{{OldLaptop}}","machineName":"{{name}}","operatingSystem":"linux","harness":"claude-code","version":1,"documentHash":"AA","pushedAt":"2026-12-14T09:30:00Z","redacted":true,"document":{"format":1,"harness":"claude-code","entries":{{entries}} } }
            """));
        // This machine as it is now on the left, the other one on the right: all three are only on the right.
        _registry.Answer("POST /v1/snapshots/diff ", _ => Json($$"""
            {"harness":"claude-code",
             "left":{"machineId":"029f00ae-6573-4b1f-a3e7-2da9dcce17ca","machineName":"here","operatingSystem":"linux","version":null,"configuration":null,"snapshotId":null},
             "right":{"machineId":"{{OldLaptop}}","machineName":"{{name}}","operatingSystem":"linux","version":1,"configuration":null,"snapshotId":"e81a87f2-251c-4b1e-8b55-e372e8fc1a17"},
             "equal":0,
             "entries":[
              {"key":"settings/env/EDITOR_THEME","kind":"env","change":"only-right","left":null,"right":{"key":"settings/env/EDITOR_THEME","kind":"env","heldBack":true},"textDiff":null,"machineSpecific":[]},
              {"key":"settings/model","kind":"setting","change":"only-right","left":null,"right":{"key":"settings/model","kind":"setting","value":"sonnet"},"textDiff":null,"machineSpecific":[]},
              {"key":"settings/permissions","kind":"setting","change":"only-right","left":null,"right":{"key":"settings/permissions","kind":"setting","value":{"allow":["Bash(git status)"]} },"textDiff":null,"machineSpecific":[]}]}
            """));
    }

    // Checkouts of the given projects, each a git repository with its GitHub remote, in a folder the run starts in, which is
    // not a checkout itself; the registry names each by its remote.
    [Given("checkouts of my projects {string} in the folder I am in")]
    public void GivenCheckoutsInTheFolderIAmIn(string projects)
    {
        var here = Folder("repos");
        CliRunner.WorkingDirectory.Value = here;
        var names = projects.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in names)
        {
            var checkout = Directory.CreateDirectory(Path.Combine(here, name)).FullName;
            Git(checkout, "init", "--quiet");
            Git(checkout, "remote", "add", "origin", $"https://github.com/acme/{name}.git");
        }

        _registry.Answer("POST /v1/projects/resolve ", body =>
        {
            var name = names.FirstOrDefault(n => body.Contains($"acme/{n}", StringComparison.Ordinal));
            return name is null
                ? Json("""{"projectId":null,"name":"elsewhere"}""")
                : Json($$"""{"projectId":"00000000-0000-4000-8000-{{Array.IndexOf(names, name):D12}}","name":"{{name}}","source":"github.com/acme/{{name}}"}""");
        });
    }

    // Standard input is a pipe and standard output the terminal, as `echo $TOKEN | protostar setup --token-stdin` has them.
    [When("I run protostar with {string} on a terminal, with {string} piped in, typing {string}")]
    public async Task WhenIRunOnATerminalWithAPipe(string argLine, string piped, string typed)
    {
        if (!OperatingSystem.IsLinux())
            _runtime.TestIgnore("A pseudo-terminal comes from util-linux's script, which only Linux has.");
        (_result, _elapsed) = await CliRunner.RunOnTerminalAsync(
            SubstituteArgs(argLine), typed.Replace("\\r", "\r", StringComparison.Ordinal), TimeSpan.FromSeconds(60), piped);
        Console.WriteLine($"Exited {_result.ExitCode} after {_elapsed.TotalSeconds:0.0} s:\n{_result.StandardOutput}{_result.StandardError}");
    }

    [Then("the harness settings have {string} as {string}")]
    public void ThenTheHarnessSettingsHave(string name, string value)
    {
        var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(_harness.ConfigDir, "settings.json")))!;
        Assert.Equal(value, settings[name]?.GetValue<string>());
    }

    [Then("the harness settings have no {string}")]
    public void ThenTheHarnessSettingsHaveNo(string name)
    {
        var path = Path.Combine(_harness.ConfigDir, "settings.json");
        Assert.True(!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path))![name] is null, $"settings.json has {name}");
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(Sandbox.Root, name)).FullName;

    private static StubAnswer Json(string body) => new(200, "application/json", body);

    private static void Git(string folder, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var git = System.Diagnostics.Process.Start(start)!;
        git.WaitForExit(TimeSpan.FromSeconds(30));
        Assert.True(git.HasExited && git.ExitCode == 0, $"git {string.Join(' ', args)} failed: {git.StandardError.ReadToEnd()}");
    }
}
