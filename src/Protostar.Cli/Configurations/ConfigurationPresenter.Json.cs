using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Configurations;

/// <summary>The <c>--json</c> face of <c>configs push</c>, <c>create</c>, <c>edit</c>, <c>rename</c> and <c>pull</c> (cli#343).</summary>
internal static partial class ConfigurationPresenter
{
    /// <summary>Prints <c>configs push --json</c> and returns the exit code: the <see cref="PushRecord"/>, or the error object.</summary>
    public static int RenderPushedJson(ConfigRun<ConfigPush> run, IHarnessCatalog catalog) =>
        SecretsRefused(run, "Not backed up: the registry found values it never stores. Nothing was stored.")
        ?? Failed(run, catalog, json: true)
        ?? Write(PushRecord(run.Value!));

    /// <summary>A backup of this machine's setup as <c>configs push --json</c> prints it.</summary>
    /// <remarks>
    /// <c>machine</c>, <c>version</c>, <c>created</c> (a new version was stored), <c>sent</c> (a document went to the registry),
    /// <c>entries</c>, <c>heldBack</c> (each <c>key</c> and <c>reason</c>), <c>notes</c> (what the harness left out) and
    /// <c>skipped</c> (folders whose local MCP servers were not backed up: <c>folder</c>, <c>servers</c>, <c>reason</c>).
    /// </remarks>
    internal static JsonObject PushRecord(ConfigPush push) => new()
    {
        ["machine"] = push.Machine.Name,
        ["version"] = push.Version,
        ["created"] = push.Created,
        ["sent"] = push.Sent,
        ["entries"] = push.Entries,
        ["heldBack"] = HeldBack(push.HeldBack),
        ["notes"] = new JsonArray([.. push.Notes.Select(n => (JsonNode)JsonValue.Create(n))]),
        ["skipped"] = JsonSerializer.SerializeToNode(push.Skipped, TranscriptJson.Options),
    };

    /// <summary>Prints <c>configs create --json</c> or <c>configs edit --json</c> and returns the exit code: the <see cref="SavedRecord"/>, or the error object.</summary>
    /// <param name="run">The create or the edit.</param>
    /// <param name="draft">The edit's draft, whose path the error names when it was kept; <c>null</c> for a create.</param>
    /// <param name="catalog">The harnesses, for failure messages.</param>
    public static int RenderSavedJson(ConfigRun<ConfigSaved> run, ConfigurationDraft? draft, IHarnessCatalog catalog)
    {
        var verb = draft is null ? "Not created" : "Not saved";
        var kept = draft is not null && File.Exists(draft.Path) ? new JsonObject { ["draft"] = draft.Path } : null;
        if (SecretsRefused(run, $"{verb}: the registry found values it never stores. Nothing was stored. Write each as {{\"heldBack\": true}} and set it on each machine with protostar configs secrets.", kept) is { } secrets)
            return secrets;

        if (run.Refusal?.Type == ConfigRefusal.StaleConfiguration && draft is not null)
        {
            var extra = kept ?? new JsonObject();
            if (run.Refusal.CurrentVersion is { } current)
                extra["currentVersion"] = current;
            return SessionsJson.Error(Refused, $"{verb}: the registry moved on while you were editing version {draft.Version}, and an edit never overwrites it.", extra: extra);
        }

        if (run.Refusal?.Type == ConfigurationService.DocumentProblem)
            return SessionsJson.Error(SessionsJson.InvalidArgument, $"{verb}: {run.Refusal.Title} Nothing was sent.", extra: kept);

        return Failed(run, catalog, json: true) ?? Write(SavedRecord(run.Value!, edit: draft is not null));
    }

    /// <summary>A create or an edit as <c>--json</c> prints it: <c>outcome</c>, <c>name</c>, <c>version</c>, <c>entries</c>, <c>heldBack</c>, and <c>from</c> for one copied from a machine.</summary>
    /// <remarks><c>outcome</c> is <c>created</c>, <c>saved</c> (an edit stored a new version) or <c>unchanged</c> (an edit that changed nothing, or matched what the registry has).</remarks>
    internal static JsonObject SavedRecord(ConfigSaved saved, bool edit)
    {
        var record = new JsonObject
        {
            ["outcome"] = !edit ? "created" : saved is { Sent: true, Created: true } ? "saved" : "unchanged",
            ["name"] = saved.Name,
            ["version"] = saved.Version,
            ["entries"] = saved.Entries,
            ["heldBack"] = HeldBack(saved.HeldBack),
        };
        if (saved.From is { } machine)
            record["from"] = machine;
        return record;
    }

    /// <summary>Prints why an edit cannot start as the error object and returns the exit code; <c>null</c> to go on with the draft.</summary>
    public static int? RenderEditStartJson(ConfigRun<ConfigurationDraft> run, IHarnessCatalog catalog) => Failed(run, catalog, json: true);

    /// <summary>Prints <c>configs rename --json</c> and returns the exit code: <c>name</c> and <c>previousName</c>, or the error object.</summary>
    public static int RenderRenamedJson(string name, string newName, ConfigRun<bool> run, IHarnessCatalog catalog) =>
        Failed(run, catalog, json: true) ?? Write(new JsonObject { ["name"] = newName, ["previousName"] = name });

