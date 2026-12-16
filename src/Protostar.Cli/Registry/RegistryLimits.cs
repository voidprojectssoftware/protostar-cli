using Protostar.Cli.Auth;
using Protostar.Cli.Memory;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Registry;

/// <summary>The bounds the CLI sizes its registry requests by: the registry's own, from <c>/v1/meta</c>, else the CLI's copies.</summary>
/// <param name="MemoryFileBytes">The largest memory file the registry takes.</param>
/// <param name="MemoryFilesPerRequest">The most memory files, sent and deleted together, in one push.</param>
/// <param name="MemoryBytesPerRequest">The most memory content bytes, before base64, the CLI puts in one push.</param>
/// <param name="TranscriptKeyPrefixMinLength">The shortest session key prefix the registry looks up itself.</param>
/// <remarks>
/// The registry says what its limits are (<c>meta-limits</c>, registry#133, listed by every registry this CLI uses), so the CLI keeps
/// no copy of them to drift. <see cref="Fallback"/> plans a memory push offline, before the registry is asked, and fills a value the
/// registry leaves out. The upload limits (<see cref="TranscriptChunkBytes"/>, <see cref="SkillRequestBytes"/>,
/// <see cref="ConfigurationRequestBytes"/>) came after 0.14.0 (registry#254), so a 0.14.0 registry leaves them out and gets its old bounds.
/// <see cref="MemoryBytesPerRequest"/> stays the CLI's own batch budget, 8 MiB, capped so that base64 of it and the JSON around it
/// fit the registry's largest push body.
/// </remarks>
internal sealed record RegistryLimits(int MemoryFileBytes, int MemoryFilesPerRequest, long MemoryBytesPerRequest, int TranscriptKeyPrefixMinLength)
{
    /// <summary>The CLI's own batch budget of memory content per push, before base64.</summary>
    internal const long BatchBudget = MemorySyncService.MaxBytesPerRequest;

    /// <summary>The largest transcript chunk body a registry takes when it does not say: 16 MiB, its bound before registry#254.</summary>
    internal const long DefaultTranscriptChunkBytes = 16 * 1024 * 1024;

    /// <summary>The largest skill push body a registry takes when it does not say: 20 MiB of files and 1 MiB of framing.</summary>
    internal const long DefaultSkillRequestBytes = 21 * 1024 * 1024;

    /// <summary>The largest configuration request body a registry takes when it does not say: 10 MiB, base64, and 1 MiB.</summary>
    internal const long DefaultConfigurationRequestBytes = 15_029_589;

    // Room left in a push body for the JSON around the files' base64.
    private const long Envelope = 1024 * 1024;

    /// <summary>The largest transcript chunk the registry takes, as sent: compressed, in bytes (<c>transcriptChunkBytes</c>, registry#254).</summary>
    /// <remarks>A deployment behind AWS Lambda serves about 4 MB (registry ADR 0015); the CLI cuts its chunks to fit, measured after compression.</remarks>
    public long TranscriptChunkBytes { get; init; } = DefaultTranscriptChunkBytes;

    /// <summary>The largest skill push body the registry takes, multipart framing included (<c>skillRequestBytes</c>, registry#254).</summary>
    public long SkillRequestBytes { get; init; } = DefaultSkillRequestBytes;

    /// <summary>The largest configuration, snapshot or diff request body the registry takes (<c>configurationRequestBytes</c>, registry#254).</summary>
    public long ConfigurationRequestBytes { get; init; } = DefaultConfigurationRequestBytes;

    /// <summary>The limits the CLI plans by before it has asked the registry: the values the CLI always used.</summary>
    public static RegistryLimits Fallback { get; } = new(
        MemorySyncService.MaxFileBytes, MemorySyncService.MaxFilesPerRequest, MemorySyncService.MaxBytesPerRequest, SessionReader.MinLookupPrefix);

    /// <summary>The limits of the registry <paramref name="meta"/> describes; <see cref="Fallback"/> for any it does not give, or with no answer.</summary>
    /// <remarks>An upload limit left out means the registry's old bound, which is what a registry from before registry#254 enforces.</remarks>
    public static RegistryLimits Of(RegistryMeta? meta)
    {
        if (meta?.Limits is not { } limits)
            return Fallback;
        return new RegistryLimits(
            limits.MemoryFileBytes is int fileBytes and > 0 ? fileBytes : Fallback.MemoryFileBytes,
            limits.MemoryFilesPerRequest is int files and > 0 ? files : Fallback.MemoryFilesPerRequest,
            limits.MemoryRequestBytes is long body and > 0 ? Math.Max(1, Math.Min(BatchBudget, body * 3 / 4 - Envelope)) : BatchBudget,
            limits.TranscriptKeyPrefixMinLength is int prefix and > 0 ? prefix : Fallback.TranscriptKeyPrefixMinLength)
        {
            TranscriptChunkBytes = limits.TranscriptChunkBytes is long chunk and > 0 ? chunk : DefaultTranscriptChunkBytes,
            SkillRequestBytes = limits.SkillRequestBytes is long skill and > 0 ? skill : DefaultSkillRequestBytes,
            ConfigurationRequestBytes = limits.ConfigurationRequestBytes is long configuration and > 0 ? configuration : DefaultConfigurationRequestBytes,
        };
    }
}
