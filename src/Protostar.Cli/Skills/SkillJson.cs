using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Skills;

/// <summary>The records <c>skills list</c> prints with <c>--json</c>, under the contract of <see cref="SessionsJson"/>.</summary>
/// <remarks>
/// A record compared with the registry carries <c>state</c> and the versions; one read from this machine alone
/// (<c>--local</c>, or the registry could not be asked) has neither, because nothing was compared.
/// </remarks>
internal static class SkillJson
{
    /// <summary>A named skill is not in the registry.</summary>
    public const string NotFound = SessionsJson.NotFound;

    /// <summary>The error code for a failure that stopped <c>skills list</c>, or <c>null</c> for none.</summary>
    public static string? Code(SkillPullRunFailure failure) => failure switch
    {
        SkillPullRunFailure.None => null,
        SkillPullRunFailure.InvalidRegistry => SessionsJson.InvalidRegistry,
        SkillPullRunFailure.UnknownHarness or SkillPullRunFailure.Unsupported or SkillPullRunFailure.NoHarness => SessionsJson.UnknownHarness,
        SkillPullRunFailure.NotLoggedIn => SessionsJson.NotSignedIn,
        SkillPullRunFailure.SessionExpired => SessionsJson.SessionExpired,
        SkillPullRunFailure.Incompatible => SessionsJson.RegistryIncompatible,
        SkillPullRunFailure.SkillNotFound or SkillPullRunFailure.VersionNotFound => NotFound,
        SkillPullRunFailure.InvalidVersion => "invalid_version",
        SkillPullRunFailure.Ambiguous => "ambiguous",
        SkillPullRunFailure.ReadOnlyToken => SessionsJson.ReadOnlyToken,
        _ => SessionsJson.RegistryUnreachable,
    };

    /// <summary>A skill compared with the registry.</summary>
    public static JsonNode CompareRecord(SkillComparison skill) => JsonSerializer.SerializeToNode(
        new Row(
            "skill", skill.Name, skill.Harness.Id, skill.Project is null ? "global" : "project", skill.Project, skill.State,
            skill.Remote?.Version, skill.LocalVersion, skill.LocalPath, skill.Remote?.Description, skill.Note, skill.Remote?.Id, skill.Remote?.Provenance),
        TranscriptJson.Options)!;

    /// <summary>A skill found on this machine, not compared with anything.</summary>
    public static JsonNode LocalRecord(DiscoveredSkill skill) => JsonSerializer.SerializeToNode(
        new Row(
            "skill", skill.Name, null, skill.Scope == SkillScope.Global ? "global" : "project", null, null,
            null, null, skill.Path, skill.Description, null, null, null),
        TranscriptJson.Options)!;

    /// <summary>The error code for a failure that stopped <c>skills push</c> before it sent anything, or <c>null</c> for none.</summary>
    public static string? Code(SkillPushRunFailure failure) => failure switch
    {
        SkillPushRunFailure.None => null,
        SkillPushRunFailure.InvalidRegistry => SessionsJson.InvalidRegistry,
        SkillPushRunFailure.UnknownHarness or SkillPushRunFailure.Unsupported => SessionsJson.UnknownHarness,
        SkillPushRunFailure.SkillNotFound => NotFound,
        SkillPushRunFailure.NotLoggedIn => SessionsJson.NotSignedIn,
        SkillPushRunFailure.SessionExpired => SessionsJson.SessionExpired,
        SkillPushRunFailure.Incompatible => SessionsJson.RegistryIncompatible,
        SkillPushRunFailure.ReadOnlyToken => SessionsJson.ReadOnlyToken,
        SkillPushRunFailure.NoCluster => SessionsJson.NoCluster,
        SkillPushRunFailure.InvalidAs => SessionsJson.InvalidArgument,
        _ => SessionsJson.RegistryUnreachable,
    };

    /// <summary>A <c>skills push</c> record: one skill on this machine and what the push did with it.</summary>
    public static JsonNode PushRecord(SkillPushEntry entry) => JsonSerializer.SerializeToNode(
        new PushRow(
            "skill", entry.Skill.Name, entry.Skill.Scope == SkillScope.Global ? "global" : "project", entry.Outcome.ProjectId, entry.Outcome.ProjectName,
            entry.Skill.Path, entry.Outcome.Status, entry.Outcome.Version, entry.Outcome.RenamedTo, entry.Outcome.Message),
        TranscriptJson.Options)!;

    /// <summary>A pull record, as <c>sync --json</c> prints it: one registry skill and what the pull did on this machine.</summary>
    public static JsonNode PullRecord(SkillPullEntry entry) => JsonSerializer.SerializeToNode(
        new PullRow("skill", entry.Name, entry.Harness.Id, entry.Project, entry.Status, entry.Version, entry.Path, entry.Message, entry.Dismissed ? true : null),
        TranscriptJson.Options)!;

    private sealed record Row(
        string Type, string Name, string? Harness, string Scope, string? Project, SkillSyncState? State,
        int? RegistryVersion, int? LocalVersion, string? Path, string? Description, string? Note, Guid? Id, RegistryProvenance? Provenance);

    private sealed record PushRow(
        string Type, string Name, string Scope, Guid? ProjectId, string? Project, string Path, SkillPushStatus Result, int? Version, string? RenamedTo,
        string? Message);

    private sealed record PullRow(
        string Type, string Name, string Harness, string? Project, SkillPullStatus Result, int Version, string Path, string? Message, bool? Dismissed);
}
