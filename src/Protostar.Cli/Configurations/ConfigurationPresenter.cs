using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Configurations;

/// <summary>The console face of <see cref="IConfigurationService"/>.</summary>
internal static partial class ConfigurationPresenter
{
    /// <summary>The <c>--json</c> error code for a request the registry refused.</summary>
    private const string Refused = "refused";

    // How many held-back values a push names before counting the rest.
    private const int Named = 5;

    public static int RenderPushed(ConfigRun<ConfigPush> run, IHarnessCatalog catalog)
    {
        if (run.Refusal?.Secrets is { Count: > 0 } secrets)
        {
            // Only an older CLI, or a pattern the registry has and this CLI lacks, gets here: the values are still on this machine.
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not backed up: the registry found values it never stores. Nothing was stored.[/]");
            foreach (var secret in secrets)
                Theme.Line($"  {Markup.Escape(secret.Key)}  [{Theme.Muted}]{Markup.Escape(secret.Type)}[/]");
            Theme.Line($"Move each into an environment variable the setting or script reads, or update protostar with {Command("protostar update")}.");
            return 1;
        }

        if (Failed(run, catalog) is { } failed)
            return failed;

        var push = run.Value!;
        foreach (var note in push.Notes)
            Theme.Line($"{Theme.Warning}[{Theme.Warn}]{Markup.Escape(note)}[/]");

        var entries = $"{push.Entries} {(push.Entries == 1 ? "entry" : "entries")}";
        AnsiConsole.MarkupLine(push switch
        {
            { Sent: false } or { Created: false } => $"{Theme.Done}Already backed up: this machine's Claude Code setup is version {push.Version}, {entries}.",
            _ => $"{Theme.Done}Backed up this machine's Claude Code setup as version {push.Version}, {entries}.",
        });

        if (push.HeldBack.Count > 0)
        {
            var named = push.HeldBack.Take(Named).Select(h => $"{h.Key} ({h.Reason})");
            var rest = push.HeldBack.Count > Named ? $" and {push.HeldBack.Count - Named} more" : "";
            Theme.Line($"  Kept on this machine, sent by name only: {Markup.Escape(string.Join(", ", named))}{rest}.");
        }

        foreach (var folder in push.Skipped)
        {
            var servers = string.Join(", ", folder.Servers);
            Theme.Line($"{Theme.Warning}[{Theme.Warn}]Not backed up: the MCP servers of {Markup.Escape(folder.Folder)} ({Markup.Escape(servers)}), because {Markup.Escape(folder.Reason)}.[/]");
        }

        return 0;
    }

