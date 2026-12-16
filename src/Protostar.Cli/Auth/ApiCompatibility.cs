namespace Protostar.Cli.Auth;

/// <summary>
/// The CLI/registry compatibility contract. Versions are not lockstepped; instead the registry
/// advertises the API majors it supports at <c>/v1/meta</c> and the CLI checks that the major it
/// speaks is among them before doing anything else.
/// </summary>
/// <remarks>
/// Within a major, the registry also lists its <see cref="RegistryCapability">capabilities</see>: the features added
/// within v1 that this build has. A registry from before the list sends none, which is <see cref="CapabilitySupport.Unknown"/>,
/// not "nothing supported".
/// </remarks>
internal static class ApiCompatibility
{
    /// <summary>Returns null when compatible, otherwise a human-readable explanation.</summary>
    public static string? Check(RegistryMeta? meta)
    {
        if (meta?.ApiMajors is not { Length: > 0 } majors)
            return "The registry did not report a supported API version.";

        if (!majors.Contains(AuthConstants.SupportedApiMajor))
        {
            var supported = string.Join(", ", majors.Select(m => $"v{m}"));
            var fix = majors.Max() > AuthConstants.SupportedApiMajor ? "Run `protostar update` to get a newer protostar." : "Update the registry.";
            return $"This protostar speaks registry API v{AuthConstants.SupportedApiMajor}, but the registry supports {supported}. {fix}";
        }

        return null;
    }

    /// <summary>Whether the registry described by <paramref name="meta"/> lists <paramref name="capability"/>.</summary>
    /// <remarks>Names are compared exactly, as the registry's contract says; names this CLI does not know are never asked about.</remarks>
    public static CapabilitySupport Supports(RegistryMeta? meta, string capability) =>
        meta?.Capabilities is not { } listed ? CapabilitySupport.Unknown
        : listed.Contains(capability, StringComparer.Ordinal) ? CapabilitySupport.Listed
        : CapabilitySupport.Missing;

    /// <summary>The one message for a registry that lacks <paramref name="capability"/>, whether it said so or answered 404.</summary>
    public static string TooOld(string capability) => $"This registry is too old for {RegistryCapability.Feature(capability)}. Update the registry.";
}

/// <summary>Whether a registry has a capability.</summary>
internal enum CapabilitySupport
{
    /// <summary>The registry lists it.</summary>
    Listed,

    /// <summary>The registry lists capabilities, and not this one.</summary>
    Missing,

    /// <summary>The registry predates the capability list (registry#15), so it cannot say.</summary>
    Unknown,
}

/// <summary>The <c>/v1/meta</c> capability names this CLI checks, as the registry defines them in <c>docs/api/capabilities.md</c>.</summary>
internal static class RegistryCapability
{
    public const string Skills = "skills";
    public const string StaleSkillPush = "stale-skill-push";
    public const string ProjectSkills = "project-skills";
    public const string SkillRename = "skill-rename";
    public const string SkillDelete = "skill-delete";
    public const string SkillTombstoneHashes = "skill-tombstone-hashes";
    public const string Sessions = "sessions";
    public const string TranscriptLookup = "transcript-lookup";
    public const string TranscriptPrefixLookup = "transcript-prefix-lookup";
    public const string SessionSkills = "session-skills";
    public const string RedactedRead = "redacted-read";
    public const string Projects = "projects";
    public const string Memory = "memory";
    public const string MemoryContent = "memory-content";
    public const string MemoryBaseVersions = "memory-base-versions";
    public const string Search = "search";
    public const string MemoryRedactedRead = "memory-redacted-read";
    public const string Agents = "agents";
    public const string AgentContent = "agent-content";
    public const string SessionAgents = "session-agents";
    public const string AgentSearch = "agent-search";
    public const string AgentTombstoneHashes = "agent-tombstone-hashes";
    public const string AccessTokens = "access-tokens";
    public const string Clusters = "clusters";
    public const string SkillRedactedRead = "skill-redacted-read";
    public const string MemoryWrite = "memory-write";
    public const string MemoryPulledCopies = "memory-pulled-copies";
    public const string SessionDelete = "session-delete";
    public const string MemoryDelete = "memory-delete";
    public const string ConfigSnapshots = "config-snapshots";
    public const string MemoryStandIn = "memory-stand-in";
    public const string ConfigDiff = "config-diff";
    public const string MemoryFileIds = "memory-file-ids";
    public const string Configurations = "configurations";
    public const string ProjectNames = "project-names";
    public const string MemoryMove = "memory-move";
    public const string SkillIds = "skill-ids";
    public const string AgentIds = "agent-ids";
    public const string TranscriptIds = "transcript-ids";
    public const string SnapshotIds = "snapshot-ids";
    public const string SkillVersions = "skill-versions";
    public const string AgentVersions = "agent-versions";
    public const string ClusterConfigurations = "cluster-configurations";
    public const string SyncState = "sync-state";

    /// <summary>A rename can set the item's own <c>name:</c> line in the same step (registry#181).</summary>
    public const string RenameRewritesName = "rename-rewrites-name";

    /// <summary>The registry says which skill or agent a name means, refusing one that means more than one (registry#181).</summary>
    public const string NameLookup = "name-lookup";

    /// <summary>The registry serves the file a new skill or agent starts from (registry#181).</summary>
    public const string CreateTemplates = "create-templates";

