using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Configurations;

/// <summary>Backs up this machine's harness setup as its snapshot, and lists, shows and deletes snapshots, for <c>protostar configs</c>.</summary>
internal interface IConfigurationService
{
    /// <summary>Sends this machine's snapshot, or nothing when the registry already holds the same one.</summary>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="harnessHome">The <c>--harness-home</c> option.</param>
    /// <param name="cancellationToken">Cancels the push.</param>
    Task<ConfigRun<ConfigPush>> PushAsync(string? registry, string? harnessHome, CancellationToken cancellationToken);

    /// <summary>Backs up this machine's snapshot for <c>sync</c> and <c>setup</c>: nothing is asked or sent when the setup is unchanged since its last backup.</summary>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="harnessHome">The <c>--harness-home</c> option.</param>
    /// <param name="cancellationToken">Cancels the push.</param>
    /// <remarks>
    /// The same test as the <c>SessionEnd</c> hook's (<see cref="Changed"/>: the fingerprint in the ledger), then the same push
    /// (<see cref="PushAsync"/>). Unchanged, it answers <see cref="ConfigPush.Unchanged"/> with the version last backed up, and
    /// makes no request, except to read the registry's secret patterns when the last backup was built with them, so a change only they
    /// see is not missed (protostar-cli#363). Never filtered by a cluster: a snapshot is this machine's own record (registry ADR 0004).
    /// </remarks>
    Task<ConfigRun<ConfigPush>> BackUpAsync(string? registry, string? harnessHome, CancellationToken cancellationToken) =>
        PushAsync(registry, harnessHome, cancellationToken);

    /// <summary>Whether this machine's setup changed since it was last backed up to <paramref name="registry"/>, read from disk and the ledger alone.</summary>
    /// <param name="registry">The <c>--registry</c> option; <c>null</c> for the registry hooks use.</param>
    /// <param name="harnessHome">The <c>--harness-home</c> option.</param>
    /// <remarks>
    /// For the <c>SessionEnd</c> hook, which must not wait on the network: no request is made. <c>false</c> when Claude Code is not
    /// on this machine. <c>true</c> when the setup was never backed up here, or was last backed up by a CLI that kept no fingerprint.
    /// The fingerprint is <see cref="ConfigurationDocument"/>'s hash with local-scope MCP servers keyed by folder rather than by
    /// project, since only the registry can place them; so a folder the registry gains a project for later is noticed by the
    /// next <c>configs push</c> or <c>sync</c>, not by the hook. A registry's own secret patterns (protostar-cli#363) are compared too
    /// only when this process already holds them; otherwise the built-in patterns' fingerprint decides.
    /// </remarks>
    /// <exception cref="FormatException">The registry URL is not valid.</exception>
    bool Changed(string? registry, string? harnessHome);

    /// <summary>Every machine's snapshot.</summary>
    Task<ConfigRun<IReadOnlyList<RemoteSnapshot>>> ListAsync(string? registry, CancellationToken cancellationToken);

    /// <summary>The setups <c>configs pull</c> could bring here: the Claude Code snapshots of every machine but this one, and the named configurations.</summary>
    /// <remarks>A registry from before named configurations lists the snapshots only, with <see cref="ConfigListing.Configurations"/> <c>null</c>.</remarks>
    Task<ConfigRun<ConfigListing>> OtherSetupsAsync(string? registry, CancellationToken cancellationToken);

    /// <summary>One machine's snapshot, redacted.</summary>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="machine">A machine's name or id, as <c>--machine</c> gives it.</param>
    /// <param name="version">The version; <c>null</c> for the current one.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<ConfigRun<SnapshotContent>> ShowAsync(string? registry, string machine, int? version, CancellationToken cancellationToken);

    /// <summary>Finds the snapshot <paramref name="machine"/> names, so a delete can say what it is about to delete.</summary>
    Task<ConfigRun<RemoteSnapshot>> FindAsync(string? registry, string machine, CancellationToken cancellationToken);

    /// <summary>The registry's comparison of two sides, each a machine's snapshot or a named configuration, or of one side with this machine as it is now.</summary>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="harnessHome">The <c>--harness-home</c> option, read when this machine is a side.</param>
    /// <param name="sides">One or two sides in the order given; with one, this machine's files as they are now are the other side.</param>
    /// <param name="cancellationToken">Cancels the comparison.</param>
    /// <remarks>
    /// This machine's side is built as <see cref="PushAsync"/> builds it, values held back, and sent only to be compared: the
    /// registry stores nothing. The registry decides what differs (ADR 0007); this only gathers the sides.
    /// </remarks>
    Task<ConfigRun<ConfigDiff>> DiffAsync(string? registry, string? harnessHome, IReadOnlyList<ConfigSide> sides, CancellationToken cancellationToken);

