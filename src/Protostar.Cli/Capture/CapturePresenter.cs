using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Capture;

/// <summary>
/// The output of <c>protostar capture</c> and of the background session push it starts: one plain line, and exit code 0.
/// </summary>
/// <remarks>
/// For a successful hook Claude Code shows stdout in the transcript only, never to the model, so the
/// line is for a person reading the transcript. Plain text, not Spectre markup, because the harness
/// captures it raw. Failures that a person should act on (not signed in, refused) are also appended to
/// <c>~/.protostar/capture.log</c>, since the hook otherwise runs out of sight.
/// </remarks>
internal static class CapturePresenter
{
    /// <summary>Writes the line for <paramref name="result"/>, logs and records it, and returns 0.</summary>
    /// <param name="record">Receives the structured outcome (<see cref="CaptureRecords"/>) when there is one to keep.</param>
    public static int Render(string hookEvent, CaptureResult result, TextWriter output, Action<string> log, Action<CaptureRecord> record)
    {
        var line = Describe(hookEvent, result);
        output.WriteLine(line);

        // Expected at every hook with a read-only access token, so neither logged nor recorded as a failure.
        if (result.Push is { Failure: SkillPushRunFailure.ReadOnlyToken })
            return 0;
        if (NeedsAttention(result))
            log($"{DateTimeOffset.UtcNow:O} {line}");
        if (Record(result, line) is { } kept)
            record(kept);

        return 0;
    }

    /// <summary>Writes and logs the line for a hook whose input never finished arriving, and returns 0.</summary>
    /// <remarks>
    /// Logged, since a harness that holds stdin open is worth knowing about, but not recorded: with no payload it is not
    /// known whether the event was a skill use or a session to back up, so neither kind is marked as failing.
    /// </remarks>
    public static int RenderUnread(string hookEvent, TimeSpan waited, TextWriter output, Action<string> log)
    {
        var line = $"protostar capture ({hookEvent}): the hook's input did not end within {waited.TotalSeconds:0} seconds, so nothing was backed up.";
        output.WriteLine(line);
        log($"{DateTimeOffset.UtcNow:O} {line}");
        return 0;
    }

    // A skill backup's outcome, or a failure to start the session backup. Nothing for an ignored event, a session
    // handed off (its push keeps its own record), or a skill that is not local or not in this machine's cluster, since none
    // of them backed anything up.
    internal static CaptureRecord? Record(CaptureResult result, string line)
    {
        var now = DateTimeOffset.UtcNow;
        if (result.Action == CaptureAction.Failed)
            return new CaptureRecord(now, result.SkillName is null ? CaptureKind.Sessions : CaptureKind.Skills, false, null, 0,
                Reason: CaptureFailure.Other, Error: result.Message);
        if (result.Action != CaptureAction.SkillBackedUp || result.Push is not { } push || push.Failure == SkillPushRunFailure.SkillNotFound ||
            push is { Failure: SkillPushRunFailure.None, Entries.Count: 0 })
            return null;

        var registry = push.Registry?.GetLeftPart(UriPartial.Authority);
        return FailureOf(push) is { } reason
            ? new CaptureRecord(now, CaptureKind.Skills, false, registry, push.Entries.Count, Reason: reason, Error: ErrorText(line))
            : new CaptureRecord(now, CaptureKind.Skills, true, registry, push.Entries.Count,
                Note: push.Entries.Any(e => e.Outcome is { Status: SkillPushStatus.Created, LeftProject: not null } or { Status: SkillPushStatus.OffDefaultBranch }) ? ErrorText(line) : null);
    }