    /// <summary>Lists every machine's snapshot, then the named configurations when the registry has them.</summary>
    public static int RenderList(ConfigRun<ConfigListing> run, bool json, Guid thisMachine, IHarnessCatalog catalog)
    {
        if (Failed(run, catalog, json) is { } failed)
            return failed;

        var snapshots = run.Value!.Snapshots;
        var named = run.Value.Configurations;
        if (json)
        {
            var listed = new JsonObject
            {
                ["snapshots"] = new JsonArray([.. snapshots.Select(s => Record(s, s.MachineId == thisMachine))]),
            };
            if (named is not null)
                listed["configurations"] = new JsonArray([.. named.Configurations.Select(Record)]);
            SessionsJson.WriteObject(listed);
            return 0;
        }

        if (snapshots.Count == 0)
            Theme.Line($"No machine has a snapshot yet. Back this one up with {Command("protostar configs push")}.");
        else
            SnapshotTable(snapshots, thisMachine).Write();

        if (named is null)
            return 0;
        AnsiConsole.WriteLine();
        if (named.Configurations.Count == 0)
        {
            Theme.Line($"No named configurations yet. Make one from a machine's snapshot with {Command("protostar configs create NAME --from-machine MACHINE")}.");
            return 0;
        }

        var configurations = new CliTable().Column("Configuration").Column("Version").Column("Entries", drop: 1).Column("Saved");
        foreach (var c in named.Configurations)
            configurations.AddRow($"[{Theme.Accent}]{Markup.Escape(c.Name)}[/]", $"{c.Version}", $"{c.Entries}", c.PushedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        configurations.Write();
        return 0;
    }

    private static CliTable SnapshotTable(IReadOnlyList<RemoteSnapshot> snapshots, Guid thisMachine)
    {
        var table = new CliTable().Column("Machine").Column("System", drop: 1).Column("Version").Column("Entries", drop: 2).Column("Backed up");
        foreach (var s in snapshots)
        {
            // The snapshot's id is in --json and `configs show`, as the machine's is: a whole id does not fit this table at 80 columns.
            var name = Markup.Escape(s.MachineName) + (s.MachineId == thisMachine ? $" [{Theme.Muted}](this machine)[/]" : "");
            table.AddRow(name, Markup.Escape(s.OperatingSystem), $"{s.Version}", $"{s.Entries}", s.PushedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }

        return table;
    }

    public static int RenderShow(ConfigRun<SnapshotContent> run, bool json, IHarnessCatalog catalog)
    {
        if (Failed(run, catalog, json) is { } failed)
            return failed;

        var content = run.Value!;
        if (json)
        {
            SessionsJson.WriteObject(JsonSerializer.SerializeToNode(content, TranscriptJson.Options)!);
            return 0;
        }

        AnsiConsole.MarkupLine(
            $"[{Theme.Accent}]{Markup.Escape(content.MachineName)}[/] ({Markup.Escape(content.OperatingSystem)}), version {content.Version}, " +
            $"backed up {content.PushedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}" +
            (PushedFrom(content.Provenance) is { } from ? $" from {Markup.Escape(from)}" : "") + "." +
            (content.Id is { } id ? $" [{Theme.Muted}]Snapshot id {id}.[/]" : ""));
        var table = new CliTable().Column("Entry").Column("Kind", drop: 1).Column("Value", CellFit.Text, min: 16);
        foreach (var entry in content.Document["entries"]?.AsArray().OfType<JsonObject>() ?? [])
            table.AddRow(Markup.Escape(entry["key"]?.GetValue<string>() ?? ""), Markup.Escape(entry["kind"]?.GetValue<string>() ?? ""), Summary(entry));
        table.Write();
        return 0;
    }

    // The machine and system the version came from when it was pushed (registry ADR 0012); null from a registry that does not say,
    // or for a version from before it kept this, which has only the machine id the header already names.
    private static string? PushedFrom(RegistryProvenance? provenance) =>
        provenance is { MachineName: not null } or { System: not null } ? RegistryProvenance.Compact(provenance) : null;

    /// <summary>Says what a delete would do and asks to go ahead; returns <c>null</c> to go ahead, otherwise the exit code.</summary>
    /// <param name="found">The snapshot to delete, or why there is none.</param>
    /// <param name="yes"><c>--yes</c>: go ahead without asking.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <param name="catalog">The harnesses, for failure messages.</param>
    /// <param name="json"><c>--json</c>, which comes with <c>--yes</c>: a failure is the error object, and nothing else is printed.</param>
    public static int? ConfirmDelete(ConfigRun<RemoteSnapshot> found, bool yes, bool inputRedirected, IHarnessCatalog catalog, bool json = false)
    {
        if (Failed(found, catalog, json) is { } failed)
            return failed;
        if (json)
            return null;

        var snapshot = found.Value!;
        var view = new PlanView($"This deletes the snapshot of [{Theme.Accent}]{Markup.Escape(snapshot.MachineName)}[/].")
            .Group("From the registry", new PlanItem(snapshot.Version == 1 ? "its only version" : $"all {snapshot.Version} versions"))
            .Note("The machine and its files are not touched.");
        return AskToDelete(view, yes, inputRedirected, $"Delete the snapshot of [{Theme.Accent}]{Markup.Escape(snapshot.MachineName)}[/]?");
    }

    /// <summary>Shows a delete's plan and asks about it: <c>null</c> to go ahead, otherwise the exit code; with <paramref name="yes"/> it only shows it.</summary>
    internal static int? AskToDelete(PlanView view, bool yes, bool inputRedirected, string question)
    {
        if (yes)
        {
            view.Print();
            return null;
        }
        if (inputRedirected)
        {
            view.Print();
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not deleted: confirmation is needed and {Terminal.WhyNotAsked}. Pass --yes to delete without asking.[/]");
            return 1;
        }

        if (view.Ask(question, yesByDefault: false))
            return null;
        AnsiConsole.MarkupLine("Not deleted.");
        return 0;
    }

    /// <summary>Says the snapshot is deleted, or with <paramref name="json"/> prints its record with <c>"type":"snapshot"</c>, and returns the exit code.</summary>
    public static int RenderDeleted(RemoteSnapshot snapshot, ConfigRun<bool> run, IHarnessCatalog catalog, bool json = false)
    {
        if (Failed(run, catalog, json) is { } failed)
            return failed;
        if (json)
            return Deleted("snapshot", Record(snapshot, thisMachine: false));
        AnsiConsole.MarkupLine($"{Theme.Done}Deleted the snapshot of [{Theme.Accent}]{Markup.Escape(snapshot.MachineName)}[/].");
        return 0;
    }

    /// <summary>Shows the registry's diff: what is only on one side, what differs and how, and what is tied to its machine.</summary>
    /// <remarks>
    /// The registry has classified every entry (ADR 0007); this only lays it out. A changed value shows both sides; a changed
    /// file shows its line diff when the registry made one. <c>--json</c> prints the registry's answer as it came.
    /// </remarks>
    public static int RenderDiff(ConfigRun<ConfigDiff> run, bool json, IHarnessCatalog catalog)
    {
        if (run.Refusal?.Secrets is { Count: > 0 } secrets && !json)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not compared: the registry found values in this machine's setup it never takes.[/]");
            foreach (var secret in secrets)
                Theme.Line($"  {Markup.Escape(secret.Key)}  [{Theme.Muted}]{Markup.Escape(secret.Type)}[/]");
            Theme.Line($"Update protostar with {Command("protostar update")}.");
            return 1;
        }

        if (Failed(run, catalog, json) is { } failed)
            return failed;

        var diff = run.Value!;
        if (json)
        {
            SessionsJson.WriteObject(diff.Json);
            return 0;
        }

        var left = SideName(diff.Left);
        var right = SideName(diff.Right);
        AnsiConsole.MarkupLine($"Comparing {SideTitle(diff.Left)} with {SideTitle(diff.Right)}.");

        foreach (var (change, heading) in new[] { ("only-left", $"Only on {left}:"), ("only-right", $"Only on {right}:"), ("changed", "Different:") })
        {
            var entries = diff.Entries.Where(e => e.Change == change).ToList();
            if (entries.Count == 0)
                continue;

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine(Markup.Escape(heading));
            foreach (var entry in entries)
            {
                if (change == "changed")
                {
                    Theme.Line($"  {Markup.Escape(entry.Key)}");
                    if (entry.TextDiff is { Length: > 0 } text)
                    {
                        foreach (var line in text.TrimEnd('\n').Split('\n'))
                            Theme.Line($"    {DiffLine(line)}");
                    }
                    else
                    {
                        var width = Math.Max(left.Length, right.Length);
                        Theme.Line($"    [{Theme.Muted}]{Markup.Escape(left.PadRight(width))}[/]  {Value(entry.Left!)}");
                        Theme.Line($"    [{Theme.Muted}]{Markup.Escape(right.PadRight(width))}[/]  {Value(entry.Right!)}");
                    }
                }
                else
                {
                    Theme.Line($"  {Markup.Escape(entry.Key)}  {Value((entry.Left ?? entry.Right)!)}");
                }

                foreach (var mark in entry.MachineSpecific)
                    Theme.Line($"    [{Theme.Warn}]machine-specific on {Markup.Escape(mark.Side == "left" ? left : right)}: {Markup.Escape(mark.Reason)}[/]");
            }
        }

        var counts = new[]
        {
            (diff.Entries.Count(e => e.Change == "only-left"), $"only on {left}"),
            (diff.Entries.Count(e => e.Change == "only-right"), $"only on {right}"),
            (diff.Entries.Count(e => e.Change == "changed"), "different"),
            (diff.Equal, "the same"),
        }.Where(c => c.Item1 > 0).Select(c => $"{c.Item1} {c.Item2}");
        var marked = diff.Entries.Count(e => e.MachineSpecific.Count > 0);
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine(diff.Entries.Count == 0
            ? $"{Theme.Done}No differences: {diff.Equal} {(diff.Equal == 1 ? "entry is" : "entries are")} the same."
            : $"{Theme.Done}{Markup.Escape(string.Join(", ", counts))}." + (marked > 0 ? $" {marked} tied to {(marked == 1 ? "its" : "their")} machine." : ""));
        return 0;

        static string SideName(ConfigDiffSide side) => side.Configuration ?? (side.Version is null ? "this machine" : side.MachineName!);

        static string SideTitle(ConfigDiffSide side) => side switch
        {
            { Configuration: { } named } => $"the configuration [{Theme.Accent}]{Markup.Escape(named)}[/] (version {side.Version})",
            { Version: { } version } => $"[{Theme.Accent}]{Markup.Escape(side.MachineName!)}[/] ({Markup.Escape(side.OperatingSystem)}, version {version})",
            _ => Now(side),
        };

        static string Now(ConfigDiffSide side) => side.MachineName is null or "this machine"
            ? $"this machine as it is now ({Markup.Escape(side.OperatingSystem)}, not stored)"
            : $"this machine as it is now ([{Theme.Accent}]{Markup.Escape(side.MachineName)}[/], {Markup.Escape(side.OperatingSystem)}, not stored)";
    }

    // A line of a unified diff, coloured by what it does; the leading +, - or space says the same without colour.
    internal static string DiffLine(string line) => line switch
    {
        _ when line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal) => $"[{Theme.Muted}]{Markup.Escape(line)}[/]",
        _ when line.StartsWith("@@", StringComparison.Ordinal) => $"[{Theme.Muted}]{Markup.Escape(line)}[/]",
        _ when line.StartsWith('+') => $"[{Theme.Ok}]{Markup.Escape(line)}[/]",
        _ when line.StartsWith('-') => $"[{Theme.Fail}]{Markup.Escape(line)}[/]",
        _ => Markup.Escape(line),
    };

