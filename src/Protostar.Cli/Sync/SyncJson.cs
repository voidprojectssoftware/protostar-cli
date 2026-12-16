using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Agents;
using Protostar.Cli.Harness;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Setup;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Sync;

/// <summary>What <c>sync --json</c> prints, under the contract of <see cref="SessionsJson"/>.</summary>
/// <remarks>
/// One object on standard output for a sync that ran its steps, with the push and pull records of each step in the shapes
/// <c>skills push --json</c> and the others print. A sync that stopped before its steps prints the error object instead. The exit code is the one without <c>--json</c>.
/// </remarks>
internal static class SyncJson
{
    /// <summary>Prints <paramref name="result"/> and returns the exit code.</summary>
    public static int Render(SyncResult result, IHarnessCatalog catalog)
    {
        if (Stopped(result) is { } stop)
            return SessionsJson.Error(stop.Code, stop.Message);

        SessionsJson.WriteObject(Object(result, catalog));
        if (result.Succeeded)
            return 0;
        var failed = result.Steps.Where(s => s.Outcome == SetupOutcome.Failed).Select(s => SetupPresenter.Part(s.Step)).ToList();
        if (failed.Count > 0 || result.NotBackedUp.Count > 0)
        {
            var what = failed.Count > 0 ? $"{string.Join(", ", failed)} failed" : "some items were not backed up";
            return SessionsJson.Error(SessionsJson.Incomplete, $"The sync ran, but {what}; see the steps.");
        }

        // Only decisions are left: like pending work in `status`, that is not an error, and `ok` and the exit code say it.
        return 1;
    }

    /// <summary>The object for a sync that ran its steps.</summary>
    internal static JsonObject Object(SyncResult result, IHarnessCatalog catalog)
    {
        var json = new JsonObject
        {
            ["ok"] = result.Succeeded,
            ["registry"] = result.Registry!.GetLeftPart(UriPartial.Authority),
        };
        if (result.PullOnly)
            json["pullOnly"] = true;
        if (result.Cluster is { } cluster)
            json["cluster"] = cluster.Name;
        if (result.ForgotCluster is { } forgot)
            json["forgotCluster"] = forgot;
        json["steps"] = new JsonArray([.. result.Steps.Select(s => (JsonNode)Step(s, catalog))]);
        json["decisions"] = new JsonArray([.. result.Steps.SelectMany(Decisions)]);
        json["kept"] = new JsonArray([.. result.Steps.SelectMany(Kept)]);
        json["notBackedUp"] = new JsonArray([.. result.NotBackedUp.Select(n => (JsonNode)JsonValue.Create(n))]);
        json["new"] = New(result.New);
        return json;
    }

    /// <summary>What another machine added since this machine last synced, each with its machine and whether the person declined it (cli#307, cli#316).</summary>
    internal static JsonArray New(IReadOnlyList<NewItem> items) => new([.. items.Select(i => (JsonNode)new JsonObject
    {
        ["type"] = i.Kind == ClusterItemKind.Agent ? "agent" : "skill",
        ["name"] = i.Name,
        ["project"] = i.Project,
        ["machine"] = i.Machine,
        ["version"] = i.Version,
        ["declined"] = i.Declined,
        ["declinedBefore"] = i.DeclinedBefore,
    })]);

    internal static JsonObject Step(SetupStepResult step, IHarnessCatalog catalog)
    {
        var json = new JsonObject
        {
            ["step"] = Name(step.Step),
            ["outcome"] = Node(step.Outcome),
        };
        if (step.Skip != SetupSkip.None)
            json["skip"] = Node(step.Skip);
        if (step.ClusterConfiguration is { } applied)
            return ClusterConfiguration(json, applied);
        if (step.Step == SetupStep.Configuration)
            return SetupBackup(json, step, catalog);
        if (step.Step == SetupStep.Checkouts)
        {
            json["found"] = Found(step.Checkouts);
            return json;
        }

        var (pushed, pulled, problems) = step.Step switch
        {
            SetupStep.Skills => (
                step.SkillPush?.Entries.Select(SkillJson.PushRecord),
                step.Skills?.Entries.Select(SkillJson.PullRecord),
                new[]
                {
                    step.SkillPush is { } push ? SkillPushPresenter.FailureMessage(push, catalog) : null,
                    step.Skills is { } pull ? SkillPullPresenter.FailureMessage(pull.Failure, pull.Detail, pull.Registry, catalog) : null,
                }),
            SetupStep.Agents => (
                step.AgentPush?.Entries.Select(AgentJson.PushRecord),
                step.AgentPull?.Entries.Select(AgentJson.PullRecord),
                new[]
                {
                    step.AgentPush is { } push ? AgentPushPresenter.FailureMessage(push, catalog) : null,
                    step.AgentPull is { } pull ? AgentPullPresenter.FailureMessage(pull.Failure, pull.Detail, pull.Registry, catalog) : null,
                }),
            _ => (
                step.MemoryPush?.Folders.Select(MemoryJson.PushRecord),
                step.MemoryPull?.Folders.Select(MemoryJson.PullRecord),
                new[]
                {
                    step.MemoryPush is { } push ? SessionsPresenter.FailureMessage(push.Failure, push.Detail, push.Registry, catalog) : null,
                    step.MemoryPull is { } pull ? SessionsPresenter.FailureMessage(pull.Failure, pull.Detail, pull.Registry, catalog) : null,
                }),
        };

        // Absent when the push did not run: a read-only access token, which pullOnly says.
        if (pushed is not null)
            json["pushed"] = new JsonArray([.. pushed]);
        if (pulled is not null)
            json["pulled"] = new JsonArray([.. pulled]);
        if (problems.OfType<string>().ToList() is { Count: > 0 } said)
            json["problems"] = new JsonArray([.. said.Select(p => (JsonNode)JsonValue.Create(p))]);
        return json;
    }