    /// <summary>Records a skill push the user ran (<c>skills push</c>, <c>skills create</c>) when it left nothing failed, so <c>status</c> sees it.</summary>
    /// <remarks>
    /// Without it, <c>status</c> said no skill backup was recorded right after <c>skills create</c> backed one up (cli#259), as
    /// agents once did (cli#143). As for agents, a run that did not work records nothing: the hook's records report failures.
    /// What the push said is on the screen, so the record carries no note.
    /// </remarks>
    public static void RecordSettled(SkillPushRunResult result, Action<CaptureRecord> record)
    {
        if (result.Entries.Count > 0 && FailureOf(result) is null)
            record(new CaptureRecord(DateTimeOffset.UtcNow, CaptureKind.Skills, true, result.Registry?.GetLeftPart(UriPartial.Authority), result.Entries.Count, FromCommand: true));
    }

    /// <summary>Records a memory push the user ran (<c>memories push</c>, <c>setup</c>, <c>sync</c>) when it left nothing failed, so <c>status</c> sees it.</summary>
    /// <remarks>As for skills (cli#307): a run that did not work, or found no memory to back up, records nothing.</remarks>
    public static void RecordSettled(MemoryPushResult result, Action<CaptureRecord> record)
    {
        if (Record(result, "protostar memories push: ") is { Ok: true } settled)
            record(settled with { FromCommand = true });
    }

    /// <summary>Records a backup of this machine's setup the user ran (<c>configs push</c>, <c>setup</c>) when it worked, so <c>status</c> sees it.</summary>
    /// <remarks>
    /// Without it, <c>status</c> said "Setup: no backup recorded yet" seconds after setup said it backed the setup up (cli#307).
    /// A setup already backed up counts too: the registry has it. A run that did not work records nothing.
    /// </remarks>
    public static void RecordSettled(ConfigRun<ConfigPush> run, Action<CaptureRecord> record)
    {
        if (run is { Ok: true, Value: { } push })
            record(new CaptureRecord(DateTimeOffset.UtcNow, CaptureKind.Configuration, true, run.Registry?.GetLeftPart(UriPartial.Authority), push.Entries, FromCommand: true));
    }

    /// <summary>Records a session backup the user ran (<c>sessions push</c>, <c>setup</c>) when it left nothing failed, so <c>status</c> sees it.</summary>
    /// <remarks>As for skills (cli#307): a run that did not work, or tried nothing, records nothing.</remarks>
    public static void RecordSettled(SessionSyncResult result, Action<CaptureRecord> record)
    {
        if (Record(result, "protostar sessions push: ") is { Ok: true } settled)
            record(settled with { FromCommand = true });
    }

    // Why a skill push counts as a failed backup; null when it does not.
    private static CaptureFailure? FailureOf(SkillPushRunResult push) => push.Failure switch
    {
        SkillPushRunFailure.None => push.Entries.Any(e => e.Outcome.Status is SkillPushStatus.Failed) ? CaptureFailure.Other
            : push.Entries.Any(e => e.Outcome.Status is SkillPushStatus.Refused or SkillPushStatus.Conflict or SkillPushStatus.Stale or SkillPushStatus.Removed)
                ? CaptureFailure.Refused
                : null,
        SkillPushRunFailure.NotLoggedIn => CaptureFailure.NotSignedIn,
        SkillPushRunFailure.SessionExpired => CaptureFailure.SessionExpired,
        SkillPushRunFailure.RegistryUnreachable => CaptureFailure.RegistryUnreachable,
        SkillPushRunFailure.Incompatible => CaptureFailure.Incompatible,
        SkillPushRunFailure.NoCluster => CaptureFailure.NoCluster,
        _ => CaptureFailure.Other,
    };