    /// <summary>What pulling <paramref name="source"/> onto this machine would do, entry by entry; writes nothing.</summary>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="harnessHome">The <c>--harness-home</c> option: the setup to apply to.</param>
    /// <param name="source">A machine's snapshot, or a named configuration.</param>
    /// <param name="cancellationToken">Cancels the planning.</param>
    /// <remarks>
    /// The registry's diff of this machine as it is now with the source decides what differs (ADR 0007); the plan adds this
    /// machine's ledger and its own files (<see cref="ConfigApply"/>). Every registry call happens here, so applying needs none.
    /// </remarks>
    Task<ConfigRun<PullPlan>> PlanPullAsync(string? registry, string? harnessHome, ConfigSide source, CancellationToken cancellationToken);

    /// <summary>Writes what <paramref name="plan"/> chose and records it in the ledger.</summary>
    /// <param name="plan">The plan, as shown.</param>
    /// <param name="force"><c>--force</c>: write the source's side of each conflict too.</param>
    /// <param name="flagged">Write the entries tied to the source's machine too.</param>
    ConfigPulled ApplyPull(PullPlan plan, bool force, bool flagged);

    /// <summary>The held-back values this machine lacks, from what was pulled onto it; <c>null</c> when Claude Code is not here.</summary>
    /// <param name="harnessHome">The <c>--harness-home</c> option.</param>
    /// <remarks>Reads the apply ledger and this machine's files only. No registry is asked, so it works signed out and offline.</remarks>
    SecretsFound? FindSecrets(string? harnessHome);

    /// <summary>Writes the values typed for <paramref name="found"/> into this machine's setup, and nowhere else.</summary>
    /// <param name="found">What was asked.</param>
    /// <param name="values">The answers by key; an empty or absent one is skipped.</param>
    /// <remarks>
    /// Settings <c>env</c> values go into <c>settings.json</c>; MCP values through <c>claude mcp add-json</c> with the JSON on
    /// standard input, as <c>configs pull</c> writes a server. No outcome, command or problem it returns holds a typed value.
    /// </remarks>
    SecretsWritten WriteSecrets(SecretsFound found, IReadOnlyDictionary<string, string> values);

    /// <summary>Deletes the snapshot of <paramref name="machineId"/> with its history; the machine stays.</summary>
    Task<ConfigRun<bool>> DeleteAsync(string? registry, Guid machineId, CancellationToken cancellationToken);

    /// <summary>Every machine's snapshot, and the named configurations when the registry has them.</summary>
    Task<ConfigRun<ConfigListing>> ListAllAsync(string? registry, CancellationToken cancellationToken);

    /// <summary>One named configuration, redacted.</summary>
    Task<ConfigRun<ConfigurationContent>> ShowConfigurationAsync(string? registry, string name, int? version, CancellationToken cancellationToken);

    /// <summary>Finds the named configuration <paramref name="name"/>, so a delete can say what it is about to delete.</summary>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="name">The configuration's name.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <param name="write">Refuse a read-only token first, for a lookup before a change, so nothing is asked that cannot follow.</param>
    Task<ConfigRun<RemoteConfiguration>> FindConfigurationAsync(string? registry, string name, CancellationToken cancellationToken, bool write = false);

    /// <summary>Creates the named configuration <paramref name="name"/> as a copy of a machine's snapshot, or from a document.</summary>
    /// <param name="registry">The <c>--registry</c> option.</param>
    /// <param name="name">The new configuration's name; refused when the registry has one by that name.</param>
    /// <param name="fromMachine">A machine, by name or id, whose current snapshot the registry copies; <c>null</c> with <paramref name="document"/>.</param>
    /// <param name="document">A document's bytes, as <c>--from</c> read them; normalised here as a push is (<see cref="ConfigurationDocument.FromSent"/>).</param>
    /// <param name="cancellationToken">Cancels the create.</param>
    Task<ConfigRun<ConfigSaved>> CreateAsync(string? registry, string name, string? fromMachine, byte[]? document, CancellationToken cancellationToken);

