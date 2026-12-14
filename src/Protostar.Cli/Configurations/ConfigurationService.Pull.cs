using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Configurations;

/// <summary>A planned <c>configs pull</c>: what each entry would become, and what applying it needs.</summary>
/// <param name="Source">The source machine's snapshot.</param>
/// <param name="Version">The source's version the plan is of.</param>
/// <param name="ThisMachine">This machine, as the registry's diff named it (its name and operating system).</param>
/// <param name="Items">Every entry that would change, or that cannot, sorted by key.</param>
/// <param name="MissingSecrets">Values held back on the source that this machine has none for, for <c>configs secrets</c>.</param>
/// <param name="Equal">How many entries are already the same here.</param>
internal sealed record PullPlan(
    RemoteSnapshot Source, int Version, ConfigDiffSide ThisMachine, IReadOnlyList<ApplyItem> Items, IReadOnlyList<string> MissingSecrets, int Equal)
{
    internal required Uri Registry { get; init; }

    internal required HarnessLocation Location { get; init; }

    internal required string Home { get; init; }

    internal required IConfigurationCapability Harness { get; init; }

    internal required IReadOnlyDictionary<string, JsonObject> SourceEntries { get; init; }

    internal required IReadOnlyDictionary<string, JsonObject> HereEntries { get; init; }

    internal ConfigLedgerSource? Ledger { get; init; }

    /// <summary>The items <c>configs pull</c> would write with these answers.</summary>
    public IReadOnlyList<ApplyItem> Chosen(bool force, bool flagged) => Items
        .Where(i => i.Write is not null && (i.Step is ApplyStep.Add or ApplyStep.Change or ApplyStep.Remove || (force && i.Step == ApplyStep.Conflict)))
        .Where(i => flagged || i.Flags.Count == 0)
        .ToList();
}

/// <summary>What <c>configs pull</c> did.</summary>
/// <param name="Plan">The plan applied.</param>
/// <param name="Outcomes">One per entry it tried to write or remove.</param>
/// <param name="LedgerWritten">Whether the ledger was recorded; when not, the next pull cannot tell what this one wrote.</param>
/// <param name="Force">Whether conflicts were written.</param>
/// <param name="Flagged">Whether entries tied to the source's machine were written.</param>
internal sealed record ConfigPulled(PullPlan Plan, IReadOnlyList<ConfigurationWriteOutcome> Outcomes, bool LedgerWritten, bool Force, bool Flagged);

