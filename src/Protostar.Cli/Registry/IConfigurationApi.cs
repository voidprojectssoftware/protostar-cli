using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Protostar.Cli.Registry;

/// <summary>The registry's machine snapshots API (<c>/v1/snapshots</c>, capability <c>config-snapshots</c>).</summary>
internal interface IConfigurationApi
{
    /// <summary>Sends <paramref name="document"/> as the snapshot of <paramref name="machineId"/>.</summary>
    Task<ConfigReply<SnapshotPushed>> PushSnapshotAsync(Uri registry, string accessToken, Guid machineId, JsonObject document, CancellationToken cancellationToken);

    /// <summary>Every snapshot of the caller's machines.</summary>
    Task<ConfigReply<IReadOnlyList<RemoteSnapshot>>> ListSnapshotsAsync(Uri registry, string accessToken, CancellationToken cancellationToken);

    /// <summary>One version of a machine's snapshot, redacted, as people and agents read it; <paramref name="version"/> <c>null</c> for the current one.</summary>
    Task<ConfigReply<SnapshotContent>> GetSnapshotAsync(Uri registry, string accessToken, Guid machineId, int? version, CancellationToken cancellationToken);

    /// <summary>Deletes a machine's snapshot with its history.</summary>
    Task<ConfigReply<bool>> DeleteSnapshotAsync(Uri registry, string accessToken, Guid machineId, CancellationToken cancellationToken);
}

/// <summary>A registry answer: the value, or the refusal, or neither when the registry could not be reached.</summary>
internal sealed record ConfigReply<T>(T? Value, ConfigRefusal? Refusal, bool Ok);

/// <summary>Why the registry refused a configuration request.</summary>
/// <param name="Type">The problem type, when the registry gave one.</param>
/// <param name="Title">What it said.</param>
/// <param name="Secrets">For <see cref="Secret"/>, each entry and pattern type the registry would not store.</param>
internal sealed record ConfigRefusal(string? Type, string Title, IReadOnlyList<RefusedSecret>? Secrets = null)
{
    public const string Secret = "https://protostar.dev/problems/configuration-secret";
    public const string UnknownSnapshot = "https://protostar.dev/problems/unknown-snapshot";
    public const string UnknownMachine = "https://protostar.dev/problems/unknown-machine";
}

/// <summary>One value the registry refused to store: the entry key and the pattern type, never the value.</summary>
internal sealed record RefusedSecret([property: JsonPropertyName("key")] string Key, [property: JsonPropertyName("type")] string Type);

/// <summary>The registry's answer to a push: <c>created</c> or <c>unchanged</c>, and the version now current.</summary>
internal sealed record SnapshotPushed(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("documentHash")] string DocumentHash,
    [property: JsonPropertyName("entries")] int Entries);

/// <summary>One machine's snapshot as the registry lists it, by its current version.</summary>
internal sealed record RemoteSnapshot(
    [property: JsonPropertyName("machineId")] Guid MachineId,
    [property: JsonPropertyName("machineName")] string MachineName,
    [property: JsonPropertyName("operatingSystem")] string OperatingSystem,
    [property: JsonPropertyName("harness")] string Harness,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("documentHash")] string DocumentHash,
    [property: JsonPropertyName("entries")] int Entries,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("pushedAt")] DateTimeOffset PushedAt);

/// <summary>One version of a machine's snapshot with its document.</summary>
internal sealed record SnapshotContent(
    [property: JsonPropertyName("machineId")] Guid MachineId,
    [property: JsonPropertyName("machineName")] string MachineName,
    [property: JsonPropertyName("operatingSystem")] string OperatingSystem,
    [property: JsonPropertyName("harness")] string Harness,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("documentHash")] string DocumentHash,
    [property: JsonPropertyName("pushedAt")] DateTimeOffset PushedAt,
    [property: JsonPropertyName("redacted")] bool Redacted,
    [property: JsonPropertyName("document")] JsonObject Document);