    /// <summary>Downloads the stored document of <paramref name="name"/> into a draft, ready for the editor.</summary>
    /// <remarks>The stored document, never the redacted one, which would save markers over real values (ADR 0002).</remarks>
    Task<ConfigRun<ConfigurationDraft>> StartEditAsync(string? registry, string name, CancellationToken cancellationToken);

    /// <summary>Sends the edited draft as the next version, based on the version downloaded, unless it is unchanged.</summary>
    /// <remarks>A refusal (stale, renamed, deleted, a secret) keeps the draft for the presenter to name.</remarks>
    Task<ConfigRun<ConfigSaved>> FinishEditAsync(string? registry, ConfigurationDraft draft, CancellationToken cancellationToken);

    /// <summary>Renames a named configuration; its versions stay, and the old name is remembered.</summary>
    Task<ConfigRun<bool>> RenameAsync(string? registry, string name, string newName, CancellationToken cancellationToken);

    /// <summary>Deletes a named configuration with every version; no machine's files change.</summary>
    Task<ConfigRun<bool>> DeleteConfigurationAsync(string? registry, string name, CancellationToken cancellationToken);
}

/// <summary>The outcome of a <c>configs</c> command.</summary>
/// <param name="Value">The result, when <paramref name="Ok"/>.</param>
/// <param name="Ok">Whether it was done.</param>
/// <param name="Failure">Why the registry could not be asked; <see cref="SessionSyncFailure.None"/> when it or this machine refused instead.</param>
/// <param name="Detail">The failure's message, where it has one.</param>
/// <param name="Registry">The registry asked; <c>null</c> when the URL was invalid.</param>
/// <param name="Refusal">Why the registry, or this CLI before asking it, refused.</param>
internal sealed record ConfigRun<T>(T? Value, bool Ok, SessionSyncFailure Failure, string? Detail, Uri? Registry, ConfigRefusal? Refusal)
{
    /// <summary>The snapshots a <c>--machine</c> that fit none, or more than one, could have meant.</summary>
    public IReadOnlyList<RemoteSnapshot> Candidates { get; init; } = [];
}

/// <summary>What <c>configs push</c> did.</summary>
/// <param name="Sent">Whether a document was sent; <c>false</c> when the registry already held this one.</param>
/// <param name="Created">Whether the registry stored a new version.</param>
/// <param name="Version">The snapshot's version now.</param>
/// <param name="Entries">How many entries it has.</param>
/// <param name="HeldBack">Every value kept on this machine.</param>
/// <param name="Notes">What the harness left out and why.</param>
/// <param name="Machine">This machine.</param>
/// <param name="Skipped">Folders whose local-scope MCP servers were not backed up, because the registry has no project for them.</param>
internal sealed record ConfigPush(
    bool Sent, bool Created, int Version, int Entries, IReadOnlyList<HeldBackValue> HeldBack, IReadOnlyList<string> Notes, MachineInfo Machine,
    IReadOnlyList<SkippedFolder> Skipped)
{
    /// <summary>Whether the setup was unchanged since its last backup, so the registry was not asked at all (<see cref="IConfigurationService.BackUpAsync"/>).</summary>
    public bool Unchanged { get; init; }

    /// <summary>For a new version after an earlier one, the registry's diff of the two, the earlier on the left; <c>null</c> when it was not asked or could not say.</summary>
    /// <remarks>Only <see cref="IConfigurationService.BackUpAsync"/> asks, so <c>sync</c> and <c>setup</c> can say what changed in a few words (council wave 6).</remarks>
    public IReadOnlyList<ConfigDiffEntry>? Changes { get; init; }
}

/// <summary>Production <see cref="IConfigurationService"/>.</summary>
internal sealed partial class ConfigurationService : IConfigurationService
{
    /// <summary>The <c>--machine</c> refusal for a name or id that fits no snapshot, or more than one; local, not the registry's.</summary>
    public const string MachineNotFound = "machine-not-found";

    /// <inheritdoc cref="MachineNotFound"/>
    public const string MachineAmbiguous = "machine-ambiguous";

    /// <summary>The refusal when Claude Code is not on this machine, so there is no setup to read or write; local, not the registry's.</summary>
    public const string NoHarness = "no-harness";

    private const string Harness = "claude-code";

