using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Sessions;

/// <summary>The machine-readable face of the <c>sessions</c> commands: the records and errors <c>--json</c> prints.</summary>
/// <remarks>
/// <para>
/// The contract, documented for agents in <c>docs/reference/json-output.md</c>: standard output carries data only, as
/// JSON with no colour or table codes, and exactly one value (<see cref="EndOutput"/>): the command's own, or the error
/// object, <c>{"error":{"code":...,"message":...}}</c>, whose <c>code</c> is one of the constants here. Standard error
/// stays empty (cli#337). Every
/// record names its transcript by <c>key</c>, the harness's own transcript key, which is the same on every machine
/// because the harness wrote it (a Claude Code session id is the transcript's file name) and the registry stores it
/// verbatim, with <c>harness</c> beside it; a record the registry gave adds <c>id</c>, the registry's own id for it
/// (registry ADR 0009).
/// </para>
/// <para>Field names are camelCase, absent values are left out rather than written as <c>null</c>, and enums are camelCase strings.</para>
/// </remarks>
internal static class SessionsJson
{
    /// <summary>The <c>--registry</c> value, or the one it fell back to, is not a usable URL.</summary>
    public const string InvalidRegistry = "invalid_registry";

    /// <summary>The <c>--harness</c> id does not exist or does not keep sessions.</summary>
    public const string UnknownHarness = "unknown_harness";

    /// <summary>No stored sign-in for the registry.</summary>
    public const string NotSignedIn = "not_signed_in";

    /// <summary>The stored browser sign-in expired and could not be refreshed, or the credentials file could not be read; the message says why.</summary>
    public const string SessionExpired = "session_expired";

    /// <summary>The access token in use cannot be used: not a protostar access token at all, or one the registry refused (expired, revoked, unknown).</summary>
    public const string InvalidToken = "invalid_token";

    /// <summary>The registry could not be reached, or refused or failed the request.</summary>
    public const string RegistryUnreachable = "registry_unreachable";

    /// <summary>The registry speaks an API version this CLI does not.</summary>
    public const string RegistryIncompatible = "registry_incompatible";

    /// <summary>The registry is older than <see cref="Registry.MinimumRegistry.Version"/>, which this CLI needs (cli#372); nothing was written.</summary>
    public const string RegistryOutdated = "registry_outdated";

    /// <summary>The registry's certificate, or its key, is not one this machine trusts (ADR 0007); nothing was sent.</summary>
    public const string CertificateRefused = "certificate_refused";

    /// <summary>An access token in <c>PROTOSTAR_TOKEN</c> is used, so another cannot take its place: <c>setup --token</c> with it set.</summary>
    public const string AccessTokenInUse = "access_token_in_use";

    /// <summary>The access token in use is read-only, so there is no push.</summary>
    public const string ReadOnlyToken = "read_only_token";

    /// <summary>The cluster this machine keeps to cannot be used. Only a hook's push meets it, so no command prints it today.</summary>
    public const string NoCluster = "no_cluster";

    /// <summary>A command-line value is out of range or malformed, such as an MCP tool's <c>limit</c> or <c>push --as</c>'s new name.</summary>
    public const string InvalidArgument = "invalid_argument";

    /// <summary><c>sessions push</c> ran but some transcripts failed or were left part way; the records say which.</summary>
    public const string Incomplete = "incomplete";

    /// <summary><c>setup</c> had something to write, no one to ask and no <c>--yes</c>, so it wrote nothing after the sign-in (cli#352).</summary>
    public const string NeedsYes = "needs_yes";

    /// <summary>Stopped by Ctrl+C; what was not sent goes next time.</summary>
    public const string Interrupted = "interrupted";

