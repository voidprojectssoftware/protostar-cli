using System.Text.Json;
using Protostar.Cli.Agents;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Registry;
using Protostar.Cli.Skills;

namespace Protostar.Cli.Capture;

/// <summary>
/// Production <see cref="ICaptureService"/>: backs up a skill after the harness uses it, and the session
/// transcript as it grows.
/// </summary>
/// <remarks>
/// Acts on Claude Code's <c>PostToolUse</c> event for the <c>Skill</c> tool, whose payload carries
/// <c>tool_input.skill</c> (the skill name) and <c>cwd</c> (where project skills are found). Neither the input
/// (<c>skill</c>, <c>args</c>) nor the tool's response (<c>success</c>, <c>commandName</c>, <c>allowedTools</c>,
/// <c>model</c>, <c>status</c>) says whether the skill used was a global or a project skill, or gives its path,
/// and both can share a name. So the hook backs up every local skill of that name: the global one and the one
/// in <c>cwd</c>'s project, each as its own registry skill. The push goes through
/// <see cref="ISkillPushService"/>, whose ledger makes the one that did not change cost no network call, and makes a
/// copy the registry already refused as stale (changed here and in the registry) cost none either until it changes.
/// Plugin skills (<c>plugin:name</c>) are not local user skills and are ignored.
/// <c>Stop</c> and <c>SessionEnd</c> hand the session to <see cref="IBackgroundPush"/> and return at once.
/// <c>SessionEnd</c> also hashes the custom agents of the session's <c>cwd</c> (and the personal ones) against the agent
/// ledger in process (<see cref="IAgentPushService.Changed"/>), with no network call, and hands a detached
/// <c>agents push</c> the work only when one changed (ADR 0003). On a machine that keeps to a cluster, the
/// <see cref="ClusterFilter"/> both pushes are given decides what goes, and a session goes whatever the cluster.
/// <c>SessionEnd</c> likewise compares this machine's setup with the fingerprint of its last backup
/// (<see cref="IConfigurationService.Changed"/>) and starts a detached <c>configs push</c> only when it changed; no cluster
/// filters it. No new hook is installed: <c>SessionEnd</c> already is.
/// </remarks>
internal sealed class CaptureService : ICaptureService
{
    /// <summary>Minimum time between pushes of one session started by <c>Stop</c> hooks.</summary>
    /// <remarks>
    /// <c>Stop</c> fires once per reply. The push runs in the background, so the window costs the user no time
    /// either way; what it bounds is the work: at most two pushes a minute per session, each a process start and
    /// a few requests, however fast the replies come. 30 seconds is also the most of a live session a crash can
    /// lose beyond the reply in flight, which is a fair trade for a backup that is otherwise free. A normal end
    /// is covered by <c>SessionEnd</c>, which is never throttled.
    /// </remarks>
    internal static readonly TimeSpan StopThrottle = TimeSpan.FromSeconds(30);

    private readonly ISkillPushService _push;
    private readonly IBackgroundPush _background;
    private readonly IAgentPushService _agents;
    private readonly IClusterChoice _clusters;
    private readonly IConfigurationService _configuration;

    public CaptureService(ISkillPushService push, IBackgroundPush background, IAgentPushService agents, IClusterChoice clusters, IConfigurationService configuration)
    {
        _configuration = configuration;
        _push = push;
        _background = background;
        _agents = agents;
        _clusters = clusters;
    }

    /// <inheritdoc />
    public async Task<CaptureResult> HandleAsync(string hookEvent, string payload, CancellationToken cancellationToken)
    {
        if (hookEvent is "Stop" or "SessionEnd")
            return HandOffSession(hookEvent, payload);

        if (!string.Equals(hookEvent, "PostToolUse", StringComparison.Ordinal))
            return Ignore(null, $"{hookEvent} is not acted on yet.");

        if (!TryReadSkillUse(payload, out var skill, out var cwd))
            return Ignore(null, "Not a Skill tool use.");

        if (skill.Contains(':', StringComparison.Ordinal))
            return Ignore(skill, "Plugin skills are not backed up.");

        try
        {
            var request = new SkillPushRequest([skill], HarnessId: null, HarnessHome: null, ProjectStart: cwd, Registry: null, FromHook: true)
            {
                Cluster = _clusters.ForHook(registry: null),
            };
            var result = await _push.PushAsync(request, cancellationToken);
            return new CaptureResult(CaptureAction.SkillBackedUp, skill, result, null);
        }
        catch (OperationCanceledException)
        {
            return new CaptureResult(CaptureAction.Failed, skill, null, "Timed out backing up the skill.");
        }
        catch (RegistryRefusedException)
        {
            // A registry this protostar will not use: the hook stays quiet and does nothing; any command says why (cli#372, cli#394).
            return Ignore(skill, "This protostar will not use the registry (too old, or another API major), so nothing was backed up.");
        }
        catch (Exception ex)
        {
            // The hook must never fail the harness, whatever went wrong underneath.
            return new CaptureResult(CaptureAction.Failed, skill, null, ex.Message);
        }
    }

