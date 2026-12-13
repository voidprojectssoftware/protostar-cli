using System.Text.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Sessions;

/// <summary>This machine's identity in the registry: an id generated once and kept in <c>~/.protostar/machine.json</c>.</summary>
internal interface IMachineIdentity
{
    /// <summary>The machine, created and saved on first use.</summary>
    MachineInfo Get();

    /// <summary>Whether this machine has registered with <paramref name="registry"/>.</summary>
    bool IsRegisteredWith(Uri registry);

    /// <summary>Records that this machine registered with <paramref name="registry"/>.</summary>
    void MarkRegistered(Uri registry);
}

/// <summary>This machine's id, display name and operating system.</summary>
internal sealed record MachineInfo(Guid Id, string Name, string OperatingSystem);

/// <summary>Production <see cref="IMachineIdentity"/>.</summary>
/// <remarks>
/// The id survives CLI reinstalls because it lives in the config directory, not with the binary. Deleting
/// <c>machine.json</c> makes the machine register as a new one.
/// <para>
/// With an access token in use, from <c>PROTOSTAR_TOKEN</c> or stored by <c>auth login --token</c>, the machine is the token's
/// instead: its id, under its name, so a container made anew for every run is not a new machine each time. Nothing about it is
/// written to <c>machine.json</c>.
/// </para>
/// </remarks>
internal sealed class MachineIdentity : IMachineIdentity
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static string FilePath => Path.Combine(ProtostarPaths.ConfigDir(), "machine.json");

    private readonly IEnvironmentToken _environment;
    private readonly IAccessTokenCheck _tokens;
    private readonly HashSet<string> _tokenRegisteredWith = new(StringComparer.Ordinal);
    private MachineFile? _cached;

    public MachineIdentity(IEnvironmentToken environment, IAccessTokenCheck tokens)
    {
        _environment = environment;
        _tokens = tokens;
    }

    // A stored access token is known to be in use only once the registry has described it, as every command asks first.
    private bool TokenInUse => _environment.IsSet || _tokens.Current is not null;

    /// <inheritdoc />
    public MachineInfo Get()
    {
        // Not known until the registry has described the token, which every command asks before it sends a machine id.
        // An empty id matches no machine.
        if (TokenInUse)
            return new MachineInfo(_tokens.Current?.MachineId ?? Guid.Empty, _tokens.Current?.Name ?? "this machine", OperatingSystemName());

        var file = Load();
        return new MachineInfo(file.Id, file.Name, OperatingSystemName());
    }

    /// <inheritdoc />
    public bool IsRegisteredWith(Uri registry) => TokenInUse
        ? _tokenRegisteredWith.Contains(RegistryEndpoint.CredentialKey(registry))
        : Load().RegisteredWith.Contains(RegistryEndpoint.CredentialKey(registry));

    /// <inheritdoc />
    public void MarkRegistered(Uri registry)
    {
        if (TokenInUse)
        {
            _tokenRegisteredWith.Add(RegistryEndpoint.CredentialKey(registry));
            return;
        }

        var file = Load();
        if (file.RegisteredWith.Add(RegistryEndpoint.CredentialKey(registry)))
            Save(file);
    }

    private MachineFile Load()
    {
        if (_cached is not null)
            return _cached;

        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<MachineFile>(File.ReadAllText(FilePath)) is { Id: var id } existing && id != Guid.Empty)
                return _cached = existing;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Unreadable: fall through and create a new identity.
        }

        var created = new MachineFile { Id = Guid.NewGuid(), Name = Environment.MachineName };
        Save(created);
        return _cached = created;
    }

    private static void Save(MachineFile file)
    {
        try
        {
            Directory.CreateDirectory(ProtostarPaths.ConfigDir());
            var temp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(file, Options));
            FileRetry.Replace(temp, FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: an unsaved identity means this run uses a fresh id.
        }
    }

    private static string OperatingSystemName() =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : "unknown";

    private sealed class MachineFile
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "unnamed";
        public HashSet<string> RegisteredWith { get; set; } = new(StringComparer.Ordinal);
    }
}
