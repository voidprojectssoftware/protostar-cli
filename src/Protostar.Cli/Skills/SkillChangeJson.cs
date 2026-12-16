using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Skills;

/// <summary>The <c>--json</c> face of <c>skills create</c>, <c>edit</c>, <c>rename</c>, <c>pull</c> and <c>dismiss</c> (cli#343).</summary>
/// <remarks>One JSON value on standard output, or the error object, and the exit code the text would have. Never a file's content.</remarks>
internal static class SkillChangeJson
{
    /// <summary>Prints why a create stopped before anything was written as the error object, or returns <c>null</c> to go ahead.</summary>
    public static int? CreateCheck(SkillCreateCheck check, IHarnessCatalog catalog) => check.Failure switch
    {
        SkillPullRunFailure.None => null,
        SkillPullRunFailure.NameRefused => SessionsJson.Error(Refused, check.Detail!),
        _ => SessionsJson.Error(
            SkillJson.Code(check.Failure) ?? SessionsJson.RegistryUnreachable,
            SkillPullPresenter.FailureMessage(check.Failure, check.Detail, check.Registry, catalog) ?? "Failed."),
    };

    /// <summary>Prints what a create did and returns the exit code: the push record of the new skill, or the error object.</summary>
    /// <param name="record">Takes the push's capture record, as the text does.</param>
    public static int Created(SkillCreateResult result, IHarnessCatalog catalog, Action<Capture.CaptureRecord> record)
    {
        if (!result.Written)
            return SessionsJson.Error(Refused, $"Not created: {result.Problem}");

        var push = result.Push!;
        Capture.CapturePresenter.RecordSettled(push, record);
        var path = new JsonObject { ["path"] = result.Check.Path };
        if (SkillPushPresenter.FailureMessage(push, catalog) is { } failure)
            return SessionsJson.Error(SkillJson.Code(push.Failure) ?? SessionsJson.RegistryUnreachable, $"Written, but not backed up: {failure}", extra: path);
        var entry = push.Entries.FirstOrDefault();
        if (entry is null || !entry.Outcome.Succeeded)
            return SessionsJson.Error(Refused, $"Written, but not backed up: {entry?.Outcome.Message ?? "push did not find the skill."}", extra: path);

        var created = CreatedRecord(entry, result.Cluster);
        SessionsJson.WriteObject(created);
        return 0;
    }

    /// <summary>The object <c>skills create --json</c> prints: the skill as pushed, and the cluster it was not added to.</summary>
    internal static JsonObject CreatedRecord(SkillPushEntry entry, string? cluster)
    {
        var record = SkillJson.PushRecord(entry).AsObject();
        if (cluster is not null)
            record["notInCluster"] = cluster;
        return record;
    }

    /// <summary>Prints why an edit could not start as the error object, or returns <c>null</c> when the draft is ready.</summary>
    public static int? EditStart(SkillEditStart start, IHarnessCatalog catalog)
    {
        if (SkillEditPresenter.FindFailure(start.Find, catalog) is { } failed)
            return SessionsJson.Error(SkillJson.Code(start.Find.Failure) ?? SessionsJson.RegistryUnreachable, failed);
        if (start.Edited.Count > 0)
            return SessionsJson.Error(
                Refused, "Not edited: this machine's copy has changes that were never pushed. Push them, or drop them with `skills pull --force`, first.",
                extra: new JsonObject { ["unpushedChanges"] = Paths(start.Edited.Select(c => c.Path)) });
        return start.Error is { } error ? SessionsJson.Error(SessionsJson.RegistryUnreachable, $"Could not download the skill: {error}") : null;
    }

    /// <summary>Prints how an edit ended and returns the exit code: the edit record, or the error object with <c>draft</c>, where the edit is kept.</summary>
    public static int Edited(SkillEditResult result)
    {
        var draft = result.Draft;
        switch (result.Outcome)
        {
            case EditOutcome.NameChanged:
                return SessionsJson.Error(
                    SessionsJson.InvalidArgument, "Not sent: the `name:` line changed, which would rename the skill. Rename it with `skills rename`.", extra: Kept(draft.Path));
            case EditOutcome.Unreadable:
                return SessionsJson.Error(SessionsJson.InvalidArgument, $"The edited file could not be read back: {result.Problem}", extra: Kept(draft.Path));
            case EditOutcome.Refused:
                var push = result.Push!;
                var kept = Kept(draft.Path);
                if (push.Status == SkillPushStatus.Stale)
                {
                    kept["currentVersion"] = push.Version;
                    return SessionsJson.Error(Refused, $"Not sent: the registry moved on to v{push.Version} while v{draft.Version} was edited.", extra: kept);
                }

                return SessionsJson.Error(Refused, $"The registry refused the edit: {push.Message ?? push.Status.ToString()}", extra: kept);
        }

        SessionsJson.WriteObject(EditedRecord(result));
        return 0;
    }

