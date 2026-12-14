using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Agents;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Machines;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Spectre.Console;

namespace Protostar.Cli.Versions;

/// <summary>The console face of <see cref="IVersionHistoryService"/>: a skill's or agent's versions as a table, and a diff of two.</summary>
internal static class VersionHistoryPresenter
{
    /// <summary>Prints the versions, newest first, one row each, or why there are none, and returns the exit code.</summary>
    /// <remarks>
    /// A rename or delete is not a version, so it has no row: it is said in the Change of the version it happened at (registry#215).
    /// <c>--json</c> prints the history as one object, one entry per version, with <c>projectName</c> when it is known.
    /// </remarks>
    public static int RenderHistory(HistoryResult result, IHarnessCatalog catalog, bool json)
    {
        var kind = Kind(result.Find);
        if (Failure(result.Find, catalog) is { } failure)
            return Fail(failure.Code, failure.Message, json);
        if (result.History is not { } history)
            return Fail(SessionsJson.RegistryUnreachable, $"Could not list the versions: {result.Error}", json);

        var target = result.Find.Target!;
        if (json)
        {
            var record = JsonSerializer.SerializeToNode(history, TranscriptJson.Options)!.AsObject();
            if (record["id"] is { } id)
            {
                // The resource's id leads, as in every other record (registry ADR 0009).
                record.Remove("id");
                record.Insert(0, "id", id);
            }
            record["kind"] = kind;
            record["projectName"] = target.ProjectName;
            SessionsJson.WriteObject(record);
            return 0;
        }

        var scope = target.ProjectId is null ? "personal" : $"project ({target.ProjectName ?? target.ProjectId.ToString()})";
        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(history.Name)}[/]");
        Theme.Line($"[{Theme.Muted}]{kind} · {Markup.Escape(scope)} · {Markup.Escape(Authority(target.Registry))}[/]");

        // One row per version, so the rows and the count agree; a rename or delete is said on the version it happened at.
        var versions = history.Versions;
        if (versions.Count > 0)
        {
            var table = new CliTable().Column("Version").Column("When").Column("Machine", CellFit.Text, drop: 1, max: 40).Column("Change");
            var label = MachineLabels.For(versions.Where(e => MachineId(e) is not null).Select(e => (MachineId(e)!.Value, MachineName(e))));
            var systems = Systems(versions);
            foreach (var entry in versions)
            {
                table.AddRow(
                    $"v{entry.Version}",
                    entry.At is { } at ? When(at) : $"[{Theme.Muted}]not kept[/]",
                    Machine(entry, label, systems),
                    Change(entry));
            }

            table.Write();
        }

        var command = kind == "skill" ? "skills" : "agents";
        if (history.Deleted)
        {
            var when = history.DeletedAt is { } deletedAt ? $" on {When(deletedAt)}" : "";
            AnsiConsole.MarkupLine(versions.Count == 0
                ? $"Deleted from the registry{when}, from before it kept the version numbers."
                : $"Deleted from the registry{when} with its {Count(versions.Count)}. Their numbers and content hashes are kept, not their content.");
            return 0;
        }

