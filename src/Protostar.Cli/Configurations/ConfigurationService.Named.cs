using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Configurations;

/// <summary>One side of a diff, or the source of a pull: a machine's snapshot (<c>--machine M</c>) or a named configuration (a bare name).</summary>
/// <remarks>Exactly one of the two is set. A bare name is always a configuration and a machine is always <c>--machine</c> (ADR 0004), so neither reserves names from the other.</remarks>
internal sealed record ConfigSide(string? Machine, string? Name)
{
    /// <summary>A machine's snapshot, by the machine's name or id.</summary>
    public static ConfigSide OfMachine(string machine) => new(machine, null);

    /// <summary>A named configuration.</summary>
    public static ConfigSide Named(string name) => new(null, name);
}

/// <summary>What <c>configs list</c> shows: every machine's snapshot, and the named configurations.</summary>
/// <param name="Snapshots">Every machine's snapshot.</param>
/// <param name="Configurations">The named configurations; <c>null</c> when the registry is too old to have them.</param>
internal sealed record ConfigListing(IReadOnlyList<RemoteSnapshot> Snapshots, ConfigurationList? Configurations);

/// <summary>What <c>configs create</c> or <c>configs edit</c> stored.</summary>
/// <param name="Name">The configuration.</param>
/// <param name="Created">Whether a new version was stored; <c>false</c> when the registry already had this document, or the draft was unchanged.</param>
/// <param name="Version">The version now current.</param>
/// <param name="Entries">How many entries it has.</param>
/// <param name="HeldBack">Values held back while normalising a written document, to tell the person or agent who wrote it.</param>
/// <param name="From">The machine it was copied from, for <c>--from-machine</c>; <c>null</c> otherwise.</param>
/// <param name="Sent">Whether anything went to the registry; <c>false</c> for an edit that changed nothing.</param>
internal sealed record ConfigSaved(string Name, bool Created, int Version, int Entries, IReadOnlyList<HeldBackValue> HeldBack, string? From = null, bool Sent = true);

/// <summary>A named configuration downloaded for editing.</summary>
/// <param name="Name">The configuration.</param>
/// <param name="Path">The draft file the editor opens.</param>
/// <param name="Original">The bytes written to the draft, to tell whether anything changed.</param>
/// <param name="Version">The version downloaded, which the push is based on.</param>
internal sealed record ConfigurationDraft(string Name, string Path, byte[] Original, int Version);

internal sealed partial class ConfigurationService
{
    /// <summary>The <c>configs create</c> refusal for a name the registry already has; local, not the registry's.</summary>
    public const string NameInUse = "configuration-name-in-use";

    /// <summary>The <c>configs create</c> and <c>configs edit</c> refusal for a document that cannot be sent; local, not the registry's.</summary>
    public const string DocumentProblem = "configuration-document";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <inheritdoc />
    public async Task<ConfigRun<ConfigListing>> ListAllAsync(string? registryOption, CancellationToken cancellationToken)
    {
        var snapshots = await ListAsync(registryOption, cancellationToken);
        if (!snapshots.Ok)
            return new ConfigRun<ConfigListing>(default, false, snapshots.Failure, snapshots.Detail, snapshots.Registry, snapshots.Refusal);

        // A registry from before named configurations still lists its snapshots; only the second group is missing.
        if (!(await _capabilities.RequireListedAsync(snapshots.Registry!, cancellationToken, RegistryCapability.Configurations)).Ok)
            return new ConfigRun<ConfigListing>(new ConfigListing(snapshots.Value!, null), true, SessionSyncFailure.None, null, snapshots.Registry, null);
        var named = await RunAsync(registryOption, write: false, (url, token) => _api.ListConfigurationsAsync(url, token, cancellationToken), cancellationToken, RegistryCapability.Configurations);
        if (!named.Ok)
            return new ConfigRun<ConfigListing>(default, false, named.Failure, named.Detail, named.Registry, named.Refusal);
        return new ConfigRun<ConfigListing>(new ConfigListing(snapshots.Value!, named.Value), true, SessionSyncFailure.None, null, snapshots.Registry, null);
    }

    /// <inheritdoc />
    public Task<ConfigRun<ConfigurationContent>> ShowConfigurationAsync(string? registry, string name, int? version, CancellationToken cancellationToken) =>
        RunAsync(registry, write: false, (url, token) => _api.GetConfigurationAsync(url, token, name, version, redacted: true, cancellationToken), cancellationToken, RegistryCapability.Configurations);

    /// <inheritdoc />
    public Task<ConfigRun<RemoteConfiguration>> FindConfigurationAsync(string? registry, string name, CancellationToken cancellationToken, bool write = false) =>
        RunAsync(registry, write, async (url, token) =>
        {
            var listed = await _api.ListConfigurationsAsync(url, token, cancellationToken);
            if (!listed.Ok)
                return new ConfigReply<RemoteConfiguration>(default, listed.Refusal, false);
            return listed.Value!.Configurations.FirstOrDefault(c => c.Name == name) is { } found
                ? new ConfigReply<RemoteConfiguration>(found, null, true)
                : new ConfigReply<RemoteConfiguration>(default, Missing(name, listed.Value), false);
        }, cancellationToken, RegistryCapability.Configurations);

