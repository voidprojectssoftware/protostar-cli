using Protostar.Cli.Auth;
using Protostar.Cli.Memory;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Registry;

/// <summary>The bounds the CLI sizes its registry requests by: the registry's own when it lists <c>meta-limits</c>, else the CLI's copies.</summary>
/// <param name="MemoryFileBytes">The largest memory file the registry takes.</param>
/// <param name="MemoryFilesPerRequest">The most memory files, sent and deleted together, in one push.</param>
/// <param name="MemoryBytesPerRequest">The most memory content bytes, before base64, the CLI puts in one push.</param>
/// <param name="TranscriptKeyPrefixMinLength">The shortest session key prefix the registry looks up itself.</param>
/// <remarks>
/// A registry that lists <c>meta-limits</c> (registry#133) says where its limits are enforced, so the CLI keeps no copy of them
/// to drift. One without it, or a value it leaves out, gets the constants the CLI always had (<see cref="Fallback"/>).
/// <see cref="MemoryBytesPerRequest"/> stays the CLI's own batch budget, 8 MiB, capped so that base64 of it and the JSON around it
/// fit the registry's largest push body.
/// </remarks>
internal sealed record RegistryLimits(int MemoryFileBytes, int MemoryFilesPerRequest, long MemoryBytesPerRequest, int TranscriptKeyPrefixMinLength)
{
    /// <summary>The CLI's own batch budget of memory content per push, before base64.</summary>
    internal const long BatchBudget = MemorySyncService.MaxBytesPerRequest;

    // Room left in a push body for the JSON around the files' base64.
    private const long Envelope = 1024 * 1024;

    /// <summary>The limits for a registry that does not list them: the values the CLI always used.</summary>
    public static RegistryLimits Fallback { get; } = new(
        MemorySyncService.MaxFileBytes, MemorySyncService.MaxFilesPerRequest, MemorySyncService.MaxBytesPerRequest, SessionReader.MinLookupPrefix);

    /// <summary>The limits of the registry <paramref name="meta"/> describes; <see cref="Fallback"/> for any it does not give.</summary>
    public static RegistryLimits Of(RegistryMeta? meta)
    {
        if (ApiCompatibility.Supports(meta, RegistryCapability.MetaLimits) != CapabilitySupport.Listed || meta!.Limits is not { } limits)
            return Fallback;
        return new RegistryLimits(
            limits.MemoryFileBytes is int fileBytes and > 0 ? fileBytes : Fallback.MemoryFileBytes,
            limits.MemoryFilesPerRequest is int files and > 0 ? files : Fallback.MemoryFilesPerRequest,
            limits.MemoryRequestBytes is long body and > 0 ? Math.Max(1, Math.Min(BatchBudget, body * 3 / 4 - Envelope)) : BatchBudget,
            limits.TranscriptKeyPrefixMinLength is int prefix and > 0 ? prefix : Fallback.TranscriptKeyPrefixMinLength);
    }
}