    private readonly IAccessTokenProvider _tokens;
    private readonly IRegistryCapabilities _capabilities;
    private readonly IConfigurationApi _api;
    private readonly ITranscriptApi _machines;
    private readonly IMachineIdentity _machine;
    private readonly IHarnessCatalog _catalog;
    private readonly IProjectFactsResolver _projects;
    private readonly IProjectApi _projectApi;
    private readonly IConfigLedger _ledger;
    private readonly ISecretPatternSource _secrets;

    public ConfigurationService(
        IAccessTokenProvider tokens, IRegistryCapabilities capabilities, IConfigurationApi api, ITranscriptApi machines, IMachineIdentity machine,
        IHarnessCatalog catalog, IProjectFactsResolver projects, IProjectApi projectApi, IConfigLedger ledger, ISecretPatternSource? secrets = null)
    {
        _ledger = ledger;
        _secrets = secrets ?? BuiltInSecretPatterns.Instance;
        _projects = projects;
        _projectApi = projectApi;
        _tokens = tokens;
        _capabilities = capabilities;
        _api = api;
        _machines = machines;
        _machine = machine;
        _catalog = catalog;
    }

    /// <inheritdoc />
    public Task<ConfigRun<ConfigPush>> PushAsync(string? registryOption, string? harnessHome, CancellationToken cancellationToken) =>
        PushAsync(registryOption, harnessHome, describe: false, cancellationToken);

    // describe: before a new version, ask the registry what differs from the last, so the person is told what went up. Not
    // for `configs push` and the hook's push, which say nothing about it and should not wait for one more request.
    private async Task<ConfigRun<ConfigPush>> PushAsync(string? registryOption, string? harnessHome, bool describe, CancellationToken cancellationToken)
    {
        if (_catalog.ById(Harness) is not { } harness || harness is not IConfigurationCapability configuration || !harness.TryLocate(harnessHome, out var location))
            return Refused<ConfigPush>(null, $"Claude Code was not found on this machine, so there is no setup to back up.", NoHarness);

        var read = configuration.ReadConfiguration(location);

        return await RunAsync(registryOption, write: true, async (registry, token) =>
        {
            var machine = _machine.Get();
            if (!_machine.IsRegisteredWith(registry) && !await RegisterAsync(registry, token, machine, cancellationToken))
                return new ConfigReply<ConfigPush>(default, null, false);

            var built = await BuildAsync(registry, token, machine.Id, read, cancellationToken);
            if (built.Refusal is not null)
                return new ConfigReply<ConfigPush>(default, built.Refusal, false);
            var (document, local, secrets) = built.Value!;

            IReadOnlyList<ConfigDiffEntry>? changes = null;
            ConfigPush Pushed(bool sent, bool created, int version)
            {
                _ledger.RecordPushed(registry, location.ConfigDir, Fingerprint(read), version, Served(read, secrets));
                return new(sent, created, version, document.EntryCount, document.HeldBack, [.. read.Notes, .. local.Notes], machine, local.Skipped) { Changes = changes };
            }

            // The registry's hash of its current version is this machine's own when nothing changed: then nothing is sent.
            var listed = await _api.ListSnapshotsAsync(registry, token, cancellationToken);
            if (!listed.Ok)
                return new ConfigReply<ConfigPush>(default, listed.Refusal, false);
            var current = listed.Value!.FirstOrDefault(s => s.MachineId == machine.Id && s.Harness == Harness);
            if (current is not null && current.DocumentHash == document.Hash)
                return new ConfigReply<ConfigPush>(Pushed(false, false, current.Version), null, true);
            if (describe && current is not null)
                changes = await ChangesAsync(registry, token, machine, current.Version, document, cancellationToken);

            var pushed = await _api.PushSnapshotAsync(registry, token, machine.Id, document.ToPush(), cancellationToken);
            if (pushed.Refusal?.Type == ConfigRefusal.UnknownMachine && await RegisterAsync(registry, token, machine, cancellationToken))
                pushed = await _api.PushSnapshotAsync(registry, token, machine.Id, document.ToPush(), cancellationToken);
            return pushed.Ok
                ? new ConfigReply<ConfigPush>(Pushed(true, pushed.Value!.Status == "created", pushed.Value.Version), null, true)
                : new ConfigReply<ConfigPush>(default, pushed.Refusal, false);
        }, cancellationToken);
    }