internal sealed partial class ConfigurationService
{
    /// <inheritdoc />
    public async Task<ConfigRun<PullPlan>> PlanPullAsync(string? registryOption, string? harnessHome, string machine, CancellationToken cancellationToken)
    {
        if (_catalog.ById(Harness) is not { } harness || harness is not IConfigurationCapability configuration || !harness.TryLocate(harnessHome, out var location))
            return Refused<PullPlan>(null, "Claude Code was not found on this machine, so there is no setup to apply to.");
        var read = configuration.ReadConfiguration(location);

        // Asked first, so a registry too old to diff is refused by name before machines are looked up on it.
        var ready = await RunAsync(registryOption, write: false, (_, _) => Task.FromResult(new ConfigReply<bool>(true, null, true)), cancellationToken, RegistryCapability.ConfigDiff);
        if (!ready.Ok)
            return new ConfigRun<PullPlan>(default, false, ready.Failure, ready.Detail, ready.Registry, ready.Refusal);

        var found = await FindAsync(registryOption, machine, cancellationToken);
        if (!found.Ok)
            return new ConfigRun<PullPlan>(default, false, found.Failure, found.Detail, found.Registry, found.Refusal) { Candidates = found.Candidates };
        var snapshot = found.Value!;

        return await RunAsync(registryOption, write: false, async (registry, token) =>
        {
            var self = _machine.Get();
            var built = await BuildAsync(registry, token, self.Id, read, cancellationToken);
            if (built.Refusal is not null)
                return new ConfigReply<PullPlan>(default, built.Refusal, false);
            var (document, local) = built.Value!;

            // The registry says what differs: this machine as it is now on the left, the source on the right.
            var now = new JsonObject { ["machineId"] = self.Id, ["operatingSystem"] = self.OperatingSystem, ["document"] = document.ToPush() };
            var diff = await _api.DiffAsync(registry, token, now, new JsonObject { ["machineId"] = snapshot.MachineId }, cancellationToken);
            if (!diff.Ok)
                return new ConfigReply<PullPlan>(default, diff.Refusal, false);

            // The values to write, of the very version the diff compared. Redacted, so nothing a newer pattern flags is written.
            var content = await _api.GetSnapshotAsync(registry, token, snapshot.MachineId, diff.Value!.Right.Version, cancellationToken);
            if (!content.Ok)
                return new ConfigReply<PullPlan>(default, content.Refusal, false);

            var source = ConfigApply.Entries(content.Value!.Document);
            var here = ConfigApply.Entries(JsonNode.Parse(document.Json)!.AsObject());
            var raw = read.Entries.Concat(local.Entries).GroupBy(e => e.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var ledger = _ledger.Get(registry, location.ConfigDir, LedgerSource(snapshot));
            var planned = ConfigApply.Plan(diff.Value, source, here, raw, ledger, read.Home, snapshot.MachineName);

            var placed = await PlaceLocalServersAsync(registry, token, self.Id, read, planned.Items, cancellationToken);
            if (placed.Refusal is not null)
                return new ConfigReply<PullPlan>(default, placed.Refusal, false);

            var plan = new PullPlan(snapshot, content.Value.Version, diff.Value.Left, placed.Value!, planned.MissingSecrets, diff.Value.Equal)
            {
                Registry = registry,
                Location = location,
                Home = read.Home,
                Harness = configuration,
                SourceEntries = source,
                HereEntries = here,
                Ledger = ledger,
            };
            return new ConfigReply<PullPlan>(plan, null, true);
        }, cancellationToken, RegistryCapability.ConfigDiff);
    }

    /// <inheritdoc />
    public ConfigPulled ApplyPull(PullPlan plan, bool force, bool flagged)
    {
        var chosen = plan.Chosen(force, flagged);
        var outcomes = chosen.Count == 0 ? [] : plan.Harness.WriteConfiguration(plan.Location, [.. chosen.Select(i => i.Write!)]);

        var done = outcomes.Where(o => o.Done).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        var written = ConfigApply.WrittenHashes(Harness, plan.Home, chosen.Where(i => done.Contains(i.Key)).Select(i => i.Write!), OperatingSystem.IsWindows());
        var record = ConfigApply.Ledger(plan.Source.MachineName, plan.Version, DateTimeOffset.UtcNow, plan.SourceEntries, plan.HereEntries, written, plan.Ledger) with
        {
            HeldBack = ConfigSecrets.HeldBackIn(plan.SourceEntries, key =>
                plan.Items.FirstOrDefault(i => i.Key == key)?.Write?.Folder ?? plan.Ledger?.HeldBack.FirstOrDefault(h => h.Key == key && h.Folder is not null)?.Folder),
        };
        var recorded = _ledger.Record(plan.Registry, plan.Location.ConfigDir, LedgerSource(plan.Source), record);
        return new ConfigPulled(plan, outcomes, recorded, force, flagged);
    }

    private static string LedgerSource(RemoteSnapshot snapshot) => $"machine:{snapshot.MachineId:D}";

    // A local-scope server (mcp/PROJECT/NAME) is written by `claude mcp ... --scope local` run in a checkout of its project.
    // The checkouts are the folders Claude Code has been used in; the registry says which project each is in. One with no
    // checkout here cannot be written.
    private async Task<ConfigReply<IReadOnlyList<ApplyItem>>> PlaceLocalServersAsync(
        Uri registry, string token, Guid machineId, HarnessConfiguration read, IReadOnlyList<ApplyItem> items, CancellationToken cancellationToken)
    {
        var local = items.Where(i => i.Write is not null && i.Kind == LocalMcpServers.Kind && i.Key.Split('/').Length == 3).ToList();
        if (local.Count == 0)
            return new ConfigReply<IReadOnlyList<ApplyItem>>(items, null, true);

        // Folders that already have servers first; asked one by one, and no more once every project needed has a checkout.
        var needed = local.Select(i => i.Key.Split('/')[1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = read.LocalMcpServers.Select(s => s.Folder).Concat(read.Folders).Distinct(StringComparer.Ordinal).Where(Directory.Exists);
        var found = new List<FolderPlace>();
        foreach (var folder in folders)
        {
            var place = await PlaceFoldersAsync(registry, token, machineId, [folder], cancellationToken);
            if (place.Refusal is not null)
                return new ConfigReply<IReadOnlyList<ApplyItem>>(default, place.Refusal, false);
            found.AddRange(place.Value!.Values);
            if (needed.All(id => found.Any(p => p.ProjectId?.ToString("D") is { } pid && string.Equals(pid, id, StringComparison.OrdinalIgnoreCase) && p.MainWorktree)))
                break;
        }

        var checkouts = found
            .Where(p => p.ProjectId is not null)
            .GroupBy(p => p.ProjectId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.MainWorktree).ThenBy(p => p.Folder, StringComparer.Ordinal).First().Folder);

        return new ConfigReply<IReadOnlyList<ApplyItem>>([.. items.Select(item =>
        {
            if (!local.Contains(item))
                return item;
            var parts = item.Key.Split('/');
            if (!Guid.TryParse(parts[1], out var project) || !checkouts.TryGetValue(project, out var folder))
                return item with { Step = ApplyStep.NotWritten, Write = null, Flags = [], Reason = $"this machine has no checkout of project {parts[1]} that Claude Code has been used in" };
            var previous = read.LocalMcpServers.FirstOrDefault(s => s.Folder == folder && s.Name == parts[2])?.Definition;
            return item with { Write = item.Write! with { Folder = folder, Previous = previous } };
        })], null, true);
    }
}
