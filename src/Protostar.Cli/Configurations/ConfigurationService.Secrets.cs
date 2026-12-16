using Protostar.Cli.Harness;

namespace Protostar.Cli.Configurations;

/// <summary>What <c>configs secrets</c> found: the held-back values this machine lacks, and those it cannot fill in.</summary>
/// <param name="Missing">Values to ask for, sorted by key.</param>
/// <param name="CannotFill">Values a secret pattern found, whose entry this machine lacks: listed with advice, never asked.</param>
/// <param name="Pulled">Whether any setup was pulled onto this harness folder, so a ledger was there to read.</param>
internal sealed record SecretsFound(IReadOnlyList<MissingSecret> Missing, IReadOnlyList<UnfillableSecret> CannotFill, bool Pulled)
{
    internal required HarnessLocation Location { get; init; }

    internal required HarnessConfiguration Read { get; init; }

    internal required IConfigurationCapability Harness { get; init; }
}

/// <summary>What <c>configs secrets</c> wrote.</summary>
/// <param name="Found">What was asked.</param>
/// <param name="Set">The keys written.</param>
/// <param name="Skipped">The keys left without a value, as answered.</param>
/// <param name="Outcomes">One per write, with no typed value in any command or problem.</param>
internal sealed record SecretsWritten(SecretsFound Found, IReadOnlyList<string> Set, IReadOnlyList<string> Skipped, IReadOnlyList<ConfigurationWriteOutcome> Outcomes);

internal sealed partial class ConfigurationService
{
    /// <inheritdoc />
    public SecretsFound? FindSecrets(string? harnessHome)
    {
        if (_catalog.ById(Harness) is not { } harness || harness is not IConfigurationCapability configuration || !harness.TryLocate(harnessHome, out var location))
            return null;

        var read = configuration.ReadConfiguration(location);
        var sources = _ledger.InFolder(location.ConfigDir).Values.ToList();
        var (missing, cannot) = ConfigSecrets.Find(sources.Select(s => (s.Name, s.HeldBack)), read);
        return new SecretsFound(missing, cannot, sources.Count > 0) { Location = location, Read = read, Harness = configuration };
    }

    /// <inheritdoc />
    public SecretsWritten WriteSecrets(SecretsFound found, IReadOnlyDictionary<string, string> values)
    {
        var answered = values.Where(p => p.Value.Length > 0).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var writes = ConfigSecrets.Writes(found.Missing, answered, found.Read);
        var outcomes = writes.Count == 0 ? [] : found.Harness.WriteConfiguration(found.Location, writes);

        // claude's own words come back as a problem; should it ever repeat the JSON it was given, no typed value goes with them.
        var typed = answered.Values.Distinct().OrderByDescending(v => v.Length).ToList();
        outcomes = [.. outcomes.Select(o => o with { Problem = Scrub(o.Problem, typed), Commands = [.. o.Commands.Select(c => Scrub(c, typed)!)] })];

        var done = outcomes.Where(o => o.Done).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        RecordServers(found, writes.Where(w => w.Kind == LocalMcpServers.Kind && done.Contains(w.Key)).ToList());

        var set = found.Missing.Where(m => answered.ContainsKey(m.Key) && done.Contains(m.Entry)).Select(m => m.Key).ToList();
        var skipped = found.Missing.Where(m => !answered.ContainsKey(m.Key)).Select(m => m.Key).ToList();
        return new SecretsWritten(found, set, skipped, outcomes);
    }

    // A server the last pull wrote, now with a value added, is recorded as it is now, so the next pull does not take the
    // value for a change made here and call the entry a conflict. One changed here otherwise keeps its record. configs secrets
    // asks no registry, so the hashes are the built-in patterns' (protostar-cli#363).
    private void RecordServers(SecretsFound found, IReadOnlyList<ConfigurationWrite> written)
    {
        if (written.Count == 0)
            return;

        var ignoreCase = OperatingSystem.IsWindows();
        var before = ConfigApply.WrittenHashes(Harness, found.Read.Home, written.Select(w => w with { Value = w.Previous }), ignoreCase);
        var after = ConfigApply.WrittenHashes(Harness, found.Read.Home, written, ignoreCase);
        foreach (var (key, record) in _ledger.InFolder(found.Location.ConfigDir))
        {
            var entries = record.Entries.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            var changed = false;
            foreach (var (entry, hash) in after)
            {
                if (entries.TryGetValue(entry, out var was) && was.Local == before[entry])
                {
                    entries[entry] = was with { Local = hash };
                    changed = true;
                }
            }

            if (changed)
                _ledger.Record(key, record with { Entries = entries });
        }
    }

    private static string? Scrub(string? text, IReadOnlyList<string> values) =>
        text is null ? null : values.Aggregate(text, (t, v) => t.Replace(v, ConfigApply.SecretPlaceholder, StringComparison.Ordinal));
}
