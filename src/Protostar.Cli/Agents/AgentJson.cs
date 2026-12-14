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
        AgentPullRunFailure.InvalidVersion => "invalid_version",
        AgentPullRunFailure.ReadOnlyToken => SessionsJson.ReadOnlyToken,
        _ => SessionsJson.RegistryUnreachable,
    };

    /// <summary>An agent compared with the registry.</summary>
    public static JsonNode CompareRecord(AgentComparison agent) => JsonSerializer.SerializeToNode(
        new Row(
            "agent", agent.Name, agent.Harness.Id, agent.Project is null ? "personal" : "project", agent.Project, agent.State,
            agent.Remote?.Version, agent.LocalVersion, agent.LocalPath, agent.Remote?.Path, agent.Remote?.Description, agent.Note),
        TranscriptJson.Options)!;

    /// <summary>An agent found on this machine, not compared with anything.</summary>
    public static JsonNode LocalRecord(DiscoveredAgent agent) => JsonSerializer.SerializeToNode(
        new Row(
            "agent", agent.Name!, null, agent.Scope == AgentScope.Personal ? "personal" : "project", null, null,
            null, null, agent.Path, agent.RelativePath, agent.Description, null),
        TranscriptJson.Options)!;

    private sealed record Row(
        string Type, string Name, string? Harness, string Scope, string? Project, AgentSyncState? State,
        int? RegistryVersion, int? LocalVersion, string? Path, string? File, string? Description, string? Note);
}
