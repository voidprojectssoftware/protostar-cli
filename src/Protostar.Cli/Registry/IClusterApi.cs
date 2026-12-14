using System.Text.Json.Serialization;

namespace Protostar.Cli.Registry;

/// <summary>The registry's cluster endpoints (registry ADR 0005), as the CLI uses them.</summary>
/// <remarks>Never throws for an unreachable registry or a refused request; see <see cref="ClusterReply{T}"/>.</remarks>
internal interface IClusterApi
{
    /// <summary><c>GET /v1/clusters</c>: the user's clusters with their members, by name.</summary>
    Task<ClusterReply<IReadOnlyList<RemoteCluster>>> ListClustersAsync(Uri registry, string accessToken, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/clusters/{name}</c>.</summary>
    Task<ClusterReply<RemoteCluster>> GetClusterAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken);

    /// <summary><c>GET /v1/clusters/{name}/coverage</c>: every skill, agent and project the cluster covers, by id, and its configuration.</summary>
    /// <remarks>Needs the <c>cluster-coverage</c> capability (registry#133); callers check it first.</remarks>
    Task<ClusterReply<ClusterCoverage>> GetClusterCoverageAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This cluster API does not answer coverage.");

    /// <summary><c>POST /v1/clusters</c>: creates an empty cluster.</summary>
    Task<ClusterReply<RemoteCluster>> CreateClusterAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/clusters/{name}/rename</c>.</summary>
    Task<ClusterReply<RemoteCluster>> RenameClusterAsync(Uri registry, string accessToken, string name, string newName, CancellationToken cancellationToken);

    /// <summary><c>DELETE /v1/clusters/{name}</c>: deletes the cluster and none of its members.</summary>
    Task<ClusterReply<bool>> DeleteClusterAsync(Uri registry, string accessToken, string name, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/clusters/{name}/members</c>: adds every item, or none.</summary>
    Task<ClusterReply<ClusterChange>> AddClusterMembersAsync(
        Uri registry, string accessToken, string name, IReadOnlyList<ClusterItem> items, CancellationToken cancellationToken);

    /// <summary><c>POST /v1/clusters/{name}/members/remove</c>: removes every item, or none.</summary>
    Task<ClusterReply<ClusterChange>> RemoveClusterMembersAsync(
        Uri registry, string accessToken, string name, IReadOnlyList<ClusterItem> items, CancellationToken cancellationToken);
}

/// <summary>The registry's answer to a cluster request: a value, a refusal, or neither when it could not be reached.</summary>
internal sealed record ClusterReply<T>(T? Value, ClusterRefusal? Refusal, bool Ok);

/// <summary>Why the registry refused a cluster request.</summary>
/// <param name="Type">The problem type, one of the constants here, when it gave one.</param>
/// <param name="Title">The reason, for people.</param>
/// <param name="Item">For an item's refusal, the item as it was sent.</param>
/// <param name="Candidates">For an item's refusal, what may have been meant.</param>
/// <param name="Configuration">For <see cref="ConfigurationTaken"/>, the configuration the cluster carries.</param>
internal sealed record ClusterRefusal(
    string? Type, string Title, ClusterItem? Item = null, IReadOnlyList<ClusterCandidate>? Candidates = null, RemoteClusterMember? Configuration = null)
{
    public const string UnknownCluster = "https://protostar.dev/problems/unknown-cluster";
    public const string ItemAmbiguous = "https://protostar.dev/problems/cluster-item-ambiguous";

    /// <summary>A second configuration was added to a cluster, which carries one (registry ADR 0004).</summary>
    public const string ConfigurationTaken = "https://protostar.dev/problems/cluster-configuration-taken";
}

/// <summary>What a member of a cluster can be.</summary>
internal enum ClusterItemKind
{
    Skill,
    Agent,
    Project,