        var count = $"{Count(versions.Count)}.";
        var show = Paste($"protostar {command} show {history.Name} --version {versions.LastOrDefault()?.Version ?? 1}");
        Theme.Line(versions.Count < 2
            ? $"{count} {show} reads it."
            : $"{count} {show} reads one. {Paste($"protostar {command} diff {history.Name} {versions[1].Version} {versions[0].Version}")} compares two.");
        return 0;
    }

    /// <summary>Prints the unified diff of the main file and lists the other files that changed, and returns the exit code.</summary>
    /// <remarks>Exits 0 whether or not the versions differ, as there is nothing for the user to fix either way.</remarks>
    public static int RenderDiff(DiffResult result, IHarnessCatalog catalog, bool json)
    {
        if (Failure(result.Find, catalog) is { } failure)
            return Fail(failure.Code, failure.Message, json);
        if (result.Error is { } error)
            return Fail(SessionsJson.NotFound, error, json);

        var target = result.Find.Target!;
        if (json)
        {
            SessionsJson.WriteObject(new JsonObject
            {
                ["kind"] = Kind(result.Find),
                ["name"] = target.Name,
                ["projectId"] = target.ProjectId?.ToString(),
                ["from"] = result.From,
                ["to"] = result.LocalPath is null ? result.To : "local",
                ["localPath"] = result.LocalPath,
                ["files"] = new JsonArray(result.Files.Select(f => (JsonNode)new JsonObject
                {
                    ["path"] = f.Path,
                    ["oldPath"] = f.OldPath,
                    ["change"] = f.Change,
                    ["diff"] = f.Lines is null ? null : new JsonArray(f.Lines.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()),
                }).ToArray()),
            });
            return 0;
        }

        var local = result.LocalPath is not null;
        var command = Kind(result.Find) == "skill" ? "skills" : "agents";
        if (result.Files.Count == 0)
        {
            AnsiConsole.MarkupLine(local
                ? $"{Theme.Done}This machine's copy of [bold]{Markup.Escape(target.Name)}[/] is the same as v{result.From} in the registry."
                : $"{Theme.Done}v{result.From} and v{result.To} of [bold]{Markup.Escape(target.Name)}[/] are the same.");
            return 0;
        }

        var main = result.Files[0];
        if (main.Lines is { } lines)
        {
            Theme.Line(ConfigurationPresenter.DiffLine($"--- {main.OldPath ?? main.Path} (v{result.From}{(local ? " in the registry" : "")})"));
            Theme.Line(ConfigurationPresenter.DiffLine($"+++ {main.Path} ({(local ? "this machine" : $"v{result.To}")})"));
            foreach (var line in lines)
                Theme.Line(ConfigurationPresenter.DiffLine(line));
        }

        var others = result.Files.Where(f => f.Lines is null).ToList();
        if (others.Count > 0)
        {
            AnsiConsole.MarkupLine(main.Lines is null ? "Files that changed:" : "Other files that changed:");
            foreach (var file in others)
                Theme.Line($"  {file.Change} {Markup.Escape(file.Path)}");
        }

        if (main.OldPath is { } moved)
            Theme.Line($"[{Theme.Muted}]The file moved from {Markup.Escape(moved)} to {Markup.Escape(main.Path)}.[/]");
        if (local)
        {
            Theme.Line($"[{Theme.Muted}]v{result.From} in the registry against this machine's copy, {Markup.Escape(CliTable.FromHome(result.LocalPath!))}.[/]");
            Theme.Line(result.LocalUnedited
                ? $"This machine's copy is unedited since it synced. {Paste($"protostar {command} pull {target.Name}")} brings it to v{result.From}."
                : $"{Paste($"protostar {command} push {target.Name}")} backs it up. {Paste($"protostar {command} pull {target.Name} --force")} takes the registry's.");
            return 0;
        }

        AnsiConsole.MarkupLine($"[{Theme.Muted}]v{result.From} against v{result.To} of {Markup.Escape(target.Name)}, secrets redacted.[/]");
        return 0;
    }

    private static string Count(int versions) => versions == 1 ? "1 version" : $"{versions} versions";

    private static string When(DateTimeOffset at) => at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    // One system per machine, so every row of a machine reads the same (registry#215): the newest version's that names the
    // release (ubuntu 22.04), else the newest's family (linux). Versions come newest first.
    private static Dictionary<Guid, string> Systems(IReadOnlyList<RegistryHistoryEntry> versions) => versions
        .Where(e => MachineId(e) is not null && e.Provenance?.System is not null)
        .GroupBy(e => MachineId(e)!.Value)
        .ToDictionary(g => g.Key, g => (g.FirstOrDefault(e => e.Provenance!.OperatingSystemVersion is not null) ?? g.First()).Provenance!.System!);

    // The machine's name as the registry has it now, so a rename shows everywhere (cli#309), else as it was when the version
    // was pushed, then the system it ran, the same in every row of that machine.
    private static string Machine(RegistryHistoryEntry entry, Func<Guid, string?, string> label, Dictionary<Guid, string> systems)
    {
        var machine = MachineId(entry) is { } id ? $"[{Theme.Accent}]{Markup.Escape(label(id, MachineName(entry)))}[/]"
            : MachineName(entry) is { } name ? $"[{Theme.Accent}]{Markup.Escape(name)}[/]"
            : null;
        var known = MachineId(entry) is { } machineId && systems.TryGetValue(machineId, out var shared) ? shared : entry.Provenance?.System;
        var system = known is not null ? $"[{Theme.Muted}]{Markup.Escape(known)}[/]" : null;
        return (machine, system) switch
        {
            ({ } m, { } s) => $"{m} {s}",
            ({ } m, null) => m,
            (null, { } s) => s,
            _ => $"[{Theme.Muted}]-[/]",
        };
    }

    private static Guid? MachineId(RegistryHistoryEntry entry) => entry.Machine?.Id ?? entry.Provenance?.MachineId;

    private static string? MachineName(RegistryHistoryEntry entry) => entry.Machine?.Name ?? entry.Provenance?.MachineName;

    // What the version did, then what happened while it was current: "renamed from reviewer", "edited, then deleted".
    private static string Change(RegistryHistoryEntry entry)
    {
        var did = entry.Change == "renamed" ? Renamed(entry.From) : Markup.Escape(entry.Change);
        var then = (entry.Events ?? []).Select(e => e.Change == "deleted" ? $"[{Theme.Fail}]deleted[/]" : Renamed(e.From)).ToList();
        return then.Count == 0 ? did : $"{did}, then {string.Join(", then ", then)}";
    }

    private static string Renamed(string? from) => from is null ? "renamed" : $"renamed from {Markup.Escape(from)}";

    private static string Kind(HistoryFind find) => find.Target?.Kind == HistoryKind.Agent || find.AgentFind is not null ? "agent" : "skill";

    // Why the skill or agent could not be read, with its --json error code; null when it was found.
    private static (string Code, string Message)? Failure(HistoryFind find, IHarnessCatalog catalog)
    {
        var kind = Kind(find);
        if (find.TooOld)
        {
            return (SessionsJson.RegistryIncompatible,
                $"{Authority(find.Registry)} does not keep version lists yet. Update the registry to list a {kind}'s versions. " +
                $"Until then, `protostar {kind}s show NAME --version N` reads one version.");
        }

        if (find.Target is not null)
            return null;
        if (find.SkillFind is { } skill)
            return (SkillJson.Code(skill.Failure) ?? SessionsJson.NotFound, SkillEditPresenter.FindFailure(skill, catalog) ?? "No such skill.");
        if (find.AgentFind is { } agent)
            return (AgentJson.Code(agent.Failure) ?? SessionsJson.NotFound, AgentEditPresenter.FindFailure(agent, catalog) ?? "No such agent.");
        return (SessionsJson.NotFound, $"No such {kind}.");
    }

    private static int Fail(string code, string message, bool json)
    {
        if (json)
            return SessionsJson.Error(code, message);
        AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
        return 1;
    }

    private static string Authority(Uri? registry) => registry?.GetLeftPart(UriPartial.Authority) ?? "The registry";

    private static string Paste(FormattableString command) => Markup.Escape(ShellWord.Inline(command));
}
