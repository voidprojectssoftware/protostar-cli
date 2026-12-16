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

    /// <summary>Forgets that this machine registered with <paramref name="registry"/>, so the next registration is sent again.</summary>
    /// <remarks>For a registry that says it does not know the machine, such as after the machine was removed there.</remarks>
    void ForgetRegistration(Uri registry);

    /// <summary>Names this machine <paramref name="name"/> from now on, and forgets every registration so the next one sends the name.</summary>
    /// <remarks>
    /// Kept in <c>machine.json</c>. A machine that is an access token's keeps its name there by the token's machine id, so it
    /// outlives the token's name; without one, a stored token's machine is named after the host, and one in
    /// <c>PROTOSTAR_TOKEN</c> after the token.
    /// </remarks>
    void Rename(string name);
}

/// <summary>This machine's id, display name and operating system.</summary>
internal sealed record MachineInfo(Guid Id, string Name, string OperatingSystem);

/// <summary>Production <see cref="IMachineIdentity"/>.</summary>
/// <remarks>
/// The id survives CLI reinstalls because it lives in the config directory, not with the binary. Deleting
/// <c>machine.json</c> makes the machine register as a new one.
/// <para>
/// With an access token in use, from <c>PROTOSTAR_TOKEN</c> or stored by <c>auth login --token</c>, the machine is the token's
/// instead: its id, so a container made anew for every run is not a new machine each time. A stored token's machine is named
/// after the host, and one in <c>PROTOSTAR_TOKEN</c> after the token, whose name a container's next run shares (cli#336). Nothing about it is
/// written to <c>machine.json</c> unless it is given a name of its own (<see cref="Rename"/>).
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
        {
            var id = _tokens.Current?.MachineId ?? Guid.Empty;
            var chosen = id == Guid.Empty ? null : Existing()?.TokenMachineNames.GetValueOrDefault(id);
            return new MachineInfo(id, chosen ?? DefaultTokenName(), OperatingSystemName());
        }

        var file = Load();
        return new MachineInfo(file.Id, file.Name, OperatingSystemName());
    }

    // A token signed in here names the machine after its host, as a browser sign-in does: "council-2" read as someone else's
    // machine (council wave 4). A token in PROTOSTAR_TOKEN keeps the token's name, since a container's host name is new
    // every run, and the token's machine is the same one each time.
    private string DefaultTokenName() =>
        (_environment.IsSet ? _tokens.Current?.Name : Environment.MachineName) is { Length: > 0 } name ? name : _tokens.Current?.Name ?? "this machine";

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

    /// <inheritdoc />
    public void ForgetRegistration(Uri registry)
    {
        if (TokenInUse)
        {
            _tokenRegisteredWith.Remove(RegistryEndpoint.CredentialKey(registry));
            return;
        }

        var file = Load();
        if (file.RegisteredWith.Remove(RegistryEndpoint.CredentialKey(registry)))
            Save(file);
    }

    /// <inheritdoc />
    public void Rename(string name)
    {
        var file = Load();
        if (TokenInUse)
        {
            _tokenRegisteredWith.Clear();
            if (_tokens.Current?.MachineId is { } id && id != Guid.Empty)
                file.TokenMachineNames[id] = name;
        }
        else
        {
            file.Name = name;
            file.RegisteredWith.Clear();
        }

        Save(file);
    }

    /// <summary>This machine's id from <c>machine.json</c> when it is registered with <paramref name="registry"/>, or <c>null</c>.</summary>
    /// <remarks>For telemetry starting up (cli#267): reads the file only, creates nothing, and never throws.</remarks>
    internal static Guid? RegisteredId(Uri registry)
    {
        try
        {
            return File.Exists(FilePath) && JsonSerializer.Deserialize<MachineFile>(File.ReadAllText(FilePath)) is { Id: var id } file && id != Guid.Empty &&
                   file.RegisteredWith.Contains(RegistryEndpoint.CredentialKey(registry))
                ? id
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private MachineFile Load()
    {
        if (Existing() is { } existing)
            return existing;

        var created = new MachineFile { Id = Guid.NewGuid(), Name = Environment.MachineName };
        Save(created);
        return _cached = created;
    }

    // The saved identity, or null when there is none yet or it cannot be read. Creates nothing, so a token's machine writes no file.
    private MachineFile? Existing()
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
            // Unreadable: the caller creates a new identity.
        }

        return null;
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

        /// <summary>Names chosen for access tokens' machines, by machine id: the token's name is the default.</summary>
        public Dictionary<Guid, string> TokenMachineNames { get; set; } = [];
    }
}