    /// <summary>The registry serves MCP at <c>/mcp</c> (registry ADR 0007), so <c>protostar mcp</c> forwards to it.</summary>
    public const string McpEndpoint = "mcp-endpoint";

    /// <summary>A browser sign-in may ask for a token for <c>/mcp</c> with <c>resource</c> (registry#128).</summary>
    public const string McpBrowserSignIn = "mcp-browser-sign-in";

    /// <summary>A request to <c>/mcp</c> may name its machine in <c>Protostar-Machine</c>, and writes as that machine (registry#206).</summary>
    public const string McpMachine = "mcp-machine";

    /// <summary>The registry says how a local copy of a memory file stands against its base (registry#133).</summary>
    public const string MemoryBaseRelations = "memory-base-relations";

    /// <summary>The registry resolves a typed project argument, refusing text that means more than one (registry#133).</summary>
    public const string ProjectLookup = "project-lookup";

    /// <summary><c>/v1/meta</c> carries the registry's limits (registry#133).</summary>
    public const string MetaLimits = "meta-limits";

    /// <summary>The registry serves the text a new memory note starts from (registry#133).</summary>
    public const string MemoryTemplate = "memory-template";

    /// <summary>The registry answers every item a cluster covers, by id (registry#133).</summary>
    public const string ClusterCoverage = "cluster-coverage";

    /// <summary>A transcript chunk may be appended as zstd as well as gzip (registry#201, registry ADR 0014).</summary>
    public const string ZstdChunkUpload = "zstd-chunk-upload";

    /// <summary>Every transcript the registry answers carries <c>storedBytes</c>, what it takes in the store compressed (registry#201).</summary>
    public const string TranscriptStoredBytes = "transcript-stored-bytes";

    /// <summary>An append may say the session ended with it, and the registry then compacts the transcript (registry#201).</summary>
    public const string SessionEndedSignal = "session-ended-signal";

    /// <summary>A transcript can be said to have ended with no chunk to carry it, and the registry compacts it (registry#221).</summary>
    public const string SessionEndedEndpoint = "session-ended-endpoint";

    /// <summary>The registry serves the secret patterns a push holds values back with (protostar-cli#224, registry ADR 0007).</summary>
    public const string SecretPatterns = "secret-patterns";

    /// <summary>A memory push may say when each file was written on the machine, and every memory version answers it (registry#227).</summary>
    public const string MemoryWrittenAt = "memory-written-at";

    /// <summary>What a person calls the feature <paramref name="capability"/> names, to finish "too old for ...".</summary>
    public static string Feature(string capability) => capability switch
    {
        Skills => "skill backups",
        StaleSkillPush => "detecting overwritten skills",
        ProjectSkills => "project skills",
        SkillRename => "renaming skills",
        SkillDelete => "deleting skills",
        Sessions => "session backups",
        TranscriptLookup => "verifying backups",
        TranscriptPrefixLookup => "looking sessions up by id prefix",
        SessionSkills => "listing the skills a session used",
        RedactedRead => "serving sessions with secrets redacted",
        Projects => "projects",
        Memory => "memory backups",
        MemoryContent => "bringing memory to this machine",
        MemoryBaseVersions => "memory version history",
        Search => "search",
        MemoryRedactedRead => "serving memory with secrets redacted",
        Agents => "agent backups",
        AgentContent => "reading agents",
        SessionAgents => "listing the agents a session used",
        AgentSearch => "searching agents",
        AccessTokens => "access tokens",
        Clusters => "clusters",
        SkillRedactedRead => "reading skills with secrets redacted",
        MemoryWrite => "creating and editing memory",
        MemoryPulledCopies => "listing the machines that pulled memory",
        SessionDelete => "deleting sessions",
        MemoryDelete => "deleting memory",
        ConfigSnapshots => "backing up harness setups",
        MemoryStandIn => "backing up memory nobody can place",
        ConfigDiff => "comparing harness setups",
        MemoryFileIds => "naming memory files by id",
        Configurations => "named configurations",
        ProjectNames => "listing and renaming projects",
        MemoryMove => "moving memory files between projects",
        SkillIds => "naming skills by id",
        AgentIds => "naming custom agents by id",
        TranscriptIds => "naming sessions by id",
        SnapshotIds => "naming harness setups by id",
        SkillVersions => "listing a skill's versions",
        AgentVersions => "listing an agent's versions",
        ClusterConfigurations => "configurations in clusters",
        RenameRewritesName => "renaming with the name line set",
        NameLookup => "looking names up",
        CreateTemplates => "create templates",
        McpEndpoint => "the registry's MCP endpoint",
        McpBrowserSignIn => "signing in to the registry's MCP endpoint",
        McpMachine => "naming this machine on the registry's MCP endpoint",
        MemoryBaseRelations => "comparing memory with its base",
        ProjectLookup => "looking projects up",
        MetaLimits => "advertising its limits",
        MemoryTemplate => "memory note templates",
        ClusterCoverage => "cluster coverage",
        ZstdChunkUpload => "zstd session uploads",
        TranscriptStoredBytes => "saying how much a session takes in its store",
        SessionEndedSignal => "compacting a session when it ends",
        SessionEndedEndpoint => "compacting a session that ends with nothing new to send",
        SecretPatterns => "serving its secret patterns",
        MemoryWrittenAt => "dating memory by when it was written",
        _ => capability,
    };
}
