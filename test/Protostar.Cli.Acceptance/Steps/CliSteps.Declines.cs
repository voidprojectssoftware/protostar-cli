using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

// sync remembering a no (cli#316): a registry whose skills another machine pushed, which a scenario can move to a new
// version between runs, with agents and memory empty.
public sealed partial class CliSteps
{
    private readonly Dictionary<string, int> _registrySkills = new(StringComparer.Ordinal);

    // The skill's one file at a version: its front matter names it, and the body says the version, so each version differs.
    private static byte[] SkillFile(string name, int version) =>
        Encoding.UTF8.GetBytes($"---\nname: {name}\ndescription: version {version} of {name}\n---\nVersion {version}.\n");

    private static string RegistryHash(string name, int version) =>
        SkillFileReader.RegistryHash([new SkillUploadFile("SKILL.md", SkillFile(name, version))]);

    [StepDefinition(@"^the registry holds the skill ""(.*)"" at version (\d+), pushed by old-laptop$")]
    public void TheRegistryHoldsTheSkill(string name, int version)
    {
        var first = _registrySkills.Count == 0;
        var known = _registrySkills.ContainsKey(name);
        lock (_registrySkills)
            _registrySkills[name] = version;
        if (first)
        {
            _registry.Answer("GET /v1/skills?includeProjects=true", _ => Json(SkillList()));
            _registry.Answer("GET /v1/agents?includeProjects=true", _ => Json("""{"agents":[],"removed":[]}"""));
            _registry.Answer("GET /v1/memory ", _ => Json("[]"));
            _registry.Answer("POST /v1/sync-state ", body => Json(SyncState(body)));
        }

        if (!known)
            _registry.Answer($"GET /v1/skills/{name}/files", _ => Json(SkillFiles(name)));
    }

    private string SkillList()
    {
        lock (_registrySkills)
        {
            return new JsonObject
            {
                ["skills"] = new JsonArray([.. _registrySkills.Select(s => (JsonNode)new JsonObject
                {
                    ["name"] = s.Key,
                    ["description"] = $"version {s.Value} of {s.Key}",
                    ["version"] = s.Value,
                    ["contentHash"] = RegistryHash(s.Key, s.Value),
                    ["updatedAt"] = "2026-12-14T09:30:00Z",
                    ["firstVersion"] = 1,
                    ["provenance"] = Provenance(),
                })]),
                ["removed"] = new JsonArray(),
            }.ToJsonString();
        }
    }

    // The registry's answer about each copy, by its rule (registry ADR 0007) over these personal skills, whose every version
    // is this file: its current version, an earlier one unedited, changed here, or not a skill it has.
    private string SyncState(string body)
    {
        var items = new JsonArray();
        foreach (var item in JsonNode.Parse(body)!["items"]!.AsArray())
        {
            var name = (string)item!["name"]!;
            var baseVersion = (int?)item["baseVersion"] ?? 0;
            var hash = (string)item["contentHash"]!;
            int? current;
            lock (_registrySkills)
                current = item["projectId"] is null && _registrySkills.TryGetValue(name, out var version) ? version : null;

            string state;
            bool? edited = null;
            if (current is not { } at)
                state = "notInRegistry";
            else if (string.Equals(hash, RegistryHash(name, at), StringComparison.OrdinalIgnoreCase))
                (state, edited) = ("upToDate", baseVersion >= 1 ? baseVersion != at : (bool?)null);
            else if (baseVersion >= 1 && baseVersion < at && string.Equals(hash, RegistryHash(name, baseVersion), StringComparison.OrdinalIgnoreCase))
                (state, edited) = ("updateAvailable", (bool?)false);
            else
                (state, edited) = baseVersion >= 1 && baseVersion < at ? ("stale", true) : ("edited", baseVersion >= 1 ? true : (bool?)null);

            items.Add(new JsonObject
            {
                ["kind"] = (string)item["kind"]!,
                ["name"] = name,
                ["state"] = state,
                ["edited"] = edited,
                ["current"] = current is { } now
                    ? new JsonObject { ["name"] = name, ["projectId"] = null, ["version"] = now, ["contentHash"] = RegistryHash(name, now), ["firstVersion"] = 1 }
                    : null,
            });
        }

        return new JsonObject { ["items"] = items }.ToJsonString();
    }

    private string SkillFiles(string name)
    {
        int version;
        lock (_registrySkills)
            version = _registrySkills[name];
        var content = SkillFile(name, version);
        return new JsonObject
        {
            ["name"] = name,
            ["version"] = version,
            ["contentHash"] = RegistryHash(name, version),
            ["files"] = new JsonArray(new JsonObject
            {
                ["path"] = "SKILL.md",
                ["sha256"] = Convert.ToHexString(SHA256.HashData(content)),
                ["content"] = Convert.ToBase64String(content),
                ["binary"] = false,
            }),
            ["provenance"] = Provenance(),
        }.ToJsonString();
    }

    private static JsonObject Provenance() => new() { ["machineId"] = OldLaptop, ["machineName"] = "old-laptop", ["operatingSystem"] = "linux" };

    [Then("the harness has the skill {string} at version {int}")]
    public void ThenTheHarnessHasTheSkill(string name, int version) =>
        Assert.Contains($"Version {version}.", File.ReadAllText(Path.Combine(_harness.ConfigDir, "skills", name, "SKILL.md")), StringComparison.Ordinal);

    [Then("the harness has no skill {string}")]
    public void ThenTheHarnessHasNoSkill(string name) =>
        Assert.False(Directory.Exists(Path.Combine(_harness.ConfigDir, "skills", name)), $"The skill {name} was installed.");
}