    /// <inheritdoc />
    public async Task<ConfigRun<ConfigSaved>> CreateAsync(string? registryOption, string name, string? fromMachine, byte[]? document, CancellationToken cancellationToken)
    {
        // A written document is checked before anything is asked of the registry: a value in a held-back place never leaves.
        ConfigurationDocument? built = null;
        if (document is not null)
        {
            var (normalised, problem) = Normalise(document);
            if (normalised is null)
                return Refused<ConfigSaved>(null, problem!, DocumentProblem);
            built = normalised;
        }

        // Asked first, so a registry too old for named configurations is refused by name before machines are looked up on it.
        var ready = await RunAsync(registryOption, write: true, (_, _) => Task.FromResult(new ConfigReply<bool>(true, null, true)), cancellationToken, RegistryCapability.Configurations);
        if (!ready.Ok)
            return new ConfigRun<ConfigSaved>(default, false, ready.Failure, ready.Detail, ready.Registry, ready.Refusal);

        Guid? machineId = null;
        if (fromMachine is not null)
        {
            var found = await FindAsync(registryOption, fromMachine, cancellationToken);
            if (!found.Ok)
                return new ConfigRun<ConfigSaved>(default, false, found.Failure, found.Detail, found.Registry, found.Refusal) { Candidates = found.Candidates };
            machineId = found.Value!.MachineId;
        }

        return await RunAsync(registryOption, write: true, async (registry, token) =>
        {
            var listed = await _api.ListConfigurationsAsync(registry, token, cancellationToken);
            if (!listed.Ok)
                return new ConfigReply<ConfigSaved>(default, listed.Refusal, false);
            if (listed.Value!.Configurations.Any(c => c.Name == name))
            {
                return new ConfigReply<ConfigSaved>(default,
                    new ConfigRefusal(NameInUse, $"There is already a configuration called '{name}'. Change it with {ShellWord.Inline($"protostar configs edit {name}")}."), false);
            }

            var sending = document is null ? null : await WithRegistryPatternsAsync(registry, token, document, built!, cancellationToken);
            var pushed = await _api.PushConfigurationAsync(registry, token, name, 0, sending?.ToPush(), machineId, cancellationToken);
            return pushed.Ok
                ? new ConfigReply<ConfigSaved>(new ConfigSaved(name, pushed.Value!.Status == "created", pushed.Value.Version, pushed.Value.Entries, sending?.HeldBack ?? [], fromMachine), null, true)
                : new ConfigReply<ConfigSaved>(default, pushed.Refusal, false);
        }, cancellationToken, RegistryCapability.Configurations);
    }

    /// <inheritdoc />
    public Task<ConfigRun<ConfigurationDraft>> StartEditAsync(string? registry, string name, CancellationToken cancellationToken) =>
        RunAsync(registry, write: true, async (url, token) =>
        {
            var stored = await _api.GetConfigurationAsync(url, token, name, null, redacted: false, cancellationToken);
            if (!stored.Ok)
                return new ConfigReply<ConfigurationDraft>(default, stored.Refusal, false);

            // The document only, indented to be read and edited; file entries carry their bytes as base64 content.
            var bytes = Encoding.UTF8.GetBytes(stored.Value!.Document.ToJsonString(Indented) + "\n");
            var path = Draft.Create($"{SafeFileName(name)}.json", bytes);
            return new ConfigReply<ConfigurationDraft>(new ConfigurationDraft(name, path, bytes, stored.Value.Version), null, true);
        }, cancellationToken, RegistryCapability.Configurations);

