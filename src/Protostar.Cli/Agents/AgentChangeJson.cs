using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Agents;

/// <summary>The <c>--json</c> face of <c>agents create</c>, <c>edit</c>, <c>rename</c>, <c>pull</c> and <c>dismiss</c> (cli#343).</summary>
/// <remarks>One JSON value on standard output, or the error object, and the exit code the text would have. Never a file's content.</remarks>
internal static class AgentChangeJson
{
    /// <summary>Prints why a create stopped before anything was written as the error object, or returns <c>null</c> to go ahead.</summary>
    public static int? CreateCheck(AgentCreateCheck check, IHarnessCatalog catalog) => check.Failure switch
    {
        AgentPullRunFailure.None => null,
        AgentPullRunFailure.NameRefused => SessionsJson.Error(Refused, check.Detail!),
        _ => SessionsJson.Error(
            AgentJson.Code(check.Failure) ?? SessionsJson.RegistryUnreachable,
            AgentPullPresenter.FailureMessage(check.Failure, check.Detail, check.Registry, catalog) ?? "Failed."),
    };

    /// <summary>Prints what a create did and returns the exit code: the push record of the new agent, or the error object.</summary>
    /// <param name="record">Takes the push's capture record, as the text does.</param>
    public static int Created(AgentCreateResult result, IHarnessCatalog catalog, Action<Capture.CaptureRecord> record)
    {
        if (!result.Written)
            return SessionsJson.Error(Refused, $"Not created: {result.Problem}");

        var push = result.Push!;
        Capture.CapturePresenter.RecordSettled(push, record);
        var path = new JsonObject { ["path"] = result.Check.Path };
        if (AgentPushPresenter.FailureMessage(push, catalog) is { } failure)
            return SessionsJson.Error(AgentJson.Code(push.Failure) ?? SessionsJson.RegistryUnreachable, $"Written, but not backed up: {failure}", extra: path);
        var entry = push.Entries.FirstOrDefault();
        if (entry is null || !entry.Outcome.Succeeded)
            return SessionsJson.Error(Refused, $"Written, but not backed up: {entry?.Outcome.Message ?? "push did not find the agent."}", extra: path);

        var created = CreatedRecord(entry, result.Cluster);
        SessionsJson.WriteObject(created);
        return 0;
    }

    /// <summary>The object <c>agents create --json</c> prints: the agent as pushed, and the cluster it was not added to.</summary>
    internal static JsonObject CreatedRecord(AgentPushEntry entry, string? cluster)
    {
        var record = AgentJson.PushRecord(entry).AsObject();
        if (cluster is not null)
            record["notInCluster"] = cluster;
        return record;
    }

    /// <summary>Prints why an edit could not start as the error object, or returns <c>null</c> when the draft is ready.</summary>
    public static int? EditStart(AgentEditStart start, IHarnessCatalog catalog)
    {
        if (AgentEditPresenter.FindFailure(start.Find, catalog) is { } failed)
            return SessionsJson.Error(AgentJson.Code(start.Find.Failure) ?? SessionsJson.RegistryUnreachable, failed);
        if (start.Edited.Count > 0)
            return SessionsJson.Error(
                Refused, "Not edited: this machine's copy has changes that were never pushed. Push them, or drop them with `agents pull --force`, first.",
                extra: new JsonObject { ["unpushedChanges"] = SkillChangeJson.Paths(start.Edited.Select(c => c.Path)) });
        return start.Error is { } error ? SessionsJson.Error(SessionsJson.RegistryUnreachable, $"Could not download the agent: {error}") : null;
    }

