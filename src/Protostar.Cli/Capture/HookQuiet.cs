using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Capture;

/// <summary>What a hook mode does when the registry is older than this protostar uses: nothing, quietly.</summary>
/// <remarks>
/// cli#372: every command refuses a registry older than <see cref="Registry.MinimumRegistry.Version"/>, but a hook runs out of
/// sight after every reply, so it must not start failing noisily. It writes nothing, records no failure (so <c>status</c> does not
/// fill with them) and exits 0; the root span says <c>skipped</c>. The next command a person runs says why.
/// </remarks>
internal static class HookQuiet
{
    /// <summary>Marks the run skipped and returns the hook's exit code, 0.</summary>
    public static int RegistryOutdated()
    {
        CliActivity.Skipped();
        return 0;
    }
}