    // The registry's options, but printing '+', '`', '<' and non-ASCII text as themselves: the output goes to a terminal or
    // a JSON parser, never into HTML, and "\u002B00:00" in every timestamp only makes it harder to read.
    private static readonly JsonSerializerOptions Output = new(TranscriptJson.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // What this process has printed, for EndOutput. One command runs per process; the MCP server never reaches EndOutput.
    private static bool _wroteOutput;
    private static JsonObject? _firstError;

    /// <summary>No transcript has the id given, and no session id starts with it.</summary>
    public const string NotFound = "not_found";

    /// <summary>More than one session id starts with the id given; the error's <c>candidates</c> lists them.</summary>
    public const string AmbiguousId = "ambiguous_id";

    /// <summary>The error code for a failure that stopped a command early, or <c>null</c> for none.</summary>
    public static string? Code(SessionSyncFailure failure) => failure switch
    {
        SessionSyncFailure.None => null,
        SessionSyncFailure.InvalidRegistry => InvalidRegistry,
        SessionSyncFailure.UnknownHarness => UnknownHarness,
        SessionSyncFailure.NotLoggedIn => NotSignedIn,
        SessionSyncFailure.SessionExpired => SessionExpired,
        SessionSyncFailure.Incompatible => RegistryIncompatible,
        SessionSyncFailure.ReadOnlyToken => ReadOnlyToken,
        SessionSyncFailure.NoCluster => NoCluster,
        _ => RegistryUnreachable,
    };

    /// <summary>Writes <paramref name="records"/> to standard output as one JSON array on one line.</summary>
    public static void WriteArray(IEnumerable<JsonNode> records) => Out(new JsonArray([.. records]));

    /// <summary>Ends a list the registry could not complete: the error object with this machine's records as <c>local</c> on standard output, and exit code 1.</summary>
    /// <remarks>
    /// A list command that cannot ask the registry still has what this machine holds. Printed as the usual array, a script
    /// that ignores the exit code took it for the whole list (cli#308), so on failure standard output is never an array:
    /// it is the error object, which parses as no list, with what was read here inside it.
    /// </remarks>
    public static int FailedList(string code, string message, IEnumerable<JsonNode> local)
    {
        Out(FailedListObject(code, message, local));
        return Error(code, message);
    }

    /// <summary>What <see cref="FailedList"/> prints on standard output: the error object, and <c>local</c> beside <c>error</c>.</summary>
    public static JsonObject FailedListObject(string code, string message, IEnumerable<JsonNode> local)
    {
        var failed = ErrorObject(code, message);
        failed["local"] = new JsonArray([.. local]);
        return failed;
    }

    /// <summary>Writes <paramref name="record"/> to standard output as one JSON object on one line, for a command that reports one thing.</summary>
    public static void WriteObject(JsonNode record) => Out(record);

    /// <summary>Records the run's error object and returns <paramref name="exitCode"/>.</summary>
    /// <param name="extra">More fields for the error object, such as the candidates for an ambiguous id; <c>null</c> for none.</param>
    /// <remarks>
    /// The first error object of the run is what <see cref="EndOutput"/> puts on standard output when nothing else went
    /// there. Until cli#337 every one was also written to standard error, so a script that merged the two read it twice.
    /// </remarks>
    public static int Error(string code, string message, int exitCode = 1, JsonObject? extra = null)
    {
        _firstError ??= ErrorObject(code, message, extra);
        return exitCode;
    }

    /// <summary>Writes the error object to standard output now, as one more line, and returns <paramref name="exitCode"/>.</summary>
    /// <remarks>
    /// For JSON Lines (<c>sessions show</c>), whose records stand once printed: a download that fails part way ends with the
    /// error object as its last line, where a script reading line by line meets it.
    /// </remarks>
    public static int ErrorLine(string code, string message, int exitCode = 1)
    {
        var error = ErrorObject(code, message);
        _firstError ??= error;
        Out(error);
        return exitCode;
    }

    /// <summary>Ends a <c>--json</c> run: when the command failed and printed nothing on standard output, prints its error object there.</summary>
    /// <remarks>
    /// Under <c>--json</c> every outcome is exactly one JSON value on standard output (cli#326): the command's documented
    /// shape when it has one to print, otherwise the error object, a refused command line included. It is done here, once,
    /// after the command, rather than in each failure path, because some
    /// commands print their own object for a failure (<c>setup</c>, <c>sync</c>, <c>update</c>) and then the error, and
    /// those must stay one value.
    /// </remarks>
    public static void EndOutput()
    {
        if (_wroteOutput || _firstError is not { } error)
            return;
        // What the line a terminal gets says (Waiting.PrintNextStep): every command calls a failed TLS handshake unreachable.
        if (RegistryEndpoint.Untrusted is { } untrusted && error["error"] is JsonObject details && (string?)details["code"] == RegistryUnreachable)
            details["message"] = $"{details["message"]} This machine does not trust the certificate of {TrustedKeys.Origin(untrusted)}.";
        Out(error);
    }

    // Every --json value on standard output goes through here, so EndOutput knows whether there was one.
    private static void Out(JsonNode node)
    {
        Console.Out.WriteLine(Serialize(node));
        _wroteOutput = true;
    }

    /// <summary>The error object, <c>{"error":{"code":...,"message":...}}</c>, with <paramref name="extra"/>'s fields added to <c>error</c>.</summary>
    /// <remarks>
    /// A sign-in that cannot be used is <see cref="SessionExpired"/> wherever it is found, but an access token has no session
    /// to expire: when <c>PROTOSTAR_TOKEN</c> holds no access token at all, or the access token in use (from the variable or
    /// stored by <c>auth login --token</c>) was refused, it is <see cref="InvalidToken"/> (cli#326), decided here once rather
    /// than in every service that looks a sign-in up.
    /// </remarks>
    public static JsonObject ErrorObject(string code, string message, JsonObject? extra = null)
    {
        if (code == SessionExpired && (EnvironmentToken.HoldsNoToken || AccessTokenCheck.Unusable))
            code = InvalidToken;
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        foreach (var (name, value) in extra ?? [])
            error[name] = value?.DeepClone();
        return new JsonObject { ["error"] = error };
    }

    /// <summary><paramref name="node"/> as one line of JSON, written as every <c>--json</c> output is.</summary>
    public static string Serialize(JsonNode node) => node.ToJsonString(Output);

    /// <summary>A <c>sessions list</c> row: the registry's record, and <c>pending</c> when not fully backed up.</summary>
    /// <remarks>
    /// <c>id</c> is the registry's id for the session (registry ADR 0009), first, and <c>key</c> the harness's key for it, as the
    /// registry names them; <c>id</c> is left out for a session the registry does not hold.
    /// </remarks>
    public static JsonNode ListRecord(ListedSession row)
    {
        var node = JsonSerializer.SerializeToNode(row.Session, TranscriptJson.Options)!.AsObject();
        if (node["id"] is { } id)
        {
            node.Remove("id");
            node.Insert(0, "id", id);
        }
        if (row.Pending is { } pending)
            node["pending"] = JsonSerializer.SerializeToNode(pending, TranscriptJson.Options);
        return node;
    }

    /// <summary>A <c>sessions status</c> row: one transcript on this machine and how much of it is backed up.</summary>
    public static JsonNode StatusRecord(TranscriptStatus t) => JsonSerializer.SerializeToNode(
        new StatusRow(
            t.Transcript.Key, t.Transcript.Harness, Kind(t.Transcript), t.Transcript.ParentKey, t.Transcript.Path,
            SessionsPresenter.State(t), t.SizeOnDisk, t.BytesBackedUp, t.BytesPending, t.LastModifiedAt, t.LastSyncedAt,
            t.BackupFailedAt, t.Verified),
        TranscriptJson.Options)!;

    /// <summary>A <c>sessions push</c> row: what one transcript's backup did.</summary>
    public static JsonNode PushRecord(TranscriptSyncOutcome t) => JsonSerializer.SerializeToNode(
        new PushRow(
            t.Transcript.Key, t.Transcript.Harness, Kind(t.Transcript), t.Transcript.ParentKey, t.Transcript.Path,
            t.Status, t.BytesUploaded, t.BytesPending, t.Rewritten, t.Message, t.Verified),
        TranscriptJson.Options)!;

    /// <summary>The first <c>sessions show</c> record: the session itself, and the skills and custom agents it used when the registry lists them.</summary>
    /// <remarks>
    /// <c>session</c> is the <c>sessions list</c> record. <c>skills</c> is left out when the registry cannot list them
    /// (it lacks <c>session-skills</c>, or the request failed); each has the registry's fields plus <c>installedHere</c>,
    /// which is left out for a skill not looked for (a plugin's). <c>agents</c> is the same for <c>session-agents</c>,
    /// with the registry's fields as they are: the user's own agents only, never built-in or plugin agent types.
    /// </remarks>
    public static JsonNode SessionRecord(RemoteTranscript session, IReadOnlyList<UsedSkill>? skills, IReadOnlyList<SessionAgent>? agents = null)
    {
        var record = new JsonObject
        {
            ["type"] = "session", ["transcriptId"] = session.Id?.ToString(), ["transcriptKey"] = session.Key, ["harness"] = session.Harness,
            ["session"] = ListRecord(new ListedSession(session, null)),
        };
        DropAbsentId(record);
        if (skills is not null)
            record["skills"] = new JsonArray([.. skills.Select(SkillRecord)]);
        if (agents is not null)
            record["agents"] = new JsonArray([.. agents.Select(a => JsonSerializer.SerializeToNode(a, TranscriptJson.Options))]);
        return record;
    }

    private static JsonNode SkillRecord(UsedSkill used)
    {
        var node = JsonSerializer.SerializeToNode(used.Skill, TranscriptJson.Options)!.AsObject();
        if (used.InstalledHere is { } installed)
            node["installedHere"] = installed;
        return node;
    }

    /// <summary>A <c>sessions show</c> record: one message of the conversation, or where a subagent starts or ends.</summary>
    /// <remarks>
    /// <c>type</c> is <c>prompt</c>, <c>reply</c>, <c>toolCall</c>, <c>toolResult</c>, <c>subagentStart</c> or
    /// <c>subagentEnd</c>; <c>transcriptId</c> is the registry's id for the session, or a subagent's for what ran inside it
    /// (left out when the registry gives none), and <c>transcriptKey</c> that transcript's harness key. A tool call's
    /// full <c>input</c> is included only with <paramref name="full"/>, as are tool results and subagents.
    /// </remarks>
    public static JsonNode ShowRecord(ShownEntry shown, string harness, bool full)
    {
        var record = new JsonObject
        {
            ["type"] = null, ["transcriptId"] = shown.TranscriptId?.ToString(), ["transcriptKey"] = shown.TranscriptKey, ["harness"] = harness,
        };
        DropAbsentId(record);
        if (shown.Entry.At is { } at)
            record["at"] = at;
        if (shown.Entry.Sidechain)
            record["sidechain"] = true;
        switch (shown.Entry)
        {
            case PromptEntry prompt:
                (record["type"], record["text"]) = ("prompt", prompt.Text);
                break;
            case ReplyEntry reply:
                (record["type"], record["text"]) = ("reply", reply.Text);
                break;
            case ToolCallEntry call:
                (record["type"], record["tool"], record["toolUseId"], record["summary"]) = ("toolCall", call.Name, call.Id, call.Summary);
                if (call.Subagent is { } subagent)
                {
                    if (subagent.AgentType is { } type)
                        record["agentType"] = type;
                    if (subagent.Description is { } description)
                        record["description"] = description;
                }
                if (full && call.Input.ValueKind != JsonValueKind.Undefined)
                    record["input"] = JsonNode.Parse(call.Input.GetRawText());
                break;
            case ToolResultEntry result:
                (record["type"], record["toolUseId"], record["text"], record["isError"]) = ("toolResult", result.ToolUseId, result.Text, result.IsError);
                if (result.AgentId is { } agentId)
                    record["agentId"] = agentId;
                break;
            case SubagentStartEntry start:
                (record["type"], record["linked"]) = ("subagentStart", start.Linked);
                if (start.AgentType is { } agentType)
                    record["agentType"] = agentType;
                if (start.Description is { } startDescription)
                    record["description"] = startDescription;
                break;
            case SubagentEndEntry:
                record["type"] = "subagentEnd";
                break;
        }

        return record;
    }

    // Absent values are left out, never null: a session the registry does not hold has no id.
    private static void DropAbsentId(JsonObject record)
    {
        if (record["transcriptId"] is null)
            record.Remove("transcriptId");
    }

    /// <summary>A candidate for an ambiguous id, as the <c>ambiguous_id</c> error lists it.</summary>
    public static JsonNode Candidate(RemoteTranscript t)
    {
        var node = new JsonObject { ["key"] = t.Key, ["harness"] = t.Harness };
        if (t.Id is { } id)
            node.Insert(0, "id", id);
        if (t.Title is { } title)
            node["title"] = title;
        if (t.LastActivityAt is { } at)
            node["lastActivityAt"] = at;
        return node;
    }

    private static string Kind(LocalTranscript transcript) => transcript.Kind == TranscriptKind.Session ? "session" : "subagent";

    private sealed record StatusRow(
        string Key, string Harness, string Kind, string? ParentKey, string Path, TranscriptState State, long Size, long BytesBackedUp,
        long BytesPending, DateTimeOffset LastModifiedAt, DateTimeOffset? LastBackedUpAt, DateTimeOffset? BackupFailedAt,
        VerifiedBackup? Verified);

    private sealed record PushRow(
        string Key, string Harness, string Kind, string? ParentKey, string Path, TranscriptSyncStatus Result, long BytesSent,
        long BytesPending, bool Rewritten, string? Message, VerifiedBackup? Verified);
}