    // Hands the session named by the payload's transcript_path (and its subagents) to a detached push, so the
    // harness is not kept waiting for the upload. Stop fires after every reply, so it is throttled; SessionEnd
    // always runs, and also hands off changed agents and a changed setup.
    private CaptureResult HandOffSession(string hookEvent, string payload)
    {
        var agents = hookEvent == "SessionEnd" ? HandOffAgents(payload) : new HandOff(0, null);
        if (agents.Error is { } agentError)
            return new CaptureResult(CaptureAction.Failed, null, null, agentError);
        var setup = hookEvent == "SessionEnd" ? HandOffSetup() : new HandOff(0, null);
        if (setup.Error is { } setupError)
            return new CaptureResult(CaptureAction.Failed, null, null, setupError);

        if (ReadString(payload, "transcript_path") is not { } transcriptPath || !File.Exists(transcriptPath))
        {
            return agents.Started > 0 || setup.Started > 0
                ? new CaptureResult(CaptureAction.ChangesHandedOff, null, null, null, agents.Started) { SetupHandedOff = setup.Started > 0 }
                : Ignore(null, "No transcript to back up.");
        }

        try
        {
            // Only SessionEnd says the session ended; the child, not this hook, asks whether the registry can hear it.
            _background.Start(transcriptPath, hookEvent == "Stop" ? StopThrottle : null, sessionEnded: hookEvent == "SessionEnd");
            return new CaptureResult(CaptureAction.SessionHandedOff, null, null, null, agents.Started) { SetupHandedOff = setup.Started > 0 };
        }
        catch (Exception ex)
        {
            // Process start failures surface as several exception types; none may fail the harness.
            return new CaptureResult(CaptureAction.Failed, null, null, $"Could not start the session backup: {ex.Message}");
        }
    }

    // Hashes the session's agents against the ledger (no network) and starts a detached push when any changed.
    private HandOff HandOffAgents(string payload)
    {
        var cwd = ReadString(payload, "cwd") is { } dir && Directory.Exists(dir) ? dir : null;
        try
        {
            var cluster = _clusters.ForHook(registry: null);
            var changed = _agents.Changed(harnessHome: null, projectStart: cwd, registry: null)
                .Where(a => cluster?.LeavesAlone(LocalItem.Of(a)) != true).ToList();
            if (changed.Count == 0)
                return new HandOff(0, null);
            _background.StartAgents(cwd);
            return new HandOff(changed.Count, null);
        }
        catch (Exception ex)
        {
            // Unreadable files, a failed process start: none may fail the harness.
            return new HandOff(0, $"Could not start the agent backup: {ex.Message}");
        }
    }

    // Compares this machine's setup with the fingerprint of its last backup (no network) and starts a detached push when it
    // changed. No cluster is asked: a snapshot is this machine's own record, like its sessions (registry ADR 0004).
    private HandOff HandOffSetup()
    {
        try
        {
            if (!_configuration.Changed(registry: null, harnessHome: null))
                return new HandOff(0, null);
            _background.StartConfiguration();
            return new HandOff(1, null);
        }
        catch (Exception ex)
        {
            // An invalid registry URL, a failed process start: none may fail the harness.
            return new HandOff(0, $"Could not start the setup backup: {ex.Message}");
        }
    }

    private sealed record HandOff(int Started, string? Error);

    private static string? ReadString(string payload, string property)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Reads tool_name, tool_input.skill and cwd from a PostToolUse payload. Anything else is not a skill use.
    private static bool TryReadSkillUse(string payload, out string skill, out string? cwd)
    {
        skill = string.Empty;
        cwd = null;
        if (string.IsNullOrWhiteSpace(payload))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("tool_name", out var tool) || tool.ValueKind != JsonValueKind.String || tool.GetString() != "Skill" ||
                !root.TryGetProperty("tool_input", out var input) || input.ValueKind != JsonValueKind.Object ||
                !input.TryGetProperty("skill", out var name) || name.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(name.GetString()))
            {
                return false;
            }

            skill = name.GetString()!.Trim();
            if (root.TryGetProperty("cwd", out var dir) && dir.ValueKind == JsonValueKind.String && Directory.Exists(dir.GetString()))
                cwd = dir.GetString();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static CaptureResult Ignore(string? skill, string message) => new(CaptureAction.Ignored, skill, null, message);
}