    // The registry's diff of this machine's stored version with the document about to go up. Best effort: a registry without
    // diffs, or one that does not answer, leaves the backup to say only its version.
    private async Task<IReadOnlyList<ConfigDiffEntry>?> ChangesAsync(
        Uri registry, string token, MachineInfo machine, int version, ConfigurationDocument document, CancellationToken cancellationToken)
    {
        if (!(await _capabilities.RequireListedAsync(registry, cancellationToken, RegistryCapability.ConfigDiff)).Ok)
            return null;
        var stored = new JsonObject { ["machineId"] = machine.Id, ["version"] = version };
        var now = new JsonObject { ["machineId"] = machine.Id, ["operatingSystem"] = machine.OperatingSystem, ["document"] = document.ToPush() };
        var diff = await _api.DiffAsync(registry, token, stored, now, cancellationToken);
        return diff.Ok ? diff.Value!.Entries : null;
    }

    /// <inheritdoc />
    public bool Changed(string? registry, string? harnessHome)
    {
        if (_catalog.ById(Harness) is not { } harness || harness is not IConfigurationCapability configuration || !harness.TryLocate(harnessHome, out var location))
            return false;
        var url = RegistryEndpoint.Resolve(registry);
        var record = _ledger.Get(url, location.ConfigDir, ConfigLedger.PushSource);
        var read = configuration.ReadConfiguration(location);
        if (record is null || record.Fingerprint != Fingerprint(read))
            return true;

        // No request here: this runs in the SessionEnd hook. The registry's patterns are compared only when this process
        // already holds them; otherwise the built-in fingerprint above decides, as before (protostar-cli#363).
        return record.Served is { } served && _secrets.Cached(url) is { } secrets && !SameServed(read, secrets, served);
    }

    // Whether the setup, fingerprinted with a registry's patterns, is the one last backed up with them. Patterns of another
    // version than the backup's may hold back otherwise, so the setup is taken as changed.
    private static bool SameServed(HarnessConfiguration read, SecretMatcher secrets, ServedFingerprint served) =>
        (secrets.Version ?? "") == served.Patterns && FingerprintDocument(read, secrets).Hash == served.Fingerprint;

    // The fingerprint with the registry's own patterns, recorded beside the built-in one when the push used them.
    private static ServedFingerprint? Served(HarnessConfiguration read, SecretMatcher secrets) =>
        ReferenceEquals(secrets, SecretMatcher.BuiltIn) ? null : new ServedFingerprint(FingerprintDocument(read, secrets).Hash, secrets.Version ?? "");

    /// <inheritdoc />
    public async Task<ConfigRun<ConfigPush>> BackUpAsync(string? registryOption, string? harnessHome, CancellationToken cancellationToken)
    {
        using var span = CliActivity.Source.StartActivity("ConfigurationService.BackUp");
        span?.SetTag(CliAttributes.ResourceKind, "snapshot");
        var run = await UnchangedAsync(registryOption, harnessHome, cancellationToken) ?? await PushAsync(registryOption, harnessHome, describe: true, cancellationToken);
        if (span is null)
            return run;

        if (run.Value is { } pushed)
        {
            span.SetTag(CliAttributes.ResourceVersion, pushed.Version);
            span.SetTag(CliAttributes.Outcome, pushed.Created ? "created" : "unchanged");
        }
        else if (run.Failure == SessionSyncFailure.Incompatible || run.Refusal?.Type == NoHarness)
        {
            span.SetTag(CliAttributes.Outcome, "skipped");
        }
        else
        {
            span.SetStatus(System.Diagnostics.ActivityStatusCode.Error);
            span.SetTag(CliAttributes.Outcome, run.Refusal is null ? "failed" : "refused");
            span.SetTag(CliAttributes.ErrorType, run.Refusal is null ? run.Failure.ToString() : run.Refusal.Type ?? "refused");
        }
        return run;
    }

