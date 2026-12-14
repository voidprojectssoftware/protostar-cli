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
    /// <summary>Prints the versions, newest first, or why there are none, and returns the exit code.</summary>
    /// <remarks><c>--json</c> prints the registry's history as one object, with <c>projectName</c> when it is known.</remarks>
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

        // One word for each change, as the version list reads; a rename's names go in a note under the table.
        var table = new CliTable().Column("Version").Column("When").Column("Machine", CellFit.Text, drop: 1, max: 40).Column("Change");
        var label = MachineLabels.For(history.Versions.Where(e => MachineId(e) is not null).Select(e => (MachineId(e)!.Value, MachineName(e))));
        foreach (var entry in history.Versions)
        {
            table.AddRow(
                // A rename or delete is not a version: its number, the version current then, is muted.
                entry.IsVersion ? $"v{entry.Version}" : $"[{Theme.Muted}]v{entry.Version}[/]",
                entry.At is { } at ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : $"[{Theme.Muted}]not kept[/]",
                Machine(entry, label),
                Change(entry, table));
        }

        table.Write();

        var versions = history.Versions.Where(v => v.IsVersion).ToList();
        var command = kind == "skill" ? "skills" : "agents";
        if (history.Deleted)
        {
            AnsiConsole.MarkupLine($"Deleted from the registry with its versions. Their numbers and content hashes are kept, not their content.");
            return 0;
        }

        var count = versions.Count == 1 ? "1 version." : $"{versions.Count} versions.";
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

    // The machine's name as the registry has it now, so a rename shows everywhere (cli#309), else as it was when the version
    // was pushed, then the system it ran, where the registry kept it.
    private static string Machine(RegistryHistoryEntry entry, Func<Guid, string?, string> label)
    {
        var machine = MachineId(entry) is { } id ? $"[{Theme.Accent}]{Markup.Escape(label(id, MachineName(entry)))}[/]"
            : MachineName(entry) is { } name ? $"[{Theme.Accent}]{Markup.Escape(name)}[/]"
            : null;
        var system = entry.Provenance?.System is { } known ? $"[{Theme.Muted}]{Markup.Escape(known)}[/]" : null;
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

    private static string Change(RegistryHistoryEntry entry, CliTable table) => entry.Change switch
    {
        "renamed" => "renamed" + table.Note($"from {Markup.Escape(entry.From ?? "?")} to {Markup.Escape(entry.To ?? "?")}"),
        "deleted" => $"[{Theme.Fail}]deleted[/]",
        var change => Markup.Escape(change),
    };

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