    /// <inheritdoc />
    public async Task<ConfigRun<ConfigSaved>> FinishEditAsync(string? registryOption, ConfigurationDraft draft, CancellationToken cancellationToken)
    {
        byte[] edited;
        try
        {
            edited = File.ReadAllBytes(draft.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Refused<ConfigSaved>(null, $"Could not read the edited file {draft.Path}: {ex.Message}", DocumentProblem);
        }

        if (edited.AsSpan().SequenceEqual(draft.Original))
        {
            Draft.Discard(draft.Path);
            return new ConfigRun<ConfigSaved>(new ConfigSaved(draft.Name, false, draft.Version, 0, [], Sent: false), true, SessionSyncFailure.None, null, null, null);
        }

        var (document, problem) = Normalise(edited);
        if (document is null)
            return Refused<ConfigSaved>(null, problem!, DocumentProblem);

        var run = await RunAsync(registryOption, write: true, async (registry, token) =>
        {
            var sending = await WithRegistryPatternsAsync(registry, token, edited, document, cancellationToken);
            var pushed = await _api.PushConfigurationAsync(registry, token, draft.Name, draft.Version, sending.ToPush(), null, cancellationToken);
            return pushed.Ok
                ? new ConfigReply<ConfigSaved>(new ConfigSaved(draft.Name, pushed.Value!.Status == "created", pushed.Value.Version, pushed.Value.Entries, sending.HeldBack), null, true)
                : new ConfigReply<ConfigSaved>(default, pushed.Refusal, false);
        }, cancellationToken, RegistryCapability.Configurations);

        // Kept when refused, so the work is never lost; the presenter prints where it is.
        if (run.Ok)
            Draft.Discard(draft.Path);
        return run;
    }

    /// <inheritdoc />
    public Task<ConfigRun<bool>> RenameAsync(string? registry, string name, string newName, CancellationToken cancellationToken) =>
        RunAsync(registry, write: true, (url, token) => _api.RenameConfigurationAsync(url, token, name, newName, cancellationToken), cancellationToken, RegistryCapability.Configurations);

    /// <inheritdoc />
    public Task<ConfigRun<bool>> DeleteConfigurationAsync(string? registry, string name, CancellationToken cancellationToken) =>
        RunAsync(registry, write: true, (url, token) => _api.DeleteConfigurationAsync(url, token, name, cancellationToken), cancellationToken, RegistryCapability.Configurations);

    // The capabilities a diff or pull of these sides needs: a named configuration needs the registry to have them.
    private static string[] Capabilities(IEnumerable<ConfigSide> sides) =>
        sides.Any(s => s.Name is not null) ? [RegistryCapability.ConfigDiff, RegistryCapability.Configurations] : [RegistryCapability.ConfigDiff];

    // A side as the registry's diff takes it, and as a pull names and records it. A machine is looked up by name or id; a
    // configuration by name, so a missing one is refused here with the names there are.
    private async Task<ConfigRun<(JsonObject Request, PullSource Source)>> ResolveAsync(string? registryOption, ConfigSide side, CancellationToken cancellationToken)
    {
        if (side.Machine is { } machine)
        {
            var found = await FindAsync(registryOption, machine, cancellationToken);
            if (!found.Ok)
                return new ConfigRun<(JsonObject, PullSource)>(default, false, found.Failure, found.Detail, found.Registry, found.Refusal) { Candidates = found.Candidates };
            var snapshot = found.Value!;
            var command = ShellWord.Line($"protostar configs pull --machine {snapshot.MachineName} --force") ?? ShellWord.Words($"protostar configs pull --machine {snapshot.MachineId} --force");
            return new ConfigRun<(JsonObject, PullSource)>(
                (new JsonObject { ["machineId"] = snapshot.MachineId }, new PullSource(snapshot.MachineName, snapshot.OperatingSystem, $"machine:{snapshot.MachineId:D}", command)),
                true, SessionSyncFailure.None, null, found.Registry, null);
        }

        var name = side.Name!;
        var configuration = await FindConfigurationAsync(registryOption, name, cancellationToken);
        if (!configuration.Ok)
            return new ConfigRun<(JsonObject, PullSource)>(default, false, configuration.Failure, configuration.Detail, configuration.Registry, configuration.Refusal);
        var pull = ShellWord.Line($"protostar configs pull {name} --force") ?? ShellWord.Words($"protostar configs pull {name} --force");
        return new ConfigRun<(JsonObject, PullSource)>(
            (new JsonObject { ["configuration"] = name }, new PullSource(name, "configuration", $"configuration:{configuration.Value!.Id:D}", pull)),
            true, SessionSyncFailure.None, null, configuration.Registry, null);
    }

    private static ConfigRefusal Missing(string name, ConfigurationList list)
    {
        if (list.Removed.FirstOrDefault(r => r.Name == name) is { } removed)
        {
            return new ConfigRefusal(ConfigRefusal.UnknownConfiguration, removed.RenamedTo is { } renamedTo
                ? $"The configuration '{name}' was renamed to '{renamedTo}'."
                : $"The configuration '{name}' was deleted.");
        }

        return new ConfigRefusal(ConfigRefusal.UnknownConfiguration, $"There is no configuration called '{name}'.");
    }

    // A written document normalised again with the patterns of the registry it goes to (protostar-cli#224). It was checked
    // with the built-in ones before anything was asked, so this cannot refuse it; were it to, the first is sent.
    private async Task<ConfigurationDocument> WithRegistryPatternsAsync(
        Uri registry, string token, byte[] bytes, ConfigurationDocument checkedFirst, CancellationToken cancellationToken)
    {
        var secrets = await _secrets.ForAsync(registry, token, cancellationToken);
        return ReferenceEquals(secrets, SecretMatcher.BuiltIn) ? checkedFirst : Normalise(bytes, secrets).Document ?? checkedFirst;
    }

    // A written document as it may be sent: this machine's home as ~, flagged values held back, and a value in a held-back
    // place refused.
    private static (ConfigurationDocument? Document, string? Problem) Normalise(byte[] bytes, SecretMatcher? secrets = null)
    {
        JsonNode? sent;
        try
        {
            sent = JsonNode.Parse(bytes);
        }
        catch (JsonException ex)
        {
            return (null, $"The document is not valid JSON: {ex.Message}");
        }

        return ConfigurationDocument.FromSent(sent, HomeFolder.Find() ?? "/", ignoreCase: OperatingSystem.IsWindows(), secrets);
    }

    private static string SafeFileName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is ' ' ? '-' : c));
}