    /// <summary>The object <c>skills edit --json</c> prints when the edit is in the registry or nothing changed.</summary>
    internal static JsonObject EditedRecord(SkillEditResult result)
    {
        var skill = result.Draft.Target.Skill;
        var record = Named("skill", skill.Name, skill.Id, skill.ProjectId, skill.ProjectName);
        record["outcome"] = result.Outcome == EditOutcome.Unchanged ? "unchanged" : "edited";
        record["version"] = result.Outcome == EditOutcome.Unchanged ? result.Draft.Version : result.Push!.Version;
        if (result.Outcome != EditOutcome.Unchanged)
            record["copies"] = new JsonArray([.. (result.Copies ?? []).Select(SkillJson.PullRecord)]);
        if (result.Problem is { } problem && result.Outcome != EditOutcome.Unchanged)
            record["copyError"] = problem;
        return record;
    }

    /// <summary>Prints a rename and returns the exit code as the text does: 1 when the registry refused or the renamed SKILL.md was not pushed.</summary>
    public static int Renamed(SkillRenameResult result)
    {
        if (result.Error is { } error)
            return SessionsJson.Error(Refused, $"Not renamed: {error}");
        SessionsJson.WriteObject(RenamedRecord(result));
        return result.Push is { Succeeded: false } ? 1 : 0;
    }

    /// <summary>The object <c>skills rename --json</c> prints: the new name, the old one, the push of the renamed SKILL.md, and this machine's copies.</summary>
    internal static JsonObject RenamedRecord(SkillRenameResult result)
    {
        var skill = result.Target.Skill;
        var record = Named("skill", result.NewName!, skill.Id, skill.ProjectId, skill.ProjectName);
        record["previousName"] = skill.Name;
        record["renamed"] = result.NewName != skill.Name;
        if (result.Push is { } push)
            record["push"] = push.Succeeded ? new JsonObject { ["version"] = push.Version } : new JsonObject { ["error"] = push.Message ?? "no reason given" };
        record["copies"] = new JsonArray([.. result.Copies.Select(c =>
        {
            var copy = new JsonObject { ["path"] = c.Path };
            if (c.OldPath != c.Path)
                copy["previousPath"] = c.OldPath;
            copy["renamed"] = c.ManifestRenamed;
            if (c.Note is { } note)
                copy["note"] = note;
            return (JsonNode)copy;
        })]);
        return record;
    }

    /// <summary>Prints a pull or a dismiss as one array of pull records, or the error object, and returns the exit code as the text does.</summary>
    public static int Pulled(SkillPullRunResult result, IHarnessCatalog catalog)
    {
        if (SkillPullPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } message)
            return SessionsJson.Error(SkillJson.Code(result.Failure) ?? SessionsJson.RegistryUnreachable, message);
        SessionsJson.WriteArray(result.Entries.Select(SkillJson.PullRecord));
        return result.Succeeded ? 0 : 1;
    }

    /// <summary>The error code of a change the registry or this machine refused.</summary>
    internal const string Refused = SkillChangePresenter.Refused;

    /// <summary>The fields a changed skill or agent starts with: <c>type</c>, <c>name</c>, and the id and project when there are.</summary>
    internal static JsonObject Named(string type, string name, Guid? id, Guid? projectId, string? project)
    {
        var record = new JsonObject { ["type"] = type, ["name"] = name };
        if (id is { } known)
            record["id"] = known.ToString();
        if (projectId is { } owner)
            record["projectId"] = owner.ToString();
        if (project is not null)
            record["project"] = project;
        return record;
    }

    /// <summary>An error's <c>draft</c>: where the edit is kept.</summary>
    internal static JsonObject Kept(string draft) => new() { ["draft"] = draft };

    /// <summary>Paths as a JSON array.</summary>
    internal static JsonArray Paths(IEnumerable<string> paths) => new([.. paths.Select(p => (JsonNode)p)]);
}