    /// <summary>A named configuration; a cluster carries at most one, and <c>sync</c> applies it after a preview.</summary>
    Configuration,
}

/// <summary>An item by name, and by kind when it is known.</summary>
internal sealed record ClusterItem(ClusterItemKind? Kind, string Name);

/// <summary>An item a refused request may have meant.</summary>
/// <param name="NameIsUnique">Whether its kind and name are enough to name it; when not, its id is needed.</param>
internal sealed record ClusterCandidate(ClusterItemKind Kind, Guid Id, string Name, bool NameIsUnique);

/// <summary>A cluster and its members under their current names. Also the <c>--json</c> record.</summary>
internal sealed record RemoteCluster
{
    [JsonPropertyName("id")] public Guid Id { get; init; }

    [JsonPropertyName("name")] public string Name { get; init; } = "";

    [JsonPropertyName("createdAt")] public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The personal skills in it.</summary>
    [JsonPropertyName("skills")] public IReadOnlyList<RemoteClusterMember> Skills { get; init; } = [];

    /// <summary>The personal agents in it.</summary>
    [JsonPropertyName("agents")] public IReadOnlyList<RemoteClusterMember> Agents { get; init; } = [];

    /// <summary>The projects in it, each with everything that belongs to it.</summary>
    [JsonPropertyName("projects")] public IReadOnlyList<RemoteClusterMember> Projects { get; init; } = [];

    /// <summary>The configuration it carries, at most one; empty from a registry older than <c>cluster-configurations</c>.</summary>
    [JsonPropertyName("configurations")] public IReadOnlyList<RemoteClusterMember> Configurations { get; init; } = [];
}

/// <summary>Everything a cluster covers, by id, as the registry answers it (capability <c>cluster-coverage</c>, registry ADR 0005).</summary>
/// <remarks>A machine's own choices, such as the items it leaves alone, are not in it: those stay in <c>ClusterChoice</c>.</remarks>
internal sealed record ClusterCoverage
{
    [JsonPropertyName("id")] public Guid Id { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = "";

    /// <summary>Every skill it covers: its personal members, and every skill of a member project.</summary>
    [JsonPropertyName("skills")] public IReadOnlyList<ClusterCoveredItem> Skills { get; init; } = [];

    /// <summary>Every agent it covers, as for <see cref="Skills"/>.</summary>
    [JsonPropertyName("agents")] public IReadOnlyList<ClusterCoveredItem> Agents { get; init; } = [];

    /// <summary>Its member projects, whose memory and sessions it covers too.</summary>
    [JsonPropertyName("projects")] public IReadOnlyList<RemoteClusterMember> Projects { get; init; } = [];

    /// <summary>The configuration it carries; <c>null</c> when none.</summary>
    [JsonPropertyName("configuration")] public RemoteClusterMember? Configuration { get; init; }
}

/// <summary>A skill or agent a cluster covers.</summary>
/// <param name="ProjectId">Its project; <c>null</c> for a personal one.</param>
/// <param name="Via"><c>member</c> for a personal item in the cluster itself, <c>project</c> for one of a member project.</param>
internal sealed record ClusterCoveredItem(
    [property: JsonPropertyName("id")] Guid Id, [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("projectId")] Guid? ProjectId, [property: JsonPropertyName("via")] string? Via);

/// <summary>A member of a cluster: the skill's, agent's, project's or configuration's id and current name.</summary>
internal sealed record RemoteClusterMember([property: JsonPropertyName("id")] Guid Id, [property: JsonPropertyName("name")] string Name);

/// <summary>What adding or removing items did.</summary>
/// <param name="Cluster">The cluster afterwards.</param>
/// <param name="Changed">The items added or removed.</param>
/// <param name="Unchanged">The items that were in it already, or were not in it to remove.</param>
internal sealed record ClusterChange(RemoteCluster Cluster, IReadOnlyList<ClusterItem> Changed, IReadOnlyList<ClusterItem> Unchanged)
{
    /// <summary>Whether <c>clusters add</c> created the cluster first, because there was none of that name (cli#326).</summary>
    [JsonIgnore]
    public bool Created { get; init; }
}
