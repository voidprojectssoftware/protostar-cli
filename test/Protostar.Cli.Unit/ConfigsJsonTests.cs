using System.Text.Json.Nodes;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The <c>--json</c> objects of <c>configs push</c>, <c>create</c>, <c>edit</c>, <c>rename</c> and <c>pull</c> (cli#343).</summary>
public sealed class ConfigsJsonTests
{
    private static JsonObject Printed(JsonNode node)
    {
        var line = SessionsJson.Serialize(node);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain("null", line);
        return JsonNode.Parse(line)!.AsObject();
    }

    [Fact]
    public void Configs_push_prints_the_backup_and_names_what_stayed_on_this_machine()
    {
        var push = new ConfigPush(true, true, 4, 12, [new HeldBackValue("env/API_KEY", "a secret")], ["a note"], new MachineInfo(Guid.NewGuid(), "laptop", "linux"),
            [new SkippedFolder("/work/app", ["db"], "the registry has no project for it")]);

        var record = Printed(ConfigurationPresenter.PushRecord(push));

        Assert.Equal(["machine", "version", "created", "sent", "entries", "heldBack", "notes", "skipped"], record.Select(p => p.Key));
        Assert.Equal(4, (int)record["version"]!);
        Assert.Equal("""[{"key":"env/API_KEY","reason":"a secret"}]""", record["heldBack"]!.ToJsonString());
        Assert.Equal("""[{"folder":"/work/app","servers":["db"],"reason":"the registry has no project for it"}]""", record["skipped"]!.ToJsonString());
    }

    [Theory]
    [InlineData(false, true, true, "created")]
    [InlineData(true, true, true, "saved")]
    [InlineData(true, false, true, "unchanged")]
    [InlineData(true, true, false, "unchanged")]
    public void A_create_or_an_edit_says_what_it_stored(bool edit, bool sent, bool created, string outcome)
    {
        var record = Printed(ConfigurationPresenter.SavedRecord(new ConfigSaved("global", created, 2, 5, [], Sent: sent), edit));

        Assert.Equal(outcome, (string?)record["outcome"]);
        Assert.Equal("global", (string?)record["name"]);
        Assert.False(record.ContainsKey("from"));
    }

    [Fact]
    public void A_create_copied_from_a_machine_names_it()
    {
        var record = Printed(ConfigurationPresenter.SavedRecord(new ConfigSaved("global", true, 1, 5, [], From: "old-laptop"), edit: false));

        Assert.Equal("old-laptop", (string?)record["from"]);
    }

    [Fact]
    public async Task Configs_pull_prints_what_it_wrote_and_what_it_could_not()
    {
        var configurations = new FakeConfigurations
        {
            Outcome = key => key == "settings/model" ? new ConfigurationWriteOutcome(key, false, ["claude config set model opus"], "denied") : null,
        };
        configurations.Entries.Add(("mcp/fetch", ApplyStep.Add, false));
        configurations.Entries.Add(("settings/model", ApplyStep.Change, false));
        var plan = (await configurations.PlanPullAsync(null, null, ConfigSide.OfMachine("old-laptop"), CancellationToken.None)).Value!;
        var pulled = configurations.ApplyPull(plan, force: false, flagged: true);

        var record = Printed(ConfigurationPresenter.PulledRecord(pulled, backup: null, new HarnessCatalog([])));

        Assert.Equal("old-laptop", (string?)record["source"]);
        Assert.Equal(plan.Version, (int)record["version"]!);
        Assert.Equal("mcp/fetch", (string?)record["written"]![0]!["key"]);
        Assert.Equal("add", (string?)record["written"]![0]!["step"]);
        Assert.Equal("""[{"key":"settings/model","problem":"denied","commands":["claude config set model opus"]}]""", record["notApplied"]!.ToJsonString());
        Assert.False(record.ContainsKey("backup"));
    }
}