    // The human line without its "protostar capture (Event): " prefix, so status can quote it as the error or note.
    private static string ErrorText(string line) => line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..];

    internal static string Describe(string hookEvent, CaptureResult result)
    {
        var prefix = $"protostar capture ({hookEvent})";
        if (result.Action == CaptureAction.Ignored)
            return $"{prefix}: nothing to do.";
        if (result.Action is CaptureAction.SessionHandedOff or CaptureAction.ChangesHandedOff)
        {
            string[] parts =
            [
                .. result.Action == CaptureAction.SessionHandedOff ? ["the session"] : Array.Empty<string>(),
                .. result.AgentsHandedOff > 0 ? [SessionsPresenter.Count(result.AgentsHandedOff, "changed agent")] : Array.Empty<string>(),
                .. result.SetupHandedOff ? ["this machine's changed setup"] : Array.Empty<string>(),
            ];
            var what = parts.Length == 1 ? parts[0] : $"{string.Join(", ", parts[..^1])} and {parts[^1]}";
            return $"{prefix}: backing up {what} in the background.";
        }
        if (result.Action == CaptureAction.Failed && result.SkillName is null)
            return $"{prefix}: {result.Message}";
        if (result.Action == CaptureAction.Failed || result.Push is null)
            return $"{prefix}: could not back up skill '{result.SkillName}': {result.Message}";

        var push = result.Push;
        if (push.Failure != SkillPushRunFailure.None)
        {
            return push.Failure == SkillPushRunFailure.SkillNotFound
                ? $"{prefix}: skill '{result.SkillName}' is not a local skill; not backed up."
                : $"{prefix}: could not back up skill '{result.SkillName}': {Reason(push)}";
        }

        // A global and a project skill can share the used name, and both are backed up (see CaptureService).
        if (push.Entries.Count > 1)
            return $"{prefix}: skill '{result.SkillName}': {string.Join("; ", push.Entries.Select(DescribeScoped))}." + (push.Warning is { } both ? $" {both}" : "");

        var outcome = push.Entries.FirstOrDefault()?.Outcome;
        var line = outcome?.Status switch
        {
            SkillPushStatus.Created when outcome.LeftProject is not null =>
                $"{prefix}: backed up skill '{result.SkillName}' as v{outcome.Version} {LeftProjectNote(outcome)}",
            SkillPushStatus.Created => $"{prefix}: backed up skill '{result.SkillName}' as v{outcome.Version}.",
            SkillPushStatus.Unchanged => $"{prefix}: skill '{result.SkillName}' unchanged.",
            SkillPushStatus.Stale => $"{prefix}: skill '{result.SkillName}' not backed up: {outcome.Message} Run `protostar skills list` to choose which to keep.",
            null => $"{prefix}: nothing to do.",
            _ => $"{prefix}: skill '{result.SkillName}' not backed up: {outcome.Message}",
        };

        // The default branch could not be told (cli#78), or the registry lacks stale protection: said after what happened.
        return push.Warning is { } warning ? $"{line} {warning}" : line;
    }

    // "personal backed up as v2", "project (github.com/acme/a) unchanged", or why one was not backed up.
    private static string DescribeScoped(SkillPushEntry entry)
    {
        var scope = entry.Outcome.ProjectName is { } project ? $"project ({project})" : SkillsPresenter.ScopeWord(entry.Skill.Scope);
        return entry.Outcome.Status switch
        {
            SkillPushStatus.Created when entry.Outcome.LeftProject is not null =>
                $"{scope} backed up as v{entry.Outcome.Version} {LeftProjectNote(entry.Outcome).TrimEnd('.')}",
            SkillPushStatus.Created => $"{scope} backed up as v{entry.Outcome.Version}",
            SkillPushStatus.Unchanged => $"{scope} unchanged",
            _ => $"{scope} at {entry.Skill.Path} not backed up: {entry.Outcome.Message}",
        };
    }

    // The hook resolves nothing, so the project's name is the one the push's answer carried.
    private static string LeftProjectNote(SkillPushOutcome outcome) =>
        $"in project {outcome.ProjectName ?? outcome.ProjectId?.ToString()}, this folder's project. It last synced as a skill of another project, " +
        "which this folder is no longer in, and has changed here since, so it now belongs to this folder's project. `protostar skills list` shows both.";

    /// <summary>Writes the line for the background agent push a <c>SessionEnd</c> started, logs it when it needs attention, records it, and returns 0.</summary>
    /// <remarks>A refusal answered from the ledger (<see cref="Registry.AgentPushOutcome.Remembered"/>) is not logged again.</remarks>
    public static int RenderBackgroundAgentPush(AgentPushRunResult result, TextWriter output, Action<string> log, Action<CaptureRecord> record)
    {
        var line = $"protostar agents push (background): {DescribeAgents(result)}";
        output.WriteLine(line);
        if (result.Failure == AgentPushRunFailure.ReadOnlyToken)
            return 0;

        var attention = result.Failure != AgentPushRunFailure.None ||
            result.Entries.Any(e => e.Outcome.Status is AgentPushStatus.Failed ||
                                    e.Outcome is { Status: AgentPushStatus.Refused or AgentPushStatus.Conflict or AgentPushStatus.Stale or AgentPushStatus.Removed, Remembered: false } ||
                                    e.Outcome is { Status: AgentPushStatus.Created, LeftProject: not null } ||
                                    e.Outcome.Status == AgentPushStatus.OffDefaultBranch) ||
            result.Warning is not null;
        if (attention)
            log($"{DateTimeOffset.UtcNow:O} {line}");
        // Every changed agent was outside the cluster this machine keeps to, so nothing was backed up and nothing failed.
        if (result is not { Failure: AgentPushRunFailure.None, Entries.Count: 0 })
            record(Record(result, line));
        return 0;
    }

    /// <summary>The capture record of an agent push run, from the hook or the command.</summary>
    /// <remarks>
    /// <para>
    /// A run fails when it stopped early, when an upload failed, or when it met a refusal for the first time: a decision only
    /// the user can make, which <c>status</c> reports until a later run works. A refusal answered from the ledger
    /// (<see cref="AgentPushOutcome.Remembered"/>) was already recorded as a failure when it was new, so it does not fail a
    /// run that backed something else up (cli#143): that run is a success whose note names the copies still not backed up, as
    /// does one that settled named agents while <see cref="AgentPushRunResult.StillRefused"/> lists others.
    /// </para>
    /// <para>The note also carries a copy filed in a project other than the one it last synced in, as before.</para>
    /// </remarks>
    internal static CaptureRecord Record(AgentPushRunResult result, string line)
    {
        var now = DateTimeOffset.UtcNow;
        var registry = result.Registry?.GetLeftPart(UriPartial.Authority);
        CaptureFailure? reason = result.Failure switch
        {
            AgentPushRunFailure.None => result.Entries.Any(e => e.Outcome.Status is AgentPushStatus.Failed) ? CaptureFailure.Other
                : result.Entries.Any(e => e.Outcome is { Remembered: false, Status: AgentPushStatus.Refused or AgentPushStatus.Conflict or AgentPushStatus.Stale or AgentPushStatus.Removed })
                    ? CaptureFailure.Refused
                    : null,
            AgentPushRunFailure.NotLoggedIn => CaptureFailure.NotSignedIn,
            AgentPushRunFailure.SessionExpired => CaptureFailure.SessionExpired,
            AgentPushRunFailure.RegistryUnreachable => CaptureFailure.RegistryUnreachable,
            AgentPushRunFailure.Incompatible => CaptureFailure.Incompatible,
            AgentPushRunFailure.NoCluster => CaptureFailure.NoCluster,
            _ => CaptureFailure.Other,
        };
        if (reason is not null)
            return new CaptureRecord(now, CaptureKind.Agents, false, registry, result.Entries.Count, Reason: reason, Error: ErrorText(line));

        var stuck = result.Entries
            .Where(e => e.Outcome is { Remembered: true, Status: not AgentPushStatus.Skipped })
            .Select(e => e.Agent)
            .Concat(result.StillRefused)
            .Select(a => $"'{a.Name ?? a.RelativePath}' ({a.Path})")
            .ToList();
        var notes = new List<string>();
        if (result.Entries.Any(e => e.Outcome is { Status: AgentPushStatus.Created, LeftProject: not null }))
            notes.Add(ErrorText(line));
        if (stuck.Count > 0)
            notes.Add($"Still not backed up, refused earlier and not sent again until changed: {string.Join(", ", stuck)}. `protostar agents push` says why and what to do.");
        return new CaptureRecord(now, CaptureKind.Agents, true, registry, result.Entries.Count, Note: notes.Count == 0 ? null : string.Join(" ", notes));
    }

    /// <summary>Records an agent push the user ran (the command or setup) when it left nothing failed, so <c>status</c> sees the settlement.</summary>
    /// <remarks>
    /// Agent backups otherwise heal only when a later <c>SessionEnd</c> finds a changed agent, so a refusal settled by hand
    /// (<c>agents push NAME --force</c>) left <c>status</c> failing for good (cli#143). A run that did not work records nothing:
    /// a push run offline, say, is no news about backups, and the hook's records stay the ones that report failures.
    /// </remarks>
    public static void RecordSettled(AgentPushRunResult result, Action<CaptureRecord> record)
    {
        if (result.Entries.Count > 0 && Record(result, $"protostar agents push: {DescribeAgents(result)}") is { Ok: true } settled)
            record(settled with { FromCommand = true });
    }

    // The background push names the project the registry filed the agent in, from the push's answer (as for skills).
    private static string LeftProjectNote(AgentPushOutcome outcome) =>
        $"in project {outcome.ProjectName ?? outcome.ProjectId?.ToString()}, this folder's project. It last synced as an agent of another project, " +
        "which this folder is no longer in, and has changed here since, so it now belongs to this folder's project. `protostar agents list` shows both";

    // "agent 'reviewer' backed up as v3; agent 'linter' not backed up: ...", or why the run stopped.
    internal static string DescribeAgents(AgentPushRunResult result)
    {
        if (AgentPushPresenter.FailureMessage(result, null) is { } failure)
            return $"agents not backed up: {failure}";

        // An identical duplicate the ledger already answered for loses nothing, so it is not news at every SessionEnd.
        var changed = result.Entries.Where(e => e.Outcome.Status != AgentPushStatus.Unchanged && e.Outcome is not { Status: AgentPushStatus.Skipped, Remembered: true }).ToList();
        var warning = result.Warning is { } said ? $" {said}" : "";
        if (changed.Count == 0)
            return "agents already backed up." + warning;
        // Each part loses its own closing period, so the joined line never ends in two (cli#143).
        return string.Join("; ", changed.Select(e => (e.Outcome.Status switch
        {
            AgentPushStatus.Created when e.Outcome.LeftProject is not null =>
                $"agent '{e.Agent.Name}' backed up as v{e.Outcome.Version} {LeftProjectNote(e.Outcome)}",
            AgentPushStatus.Created => $"agent '{e.Agent.Name}' backed up as v{e.Outcome.Version}",
            AgentPushStatus.Stale => $"agent '{e.Agent.Name}' not backed up: {e.Outcome.Message} Run {ShellWord.Inline($"protostar agents push {e.Agent.Name}")} to choose which to keep",
            AgentPushStatus.Conflict or AgentPushStatus.Skipped => $"agent '{e.Agent.Name}' at {e.Agent.RelativePath} not backed up: {e.Outcome.Message}",
            _ => $"agent '{e.Agent.Name ?? e.Agent.RelativePath}' not backed up: {e.Outcome.Message}",
        }).TrimEnd('.'))) + "." + warning;
    }

    /// <summary>Writes the line for the background setup push a <c>SessionEnd</c> started, logs it when it failed, records it, and returns 0.</summary>
    /// <remarks>A read-only access token is how this machine was meant to work, so it is neither logged nor recorded.</remarks>
    public static int RenderBackgroundConfigPush(ConfigRun<ConfigPush> run, IHarnessCatalog catalog, TextWriter output, Action<string> log, Action<CaptureRecord> record)
    {
        var line = $"protostar configs push (background): {DescribeSetup(run, catalog)}";
        output.WriteLine(line);
        if (run.Failure == SessionSyncFailure.ReadOnlyToken)
            return 0;

        var registry = run.Registry?.GetLeftPart(UriPartial.Authority);
        if (!run.Ok)
        {
            log($"{DateTimeOffset.UtcNow:O} {line}");
            record(new CaptureRecord(DateTimeOffset.UtcNow, CaptureKind.Configuration, false, registry, 0,
                Reason: run.Refusal is not null ? CaptureFailure.Refused : Reason(run.Failure), Error: ErrorText(line)));
            return 0;
        }

        var push = run.Value!;
        record(new CaptureRecord(DateTimeOffset.UtcNow, CaptureKind.Configuration, true, registry, push.Entries,
            Note: push.Skipped.Count > 0 ? ErrorText(line) : null));
        return 0;
    }

    // What the setup push did, or why it did not, in one sentence or two; never a value, only entry names and folders.
    internal static string DescribeSetup(ConfigRun<ConfigPush> run, IHarnessCatalog catalog)
    {
        if (!run.Ok)
        {
            var why = run.Refusal is { Secrets: { Count: > 0 } secrets }
                ? $"the registry found values it never stores, in {string.Join(", ", secrets.Select(x => $"{x.Key} ({x.Type})"))}. Move each into an environment variable the setting or script reads, or run `protostar update`."
                : run.Refusal?.Title ?? SessionsPresenter.FailureMessage(run.Failure, run.Detail, run.Registry, catalog);
            return $"setup not backed up: {why}";
        }

        var push = run.Value!;
        var line = push is { Sent: true, Created: true }
            ? $"backed up this machine's setup as version {push.Version}."
            : $"this machine's setup is already backed up as version {push.Version}.";
        return push.Skipped.Count == 0 ? line
            : line + " Not backed up: the MCP servers of " + string.Join("; ", push.Skipped.Select(f => $"{f.Folder} ({string.Join(", ", f.Servers)}), because {f.Reason}")) + ".";
    }

    /// <summary>Writes the line for a background session push, logs it when it needs attention, and returns 0.</summary>
    /// <remarks>
    /// The push was started by a hook and nobody sees its output, so the line goes to the log when something is
    /// wrong. Exit code 0 whatever happened: the hook that started it has long since returned.
    /// </remarks>
    public static int RenderBackgroundPush(SessionSyncResult result, TextWriter output, Action<string> log, Action<CaptureRecord> record)
    {
        var line = $"protostar sessions push (background): {DescribeSessions(result)}{DescribeRetries(result.Retried)}";
        output.WriteLine(line);
        if (result.Failure == SessionSyncFailure.ReadOnlyToken)
            return 0;

        if (result.Failure != SessionSyncFailure.None ||
            result.Transcripts.Concat(result.Retried ?? []).Any(t => t.Status == TranscriptSyncStatus.Failed))
            log($"{DateTimeOffset.UtcNow:O} {line}");
        if (Record(result, line) is { } kept)
            record(kept);

        return 0;
    }

    // Nothing when every transcript was skipped (throttled, or another push has it) and no earlier session was
    // retried: such a run tried nothing, so it says nothing about whether backups work.
    internal static CaptureRecord? Record(SessionSyncResult result, string line)
    {
        var now = DateTimeOffset.UtcNow;
        var registry = result.Registry?.GetLeftPart(UriPartial.Authority);
        var handled = result.Transcripts.Concat(result.Retried ?? []).ToList();
        var bytes = handled.Sum(t => t.BytesUploaded);
        var error = ErrorText(line);
        if (result.Failure != SessionSyncFailure.None)
            return new CaptureRecord(now, CaptureKind.Sessions, false, registry, 0, 0, Reason(result.Failure), error);
        if (handled.Any(t => t.Status == TranscriptSyncStatus.Failed))
            return new CaptureRecord(now, CaptureKind.Sessions, false, registry, handled.Count, bytes, CaptureFailure.Other, error);
        return handled.All(t => t.Status == TranscriptSyncStatus.Skipped)
            ? null
            : new CaptureRecord(now, CaptureKind.Sessions, true, registry, handled.Count, bytes);
    }

    private static CaptureFailure Reason(SessionSyncFailure failure) => failure switch
    {
        SessionSyncFailure.NotLoggedIn => CaptureFailure.NotSignedIn,
        SessionSyncFailure.SessionExpired => CaptureFailure.SessionExpired,
        SessionSyncFailure.RegistryUnreachable => CaptureFailure.RegistryUnreachable,
        SessionSyncFailure.Incompatible => CaptureFailure.Incompatible,
        SessionSyncFailure.NoCluster => CaptureFailure.NoCluster,
        _ => CaptureFailure.Other,
    };

    /// <summary>Reports what a hook's background push did with its session's project memory; logs only failures, and never contents.</summary>
    public static void RenderBackgroundMemoryPush(MemoryPushResult result, TextWriter output, Action<string> log, Action<CaptureRecord> record)
    {
        var line = "protostar memories push (background): " + (result.Failure != SessionSyncFailure.None
            ? $"memory not backed up: {result.Detail ?? MemoryFailure(result.Failure)}"
            : result.Folders.FirstOrDefault(f => f.Error is not null) is { } failed
                ? $"memory of {failed.Directory} not backed up: {failed.Error}"
                : $"{result.Folders.Sum(f => f.Uploaded)} memory files backed up, {result.Folders.Sum(f => f.Deleted)} deletions recorded.");
        output.WriteLine(line);
        if (result.Failure == SessionSyncFailure.ReadOnlyToken)
            return;
        if (!result.Complete)
            log($"{DateTimeOffset.UtcNow:O} {line}");
        if (Record(result, line) is { } kept)
            record(kept);
    }

    private static string MemoryFailure(SessionSyncFailure failure) => failure switch
    {
        SessionSyncFailure.NotLoggedIn => "not signed in. Run `protostar auth login`.",
        SessionSyncFailure.SessionExpired => "the session expired. Run `protostar auth login`.",
        SessionSyncFailure.RegistryUnreachable => "the registry could not be reached. The next hook backup that reaches it tries again.",
        SessionSyncFailure.ReadOnlyToken => AccessTokenPresenter.ReadOnly,
        _ => failure.ToString(),
    };

    // Nothing when the session's project keeps no memory: there was nothing to back up.
    internal static CaptureRecord? Record(MemoryPushResult result, string line)
    {
        var now = DateTimeOffset.UtcNow;
        var registry = result.Registry?.GetLeftPart(UriPartial.Authority);
        var uploaded = result.Folders.Sum(f => f.Uploaded);
        if (result.Failure != SessionSyncFailure.None)
            return new CaptureRecord(now, CaptureKind.Memory, false, registry, 0, Reason: Reason(result.Failure), Error: ErrorText(line));
        if (!result.Complete)
            return new CaptureRecord(now, CaptureKind.Memory, false, registry, uploaded, Reason: CaptureFailure.Other, Error: ErrorText(line));
        return result.Folders.Count == 0 ? null : new CaptureRecord(now, CaptureKind.Memory, true, registry, uploaded);
    }

    internal static string DescribeSessions(SessionSyncResult sync)
    {
        if (sync.Failure != SessionSyncFailure.None)
        {
            return sync.Failure switch
            {
                SessionSyncFailure.NotLoggedIn => "session not backed up: not signed in. Run `protostar auth login`.",
                SessionSyncFailure.SessionExpired when sync.Detail is { } problem => $"session not backed up: {problem}",
                SessionSyncFailure.ReadOnlyToken => $"session not backed up: {AccessTokenPresenter.ReadOnly}",
                SessionSyncFailure.SessionExpired => "session not backed up: the session expired. Run `protostar auth login`.",
                SessionSyncFailure.RegistryUnreachable => "session not backed up: the registry could not be reached. The next hook backup that reaches it retries this session, or run `protostar sessions push`.",
                _ => $"session not backed up: {sync.Detail ?? sync.Failure.ToString()}",
            };
        }

        var sent = sync.Transcripts.Sum(t => t.BytesUploaded);
        var failed = sync.Transcripts.FirstOrDefault(t => t.Status == TranscriptSyncStatus.Failed);
        if (failed is not null)
            return $"session not fully backed up: {failed.Message}";
        if (sync.Transcripts.Any(t => t.Status is TranscriptSyncStatus.Partial))
            return $"backed up {SessionsPresenter.Bytes(sent)} of the session; the rest goes next time.";
        if (sync.Transcripts.FirstOrDefault(t => t.Status is TranscriptSyncStatus.Skipped) is { } skipped)
            return sent > 0
                ? $"backed up {SessionsPresenter.Bytes(sent)} of the session; {SessionsPresenter.Bytes(skipped.BytesPending)} waits: {skipped.Message}"
                : $"{SessionsPresenter.Bytes(skipped.BytesPending)} of the session not backed up yet: {skipped.Message}";
        return sent > 0 ? $"backed up {SessionsPresenter.Bytes(sent)} of the session." : "session already backed up.";
    }

    // What the push did for earlier sessions whose backup failed, counted per session, subagents with their session.
    internal static string DescribeRetries(IReadOnlyList<TranscriptSyncOutcome>? retried)
    {
        if (retried is null || retried.Count == 0)
            return string.Empty;

        var sessions = retried.GroupBy(o => (o.Transcript.Harness, o.Transcript.ParentKey ?? o.Transcript.Key)).ToList();
        var backedUp = sessions.Count(g => g.All(o => o.Status is TranscriptSyncStatus.UpToDate or TranscriptSyncStatus.Uploaded));
        var failed = sessions.Count(g => g.Any(o => o.Status == TranscriptSyncStatus.Failed));
        var waiting = sessions.Count - backedUp - failed;
        var line = $" Retried {SessionsPresenter.Count(sessions.Count, "earlier session")} whose backup had failed: {backedUp} backed up";
        if (failed > 0)
            line += $", {failed} failed again (retried later)";
        if (waiting > 0)
            line += $", {waiting} left to another push";
        return line + ".";
    }

    private static string Reason(SkillPushRunResult push) => push.Failure switch
    {
        SkillPushRunFailure.NotLoggedIn => "not signed in. Run `protostar auth login`.",
        SkillPushRunFailure.SessionExpired => push.Detail ?? "the session expired. Run `protostar auth login`.",
        SkillPushRunFailure.RegistryUnreachable => $"the registry at {push.Registry?.GetLeftPart(UriPartial.Authority)} is unreachable.",
        _ => $"{push.Detail ?? push.Failure.ToString()}",
    };

    // Worth a log line: anything other than success, ignore, or "not a local skill", and a success that filed the skill in a
    // project other than the one its copy last synced in (cli#129), since the hook's own line is out of sight. A stale
    // refusal, or one as a copy of a skill removed from the registry, is logged once: later uses of the same content are
    // answered from the ledger (Remembered) and not logged again. A changed project skill held back because its checkout is
    // off the default branch, or pushed from a repo whose default branch could not be told (cli#78), is logged on each use.
    private static bool NeedsAttention(CaptureResult result) =>
        result.Action == CaptureAction.Failed ||
        (result.Push is { } push &&
         (push.Failure is not (SkillPushRunFailure.None or SkillPushRunFailure.SkillNotFound) ||
          push.Entries.Any(e => e.Outcome.Status is SkillPushStatus.Refused or SkillPushStatus.Failed or SkillPushStatus.Conflict ||
                                e.Outcome is { Status: SkillPushStatus.Stale or SkillPushStatus.Removed, Remembered: false } ||
                                e.Outcome is { Status: SkillPushStatus.Created, LeftProject: not null } ||
                                e.Outcome.Status == SkillPushStatus.OffDefaultBranch) ||
          push.Warning is not null));
}