    /// <summary>The checkouts a search found, each with its <c>project</c> and <c>directory</c>, for the <c>checkouts</c> step of <c>sync</c> and <c>setup</c>.</summary>
    internal static JsonArray Found(CheckoutSearch? search) => new([.. (search?.Found ?? []).Select(c => (JsonNode)new JsonObject
    {
        ["project"] = c.ProjectName,
        ["directory"] = c.Directory,
    })]);

    // The cluster's configuration: which one, the keys written, and why nothing was when nothing was.
    private static JsonObject ClusterConfiguration(JsonObject json, ClusterConfigurationResult applied)
    {
        json["configuration"] = applied.Configuration;
        json["version"] = applied.Planned?.Value?.Version;
        json["written"] = new JsonArray([.. (applied.Pulled?.Outcomes ?? []).Where(o => o.Done).Select(o => (JsonNode)JsonValue.Create(o.Key))]);
        if (applied.Planned is { Value: null } failed)
            json["problems"] = new JsonArray(JsonValue.Create(failed.Refusal?.Title ?? failed.Detail ?? "The configuration could not be planned."));
        return json;
    }

    // This machine's own setup: the snapshot's version, whether this sync made it, and whether anything was sent at all.
    // Absent with a read-only access token, which skip says.
    private static JsonObject SetupBackup(JsonObject json, SetupStepResult step, IHarnessCatalog catalog)
    {
        if (step.ConfigPush is not { } run)
            return json;
        if (run.Value is { } push)
        {
            json["snapshot"] = new JsonObject
            {
                ["machine"] = push.Machine.Name,
                ["version"] = push.Version,
                ["created"] = push.Created,
                ["sent"] = push.Sent,
                ["unchanged"] = push.Unchanged,
                ["entries"] = push.Entries,
                ["heldBack"] = push.HeldBack.Count,
            };
        }
        else
        {
            json["problems"] = new JsonArray(JsonValue.Create(run.Refusal?.Title ?? SessionsPresenter.FailureMessage(run.Failure, run.Detail, run.Registry, catalog) ?? "The setup was not backed up."));
        }
        return json;
    }

    // What only the user can settle, the same items the summary lists under "Needs a decision".
    internal static IEnumerable<JsonNode> Decisions(SetupStepResult step) =>
    [
        .. step.SkillDecisions.Select(SkillJson.PullRecord),
        .. step.AgentDecisions.Select(AgentJson.PullRecord),
        .. step.MemoryDecisions.Select(c => (JsonNode)new JsonObject
        {
            ["type"] = "memoryConflict",
            ["directory"] = c.Directory,
            ["copy"] = Path.Combine(c.MemoryFolder, c.Copy),
        }),
        .. (step.ClusterConfiguration is { Unasked: > 0 } unasked
            ? [new JsonObject { ["type"] = "configurationNotApplied", ["configuration"] = unasked.Configuration, ["changes"] = unasked.Unasked }]
            : Array.Empty<JsonNode>()),
        .. (step.ClusterConfiguration is { Conflicts: > 0 } conflicted
            ? [new JsonObject { ["type"] = "configurationConflict", ["configuration"] = conflicted.Configuration, ["entries"] = conflicted.Conflicts }]
            : Array.Empty<JsonNode>()),
    ];

    // Local changes a pull-only sync kept, which are not decisions.
    internal static IEnumerable<JsonNode> Kept(SetupStepResult step) =>
        step.KeptSkills.Select(SkillJson.PullRecord).Concat(step.KeptAgents.Select(AgentJson.PullRecord));

    private static (string Code, string Message)? Stopped(SyncResult result)
    {
        var authority = result.Registry?.GetLeftPart(UriPartial.Authority) ?? "";
        return result.Stop switch
        {
            SyncStop.InvalidRegistry => (SessionsJson.InvalidRegistry, result.Detail ?? "Invalid registry URL."),
            SyncStop.NoHarness => (SessionsJson.UnknownHarness, "No supported harness was found on this machine, so nothing was synced."),
            SyncStop.NotSignedIn when result.Detail is { } problem => (SessionsJson.SessionExpired, problem),
            SyncStop.NotSignedIn => (SessionsJson.NotSignedIn, $"Not signed in to {authority}. Run `protostar setup` to sign in and set this machine up, then sync."),
            SyncStop.RegistryUnreachable => (SessionsJson.RegistryUnreachable, $"Could not reach the registry at {authority}. Nothing was synced."),
            SyncStop.NoCluster => (SessionsJson.NoCluster, result.ClusterProblem!.InOneLine),
            _ => null,
        };
    }

    internal static string Name(SetupStep step) => JsonNamingPolicy.CamelCase.ConvertName(step.ToString());

    internal static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, TranscriptJson.Options);
}