    /// <summary>Prints why a pull could not be planned as the error object and returns the exit code; <c>null</c> when there is a plan.</summary>
    public static int? RenderPullPlanJson(ConfigRun<PullPlan> run, IHarnessCatalog catalog) =>
        SecretsRefused(run, "Not compared: the registry found values in this machine's setup it never takes. Nothing was written. Update protostar.")
        ?? Failed(run, catalog, json: true);

    /// <summary>Prints <c>configs pull --json</c>, what the pull wrote, and returns the exit code as without <c>--json</c>.</summary>
    /// <param name="pulled">What the pull did.</param>
    /// <param name="backup">The backup of this machine's setup that followed; <c>null</c> when nothing was written.</param>
    /// <param name="catalog">The harnesses, for a failed backup's message.</param>
    public static int RenderPulledJson(ConfigPulled pulled, ConfigRun<ConfigPush>? backup, IHarnessCatalog catalog)
    {
        var record = PulledRecord(pulled, backup, catalog);
        SessionsJson.WriteObject(record);
        return pulled.Failed.Count > 0 || record.ContainsKey("conflicts") ? 1 : 0;
    }

    /// <summary>What <see cref="RenderPulledJson"/> prints.</summary>
    /// <remarks>
    /// <c>configuration</c> (or the machine pulled from), <c>version</c>, <c>written</c> (each <c>key</c>, <c>step</c>: <c>add</c>,
    /// <c>change</c>, <c>remove</c> or <c>conflict</c>, and <c>commands</c> run), <c>notApplied</c> (each <c>key</c>, <c>problem</c>,
    /// <c>optional</c> when only an optional tool is missing, and <c>commands</c> to apply it by hand), <c>conflicts</c> (how many
    /// were left as they are here, without <c>--force</c>), <c>missingSecrets</c> (keys this machine has no value for),
    /// <c>ledgerWritten</c> (only when <c>false</c>) and <c>backup</c> (<c>version</c> and <c>created</c>, or <c>error</c>).
    /// </remarks>
    internal static JsonObject PulledRecord(ConfigPulled pulled, ConfigRun<ConfigPush>? backup, IHarnessCatalog catalog)
    {
        var plan = pulled.Plan;
        var steps = plan.Items.ToDictionary(i => i.Key, i => i.Step, StringComparer.Ordinal);
        var record = new JsonObject
        {
            ["source"] = plan.Source.Name,
            ["version"] = plan.Version,
            ["written"] = new JsonArray([.. pulled.Outcomes.Where(o => o.Done).Select(o => (JsonNode)new JsonObject
            {
                ["key"] = o.Key,
                ["step"] = JsonNamingPolicy.CamelCase.ConvertName((steps.TryGetValue(o.Key, out var step) ? step : ApplyStep.Change).ToString()),
                ["commands"] = Strings(o.Commands),
            })]),
            ["notApplied"] = new JsonArray([.. pulled.Outcomes.Where(o => !o.Done).Select(o =>
            {
                var entry = new JsonObject { ["key"] = o.Key, ["problem"] = o.Problem ?? "" };
                if (o.Optional)
                    entry["optional"] = true;
                entry["commands"] = Strings(o.Commands);
                return (JsonNode)entry;
            })]),
        };

        var conflicts = plan.Items.Count(i => i.Step == ApplyStep.Conflict && i.Write is not null);
        if (conflicts > 0 && !pulled.Force)
            record["conflicts"] = conflicts;
        record["missingSecrets"] = Strings(plan.MissingSecrets);
        if (!pulled.LedgerWritten)
            record["ledgerWritten"] = false;
        if (backup is { Ok: true, Value: { } push })
            record["backup"] = new JsonObject { ["version"] = push.Version, ["created"] = push.Created };
        else if (backup is { Ok: false } && backup.Failure != SessionSyncFailure.ReadOnlyToken)
            record["backup"] = new JsonObject { ["error"] = backup.Refusal?.Title ?? SessionsPresenter.FailureMessage(backup.Failure, backup.Detail, backup.Registry, catalog) ?? "The registry did not say why." };
        return record;
    }

    // A refusal for values the registry never stores: the error object, with each value's key and type.
    private static int? SecretsRefused<T>(ConfigRun<T> run, string message, JsonObject? extra = null)
    {
        if (run.Refusal?.Secrets is not { Count: > 0 } secrets)
            return null;
        var fields = extra?.DeepClone().AsObject() ?? new JsonObject();
        fields["secrets"] = JsonSerializer.SerializeToNode(secrets, TranscriptJson.Options);
        return SessionsJson.Error(Refused, message, extra: fields);
    }

    private static JsonArray HeldBack(IReadOnlyList<HeldBackValue> heldBack) =>
        new([.. heldBack.Select(h => (JsonNode)new JsonObject { ["key"] = h.Key, ["reason"] = h.Reason })]);

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)JsonValue.Create(v))]);

    private static int Write(JsonObject record)
    {
        SessionsJson.WriteObject(record);
        return 0;
    }
}