    // An entry's value in full on one line, for a diff: held back, a file's hash and size, or the value's JSON.
    private static string Value(JsonObject entry)
    {
        if (entry["heldBack"] is JsonValue held && held.TryGetValue<bool>(out var isHeld) && isHeld)
            return $"[{Theme.Muted}]held back{(entry["secretType"] is { } type ? $" ({Markup.Escape(type.ToString())})" : "")}[/]";
        if (entry["kind"]?.GetValue<string>() == "file")
        {
            var hash = entry["sha256"]?.GetValue<string>() is { Length: >= 12 } sha ? sha[..12] : "?";
            return $"[{Theme.Muted}]{entry["size"]} bytes, sha256 {hash}{(entry["executable"] is not null ? ", executable" : "")}[/]";
        }

        return Markup.Escape(entry["value"]?.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "null");
    }

    /// <summary>One <c>configs list --json</c> record.</summary>
    internal static JsonObject Record(RemoteSnapshot s, bool thisMachine)
    {
        var record = new JsonObject
        {
            ["id"] = s.Id,
            ["machineId"] = s.MachineId,
            ["machineName"] = s.MachineName,
            ["operatingSystem"] = s.OperatingSystem,
            ["harness"] = s.Harness,
            ["version"] = s.Version,
            ["entries"] = s.Entries,
            ["size"] = s.Size,
            ["documentHash"] = s.DocumentHash,
            ["pushedAt"] = s.PushedAt,
            ["thisMachine"] = thisMachine,
        };
        if (RegistryProvenance.Json(s.Provenance) is { } provenance)
            record["provenance"] = provenance;
        return record;
    }