    // The fingerprint of the last backup is this setup's own: the push is skipped. Nothing is asked of the registry unless the
    // last backup used the registry's own secret patterns: then they are read (once per process, as /v1/meta is) so a change
    // only they see is not missed (protostar-cli#363). Without them (signed out, offline) the built-in fingerprint decides.
    private async Task<ConfigRun<ConfigPush>?> UnchangedAsync(string? registryOption, string? harnessHome, CancellationToken cancellationToken)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException)
        {
            return null;
        }

        if (_catalog.ById(Harness) is not { } harness || harness is not IConfigurationCapability configuration || !harness.TryLocate(harnessHome, out var location))
            return null;
        if (_ledger.Get(registry, location.ConfigDir, ConfigLedger.PushSource) is not { Fingerprint: { } last } record)
            return null;

        var read = configuration.ReadConfiguration(location);
        var document = FingerprintDocument(read);
        if (document.Hash != last)
            return null;

        if (record.Served is { } served && await ServedPatternsAsync(registry, cancellationToken) is { } secrets)
        {
            if (!SameServed(read, secrets, served))
                return null;
            document = FingerprintDocument(read, secrets);
        }

        var unchanged = new ConfigPush(false, false, record.Version, document.EntryCount, document.HeldBack, read.Notes, _machine.Get(), []) { Unchanged = true };
        return new ConfigRun<ConfigPush>(unchanged, true, SessionSyncFailure.None, null, registry, null);
    }

    /// <summary>What <see cref="Changed"/> compares: the document's hash, built by a push's rules, with each local-scope MCP server under its folder.</summary>
    /// <remarks>Kept on this machine only, so the folder may be in it. With the built-in secret patterns unless <paramref name="secrets"/> are given.</remarks>
    internal static string Fingerprint(HarnessConfiguration read, SecretMatcher? secrets = null) => FingerprintDocument(read, secrets).Hash;

    // The built-in patterns unless a registry's are given.
    private static ConfigurationDocument FingerprintDocument(HarnessConfiguration read, SecretMatcher? secrets = null) =>
        ConfigurationDocument.Build(Harness, read with
        {
            Entries = [.. read.Entries, .. read.LocalMcpServers.Select(s => new HarnessConfigurationEntry($"local/{s.Folder}/{s.Name}", LocalMcpServers.Kind, s.Definition))],
        }, ignoreCase: OperatingSystem.IsWindows(), secrets: secrets);

    // The registry's own patterns, already held or read now; null when it serves none or cannot be asked (signed out, offline).
    private async Task<SecretMatcher?> ServedPatternsAsync(Uri registry, CancellationToken cancellationToken)
    {
        if (_secrets.Cached(registry) is { } cached)
            return cached;
        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return null;
        var secrets = await _secrets.ForAsync(registry, session.AccessToken, cancellationToken);
        return ReferenceEquals(secrets, SecretMatcher.BuiltIn) ? null : secrets;
    }

    /// <inheritdoc />
    public Task<ConfigRun<IReadOnlyList<RemoteSnapshot>>> ListAsync(string? registry, CancellationToken cancellationToken) =>
        RunAsync(registry, write: false, (url, token) => _api.ListSnapshotsAsync(url, token, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public async Task<ConfigRun<ConfigListing>> OtherSetupsAsync(string? registry, CancellationToken cancellationToken)
    {
        var listed = await ListAllAsync(registry, cancellationToken);
        if (!listed.Ok)
            return listed;
        var self = _machine.Get().Id;
        var (snapshots, named) = listed.Value!;
        return listed with
        {
            Value = new ConfigListing(
                [.. snapshots.Where(s => s.Harness == Harness && s.MachineId != self)],
                named is null ? null : named with { Configurations = [.. named.Configurations.Where(c => c.Harness == Harness)] }),
        };
    }

    /// <inheritdoc />
    public async Task<ConfigRun<SnapshotContent>> ShowAsync(string? registry, string machine, int? version, CancellationToken cancellationToken)
    {
        var found = await FindAsync(registry, machine, cancellationToken);
        if (!found.Ok)
            return new ConfigRun<SnapshotContent>(default, false, found.Failure, found.Detail, found.Registry, found.Refusal) { Candidates = found.Candidates };
        return await RunAsync(registry, write: false, (url, token) => _api.GetSnapshotAsync(url, token, found.Value!.MachineId, version, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigRun<ConfigDiff>> DiffAsync(string? registryOption, string? harnessHome, IReadOnlyList<ConfigSide> sides, CancellationToken cancellationToken)
    {
        HarnessConfiguration? read = null;
        if (sides.Count == 1)
        {
            if (_catalog.ById(Harness) is not { } harness || harness is not IConfigurationCapability configuration || !harness.TryLocate(harnessHome, out var location))
                return Refused<ConfigDiff>(null, "Claude Code was not found on this machine, so there is no setup to compare.", NoHarness);
            read = configuration.ReadConfiguration(location);
        }

        // Asked first, so a registry too old to diff is refused by name before machines are looked up on it.
        var capabilities = Capabilities(sides);
        var ready = await RunAsync(registryOption, write: false, (_, _) => Task.FromResult(new ConfigReply<bool>(true, null, true)), cancellationToken, capabilities);
        if (!ready.Ok)
            return new ConfigRun<ConfigDiff>(default, false, ready.Failure, ready.Detail, ready.Registry, ready.Refusal);

        var requests = new List<JsonObject>();
        foreach (var side in sides)
        {
            var resolved = await ResolveAsync(registryOption, side, cancellationToken);
            if (!resolved.Ok)
                return new ConfigRun<ConfigDiff>(default, false, resolved.Failure, resolved.Detail, resolved.Registry, resolved.Refusal) { Candidates = resolved.Candidates };
            requests.Add(resolved.Value!.Request);
        }

        return await RunAsync(registryOption, write: false, async (registry, token) =>
        {
            var left = requests[0].DeepClone().AsObject();
            if (read is null)
                return await _api.DiffAsync(registry, token, left, requests[1].DeepClone().AsObject(), cancellationToken);

            var machine = _machine.Get();
            var built = await BuildAsync(registry, token, machine.Id, read, cancellationToken);
            if (built.Refusal is not null)
                return new ConfigReply<ConfigDiff>(default, built.Refusal, false);

            // Its system goes with it, since a machine that never wrote anything (a read-only token's) is not registered,
            // and a diff registers nothing.
            var now = new JsonObject { ["machineId"] = machine.Id, ["operatingSystem"] = machine.OperatingSystem, ["document"] = built.Value!.Document.ToPush() };
            return await _api.DiffAsync(registry, token, left, now, cancellationToken);
        }, cancellationToken, capabilities);
    }

    // This machine's document as a push sends it: local-scope MCP servers placed by project, values held back, home as ~.
    private async Task<ConfigReply<BuiltDocument>> BuildAsync(Uri registry, string token, Guid machineId, HarnessConfiguration read, CancellationToken cancellationToken)
    {
        // Local-scope MCP servers are keyed by project, which only the registry can say.
        var places = await PlaceFoldersAsync(registry, token, machineId, read.LocalMcpServers.Select(s => s.Folder), cancellationToken);
        if (places.Refusal is not null)
            return new ConfigReply<BuiltDocument>(default, places.Refusal, false);
        var local = LocalMcpServers.Place(read.LocalMcpServers, places.Value!);
        var secrets = await _secrets.ForAsync(registry, token, cancellationToken);
        var document = ConfigurationDocument.Build(Harness, read with { Entries = [.. read.Entries, .. local.Entries] }, ignoreCase: OperatingSystem.IsWindows(), secrets: secrets);
        return new ConfigReply<BuiltDocument>(new BuiltDocument(document, local, secrets), null, true);
    }

    private sealed record BuiltDocument(ConfigurationDocument Document, PlacedServers Local, SecretMatcher Secrets);

    /// <inheritdoc />
    public async Task<ConfigRun<RemoteSnapshot>> FindAsync(string? registry, string machine, CancellationToken cancellationToken)
    {
        var listed = await ListAsync(registry, cancellationToken);
        if (!listed.Ok)
            return new ConfigRun<RemoteSnapshot>(default, false, listed.Failure, listed.Detail, listed.Registry, listed.Refusal);

        var snapshots = listed.Value!.Where(s => s.Harness == Harness).ToList();
        // An id is a machine's, or a snapshot's own (registry ADR 0009, from a registry that lists snapshot-ids); the two are never the same.
        var matches = Guid.TryParse(machine, out var id)
            ? snapshots.Where(s => s.MachineId == id || s.Id == id).ToList()
            : snapshots.Where(s => string.Equals(s.MachineName, machine.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            1 => new ConfigRun<RemoteSnapshot>(matches[0], true, SessionSyncFailure.None, null, listed.Registry, null),
            0 => new ConfigRun<RemoteSnapshot>(default, false, SessionSyncFailure.None, null, listed.Registry,
                new ConfigRefusal(MachineNotFound, Guid.TryParse(machine, out _)
                    ? $"No machine or snapshot with id {machine} has a snapshot here."
                    : $"No machine called '{machine}' has a snapshot.")) { Candidates = snapshots },
            _ => new ConfigRun<RemoteSnapshot>(default, false, SessionSyncFailure.None, null, listed.Registry,
                new ConfigRefusal(MachineAmbiguous, $"{matches.Count} machines are called '{machine}'. Name one by its id.")) { Candidates = matches },
        };
    }

    /// <inheritdoc />
    public Task<ConfigRun<bool>> DeleteAsync(string? registry, Guid machineId, CancellationToken cancellationToken) =>
        RunAsync(registry, write: true, (url, token) => _api.DeleteSnapshotAsync(url, token, machineId, cancellationToken), cancellationToken);

    // Asks the registry which project each folder with local-scope MCP servers is in. A folder that is gone is not asked:
    // the resolver would walk up to an ancestor, whose project is not the folder's.
    private async Task<ConfigReply<IReadOnlyDictionary<string, FolderPlace>>> PlaceFoldersAsync(
        Uri registry, string token, Guid machineId, IEnumerable<string> folders, CancellationToken cancellationToken)
    {
        var places = new Dictionary<string, FolderPlace>(StringComparer.Ordinal);
        foreach (var folder in folders.Distinct(StringComparer.Ordinal))
        {
            if (!Directory.Exists(folder))
            {
                places[folder] = new FolderPlace(folder, null, null, false, "the folder is not on this machine any more");
                continue;
            }

            var facts = _projects.Resolve(folder);
            var resolved = await _projectApi.ResolveProjectAsync(registry, token, machineId, facts, cancellationToken);
            if (!resolved.Ok)
            {
                return new ConfigReply<IReadOnlyDictionary<string, FolderPlace>>(default,
                    new ConfigRefusal(null, $"Could not ask the registry which project {folder} is in, so nothing was sent: {resolved.Error}"), false);
            }

            var main = facts.MainWorktree is { } mainWorktree && SamePath(mainWorktree, facts.Directory);
            places[folder] = resolved.Value!.ProjectId is { } id
                ? new FolderPlace(folder, id, resolved.Value.Name, main, null)
                : new FolderPlace(folder, null, null, main, "the registry has no project for it yet; backing up a session from it makes one");
        }

        return new ConfigReply<IReadOnlyDictionary<string, FolderPlace>>(places, null, true);
    }

    private static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private async Task<bool> RegisterAsync(Uri registry, string token, MachineInfo machine, CancellationToken cancellationToken)
    {
        var registered = await _machines.RegisterMachineAsync(registry, token, machine.Id, machine.Name, machine.OperatingSystem, cancellationToken);
        if (registered.Ok)
            _machine.MarkRegistered(registry);
        return registered.Ok;
    }

    // write: a read-only access token is refused here, before anything is read from or sent to the registry.
    private async Task<ConfigRun<T>> RunAsync<T>(
        string? registryOption, bool write, Func<Uri, string, Task<ConfigReply<T>>> call, CancellationToken cancellationToken, params string[] capabilities)
    {
        Uri registry;
        try
        {
            registry = RegistryEndpoint.Resolve(registryOption);
        }
        catch (FormatException ex)
        {
            return new ConfigRun<T>(default, false, SessionSyncFailure.InvalidRegistry, ex.Message, null, null);
        }

        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return new ConfigRun<T>(default, false, SessionSyncService.SessionFailure(lookup.State), lookup.Problem, registry, null);
        if (write && lookup.ReadOnly)
            return new ConfigRun<T>(default, false, SessionSyncFailure.ReadOnlyToken, null, registry, null);

        // Strict: a registry that lists no capabilities is older than snapshots, and its answer to a push could not be trusted.
        var check = await _capabilities.RequireListedAsync(registry, cancellationToken, capabilities.Length > 0 ? capabilities : [RegistryCapability.ConfigSnapshots]);
        if (!check.Ok)
            return new ConfigRun<T>(default, false, SessionSyncService.CheckFailure(check), check.Detail, registry, null);

        var reply = await call(registry, session.AccessToken);
        var failure = reply.Ok || reply.Refusal is not null ? SessionSyncFailure.None : SessionSyncFailure.RegistryUnreachable;
        return new ConfigRun<T>(reply.Value, reply.Ok, failure, null, registry, reply.Refusal);
    }

    private static ConfigRun<T> Refused<T>(Uri? registry, string title, string? type = null) =>
        new(default, false, SessionSyncFailure.None, null, registry, new ConfigRefusal(type, title));
}