    /// <summary>Prints how an edit ended and returns the exit code: the edit record, or the error object with <c>draft</c>, where the edit is kept.</summary>
    public static int Edited(AgentEditResult result)
    {
        var draft = result.Draft;
        switch (result.Outcome)
        {
            case EditOutcome.NameChanged:
                return SessionsJson.Error(
                    SessionsJson.InvalidArgument, "Not sent: the `name:` line changed, which would rename the agent. Rename it with `agents rename`.", extra: SkillChangeJson.Kept(draft.Path));
            case EditOutcome.Unreadable:
                return SessionsJson.Error(SessionsJson.InvalidArgument, $"The edited file could not be read back: {result.Problem}", extra: SkillChangeJson.Kept(draft.Path));
            case EditOutcome.Refused:
                var push = result.Push!;
                var kept = SkillChangeJson.Kept(draft.Path);
                if (push.Status == AgentPushStatus.Stale)
                {
                    kept["currentVersion"] = push.Version;
                    return SessionsJson.Error(Refused, $"Not sent: the registry moved on to v{push.Version} while v{draft.Version} was edited.", extra: kept);
                }

                return SessionsJson.Error(Refused, $"The registry refused the edit: {push.Message ?? push.Status.ToString()}", extra: kept);
        }

        SessionsJson.WriteObject(EditedRecord(result));
        return 0;
    }

    /// <summary>The object <c>agents edit --json</c> prints when the edit is in the registry or nothing changed.</summary>
    internal static JsonObject EditedRecord(AgentEditResult result)
    {
        var agent = result.Draft.Target.Agent;
        var record = SkillChangeJson.Named("agent", agent.Name, agent.Id, agent.ProjectId, agent.ProjectName);
        record["outcome"] = result.Outcome == EditOutcome.Unchanged ? "unchanged" : "edited";
        record["version"] = result.Outcome == EditOutcome.Unchanged ? result.Draft.Version : result.Push!.Version;
        if (result.Outcome != EditOutcome.Unchanged)
            record["copies"] = new JsonArray([.. (result.Copies ?? []).Select(AgentJson.PullRecord)]);
        if (result.Problem is { } problem && result.Outcome != EditOutcome.Unchanged)
            record["copyError"] = problem;
        return record;
    }

    /// <summary>Prints a rename and returns the exit code as the text does: 1 when the registry refused or a copy here had changes never pushed.</summary>
    public static int Renamed(AgentRenameResult result)
    {
        if (result.Edited.Count > 0)
            return SessionsJson.Error(
                Refused, "Not renamed: this machine has copies with changes that were never pushed. Push them, or drop them with `agents pull --force`, first.",
                extra: new JsonObject { ["unpushedChanges"] = SkillChangeJson.Paths(result.Edited.Select(c => c.Path)) });
        if (result.Error is { } error)
            return SessionsJson.Error(Refused, $"Not renamed: {error}");
        SessionsJson.WriteObject(RenamedRecord(result));
        return 0;
    }

    /// <summary>The object <c>agents rename --json</c> prints: the new name, the old one, and this machine's copies.</summary>
    internal static JsonObject RenamedRecord(AgentRenameResult result)
    {
        var agent = result.Target.Agent;
        var record = SkillChangeJson.Named("agent", result.NewName!, agent.Id, agent.ProjectId, agent.ProjectName);
        record["previousName"] = agent.Name;
        record["renamed"] = result.NewName != agent.Name;
        record["copies"] = new JsonArray([.. result.Copies.Select(c =>
        {
            var copy = new JsonObject { ["path"] = c.MovedTo ?? c.Path };
            if (c.MovedTo is not null)
                copy["previousPath"] = c.Path;
            copy["renamed"] = c.Renamed || c.AlreadyNamed;
            if (c.Edited)
                copy["unpushedChanges"] = true;
            if ((c.Note ?? c.StayedBecause) is { } note)
                copy["note"] = note;
            return (JsonNode)copy;
        })]);
        return record;
    }

    /// <summary>Prints a pull or a dismiss as one array of pull records, or the error object, and returns the exit code as the text does.</summary>
    public static int Pulled(AgentPullRunResult result, IHarnessCatalog catalog)
    {
        if (AgentPullPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } message)
            return SessionsJson.Error(AgentJson.Code(result.Failure) ?? SessionsJson.RegistryUnreachable, message);
        SessionsJson.WriteArray(result.Entries.Select(AgentJson.PullRecord));
        return result.Succeeded ? 0 : 1;
    }

    private const string Refused = SkillChangePresenter.Refused;
}