    // The --json record of a delete: what was deleted, as the list prints it, with its type first.
    private static int Deleted(string type, JsonObject record)
    {
        record.Insert(0, "type", type);
        SessionsJson.WriteObject(record);
        return 0;
    }

    // An entry's value in a few words: held back, a file's size, or the value's JSON cut short.
    private static string Summary(JsonObject entry)
    {
        if (entry["heldBack"] is JsonValue held && held.TryGetValue<bool>(out var isHeld) && isHeld)
            return $"[{Theme.Muted}]held back{(entry["secretType"] is { } type ? $" ({Markup.Escape(type.ToString())})" : "")}[/]";
        if (entry["kind"]?.GetValue<string>() == "file")
            return $"[{Theme.Muted}]{entry["size"]} bytes{(entry["executable"] is not null ? ", executable" : "")}[/]";

        var json = entry["value"]?.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "null";
        return Markup.Escape(json.Length > 60 ? json[..59] + "…" : json);
    }

    private static int? Failed<T>(ConfigRun<T> run, IHarnessCatalog catalog, bool json = false)
    {
        if (run.Ok)
            return null;

        var message = run.Refusal?.Title ?? SessionsPresenter.FailureMessage(run.Failure, run.Detail, run.Registry, catalog)!;
        var notFound = run.Refusal?.Type is ConfigurationService.MachineNotFound or ConfigRefusal.UnknownSnapshot or ConfigRefusal.UnknownConfiguration;
        if (json)
        {
            var extra = run.Candidates.Count == 0 ? null : new JsonObject { ["candidates"] = new JsonArray([.. run.Candidates.Select(c => Record(c, false))]) };
            return SessionsJson.Error(
                run.Refusal is { } refusal ? notFound ? SessionsJson.NotFound : refusal.Type == ConfigurationService.MachineAmbiguous ? SessionsJson.AmbiguousId : Refused : SessionsJson.Code(run.Failure)!,
                message, extra: extra);
        }

        AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(message)}[/]");
        if (run.Candidates.Count > 0)
        {
            AnsiConsole.MarkupLine(run.Refusal?.Type == ConfigurationService.MachineAmbiguous ? "Name one of them by its id:" : "These machines have one:");
            foreach (var c in run.Candidates)
                Theme.Line($"  [{Theme.Accent}]{Markup.Escape(c.MachineName)}[/]  [{Theme.Muted}]{c.MachineId}[/]");
        }
        else if (run.Refusal?.Type == ConfigRefusal.UnknownConfiguration)
        {
            Theme.Line($"{Command("protostar configs list")} shows the configurations there are. A machine is named with --machine.");
        }
        else if (notFound)
        {
            Theme.Line($"{Command("protostar configs list")} shows the machines that have one.");
        }

        return 1;
    }

    private static string Command(string command) => $"[{Theme.Accent}]`{Markup.Escape(command)}`[/]";
}
