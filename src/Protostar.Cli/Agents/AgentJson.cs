using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Agents;

/// <summary>The records <c>agents list</c> prints with <c>--json</c>, under the contract of <see cref="SessionsJson"/>.</summary>
/// <remarks>As for <see cref="Skills.SkillJson"/>: only a record compared with the registry carries <c>state</c> and the versions.</remarks>
internal static class AgentJson
{
    /// <summary>The error code for a failure that stopped <c>agents list</c>, or <c>null</c> for none.</summary>
    public static string? Code(AgentPullRunFailure failure) => failure switch
    {
        AgentPullRunFailure.None => null,
        AgentPullRunFailure.InvalidRegistry => SessionsJson.InvalidRegistry,
        AgentPullRunFailure.UnknownHarness or AgentPullRunFailure.Unsupported or AgentPullRunFailure.NoHarness => SessionsJson.UnknownHarness,
        AgentPullRunFailure.NotLoggedIn => SessionsJson.NotSignedIn,
        AgentPullRunFailure.SessionExpired => SessionsJson.SessionExpired,
        AgentPullRunFailure.Incompatible or AgentPullRunFailure.RegistryTooOld => SessionsJson.RegistryIncompatible,
        AgentPullRunFailure.AgentNotFound or AgentPullRunFailure.VersionNotFound => SessionsJson.NotFound,
        AgentPullRunFailure.Ambiguous => "ambiguous",
        AgentPullRunFailure.InvalidVersion => "invalid_version",
        AgentPullRunFailure.ReadOnlyToken => SessionsJson.ReadOnlyToken,
        _ => SessionsJson.RegistryUnreachable,
    };

    /// <summary>An agent compared with the registry.</summary>
    public static JsonNode CompareRecord(AgentComparison agent) => JsonSerializer.SerializeToNode(
        new Row(
            "agent", agent.Name, agent.Harness.Id, agent.Project is null ? "personal" : "project", agent.Project, agent.State,
            agent.Remote?.Version, agent.LocalVersion, agent.LocalPath, agent.Remote?.Path, agent.Remote?.Description, agent.Note, agent.Remote?.Id, agent.Remote?.Provenance),
        TranscriptJson.Options)!;

    /// <summary>An agent found on this machine, not compared with anything.</summary>
    public static JsonNode LocalRecord(DiscoveredAgent agent) => JsonSerializer.SerializeToNode(
        new Row(
            "agent", agent.Name!, null, agent.Scope == AgentScope.Personal ? "personal" : "project", null, null,
            null, null, agent.Path, agent.RelativePath, agent.Description, null, null, null),
        TranscriptJson.Options)!;

    /// <summary>The error code for a failure that stopped <c>agents push</c> before it sent anything, or <c>null</c> for none.</summary>
    public static string? Code(AgentPushRunFailure failure) => failure switch
    {
        AgentPushRunFailure.None => null,
        AgentPushRunFailure.InvalidRegistry => SessionsJson.InvalidRegistry,
        AgentPushRunFailure.UnknownHarness or AgentPushRunFailure.Unsupported => SessionsJson.UnknownHarness,
        AgentPushRunFailure.AgentNotFound => SessionsJson.NotFound,
        AgentPushRunFailure.NotLoggedIn => SessionsJson.NotSignedIn,
        AgentPushRunFailure.SessionExpired => SessionsJson.SessionExpired,
        AgentPushRunFailure.Incompatible => SessionsJson.RegistryIncompatible,
        AgentPushRunFailure.ReadOnlyToken => SessionsJson.ReadOnlyToken,
        AgentPushRunFailure.InvalidAs => SessionsJson.InvalidArgument,
        _ => SessionsJson.RegistryUnreachable,
    };

    /// <summary>An <c>agents push</c> record: one agent file on this machine and what the push did with it.</summary>
    public static JsonNode PushRecord(AgentPushEntry entry) => JsonSerializer.SerializeToNode(
        new PushRow(
            "agent", entry.Agent.Name, entry.Agent.Scope == AgentScope.Personal ? "personal" : "project", entry.Outcome.ProjectId, entry.Outcome.ProjectName,
            entry.Agent.Path, entry.Agent.RelativePath, entry.Outcome.Status, entry.Outcome.Version, entry.Outcome.RenamedTo, entry.Outcome.Message),
        TranscriptJson.Options)!;

    /// <summary>A pull record, as <c>sync --json</c> prints it: one registry agent and what the pull did on this machine.</summary>
    public static JsonNode PullRecord(AgentPullEntry entry) => JsonSerializer.SerializeToNode(
        new PullRow("agent", entry.Name, entry.Harness.Id, entry.Project, entry.Status, entry.Version, entry.Path, entry.Message, entry.Dismissed ? true : null),
        TranscriptJson.Options)!;

    private sealed record Row(
        string Type, string Name, string? Harness, string Scope, string? Project, AgentSyncState? State,
        int? RegistryVersion, int? LocalVersion, string? Path, string? File, string? Description, string? Note, Guid? Id, RegistryProvenance? Provenance);

    private sealed record PushRow(
        string Type, string? Name, string Scope, Guid? ProjectId, string? Project, string Path, string File, AgentPushStatus Result, int? Version,
        string? RenamedTo, string? Message);

    private sealed record PullRow(
        string Type, string Name, string Harness, string? Project, AgentPullStatus Result, int Version, string Path, string? Message, bool? Dismissed);
}
