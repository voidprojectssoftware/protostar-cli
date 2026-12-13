using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Auth;

/// <summary>
/// Resolves protostar's per-user config directory. Defaults to <c>~/.protostar</c> (the
/// <c>.aws</c>/<c>.kube</c> convention), overridable with <c>PROTOSTAR_CONFIG_DIR</c> so tests and
/// power users can redirect it away from the real home.
/// </summary>
internal static class ProtostarPaths
{
    public const string ConfigDirEnvVar = "PROTOSTAR_CONFIG_DIR";

    /// <summary>The config directory, always an absolute path. It need not exist yet.</summary>
    /// <exception cref="NoConfigDirException">There is no home folder, or <c>PROTOSTAR_CONFIG_DIR</c> is relative.</exception>
    public static string ConfigDir() => ConfigDir(Environment.GetEnvironmentVariable(ConfigDirEnvVar), HomeFolder.Find());

    /// <summary>As <see cref="ConfigDir()"/>, from the variable's value and the home folder.</summary>
    internal static string ConfigDir(string? overridden, string? home)
    {
        // Hooks and the pushes they start run in other folders than the shell, so a relative path would also name several.
        if (!string.IsNullOrWhiteSpace(overridden))
            return Path.IsPathFullyQualified(overridden)
                ? overridden
                : throw new NoConfigDirException($"{ConfigDirEnvVar} is '{overridden}', which is not an absolute path. Set it to the full path of a folder for protostar's files.");

        return home is not null
            ? Path.Combine(home, ".protostar")
            : throw new NoConfigDirException($"This user has no home folder, so protostar has nowhere to keep its files. Set HOME, or {ConfigDirEnvVar} for these files alone, to the full path of a folder you can write to.");
    }

    /// <summary>What to throw when the config directory cannot be written by something that cannot do without it, such as a lock.</summary>
    public static NoConfigDirException Unwritable(UnauthorizedAccessException reason) =>
        new($"protostar cannot write to {ConfigDir()}, where it keeps its files. Set {ConfigDirEnvVar} to the full path of a folder you can write to.", reason);

    public static string CredentialsFile() => Path.Combine(ConfigDir(), "credentials.json");

    /// <summary>Per-user settings, today only the default registry (see <see cref="DefaultRegistryStore"/>).</summary>
    public static string ConfigFile() => Path.Combine(ConfigDir(), "config.json");
}

/// <summary>There is no usable folder to keep protostar's files in. The message says what to set.</summary>
/// <remarks>
/// Not an <see cref="IOException"/>: the ledgers ignore those as best effort, and this must stop the command. Left unhandled,
/// it ends a command with its message as the error line and no stack trace.
/// </remarks>
internal sealed class NoConfigDirException(string message, Exception? inner = null) : Exception(message, inner);
