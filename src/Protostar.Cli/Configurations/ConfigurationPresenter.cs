using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Configurations;

/// <summary>The console face of <see cref="IConfigurationService"/>.</summary>
internal static class ConfigurationPresenter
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

    public static int RenderList(ConfigRun<IReadOnlyList<RemoteSnapshot>> run, bool json, Guid thisMachine, IHarnessCatalog catalog)
    {
        if (Failed(run, catalog, json) is { } failed)
            return failed;

        var snapshots = run.Value!;
        if (json)
        {
            SessionsJson.WriteObject(new JsonObject
            {
                ["snapshots"] = new JsonArray([.. snapshots.Select(s => Record(s, s.MachineId == thisMachine))]),
            });
            return 0;
        }

        if (snapshots.Count == 0)
        {
            Theme.Line($"No machine has a snapshot yet. Back this one up with {Command("protostar config push")}.");
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded).AddColumns("Machine", "System", "Version", "Entries", "Backed up");
        foreach (var s in snapshots)
        {
            var name = Markup.Escape(s.MachineName) + (s.MachineId == thisMachine ? $" [{Theme.Muted}](this machine)[/]" : "");
            table.AddRow(name, Markup.Escape(s.OperatingSystem), $"{s.Version}", $"{s.Entries}", s.PushedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }

        AnsiConsole.Write(table);
        return 0;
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
            $"backed up {content.PushedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}.");
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Entry", "Kind", "Value");
        foreach (var entry in content.Document["entries"]?.AsArray().OfType<JsonObject>() ?? [])
            table.AddRow(Markup.Escape(entry["key"]?.GetValue<string>() ?? ""), Markup.Escape(entry["kind"]?.GetValue<string>() ?? ""), Summary(entry));
        AnsiConsole.Write(table);
        return 0;
    }

    /// <summary>Says what a delete would do and asks to go ahead; returns <c>null</c> to go ahead, otherwise the exit code.</summary>
    /// <param name="found">The snapshot to delete, or why there is none.</param>
    /// <param name="yes"><c>--yes</c>: go ahead without asking.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <param name="catalog">The harnesses, for failure messages.</param>
    public static int? ConfirmDelete(ConfigRun<RemoteSnapshot> found, bool yes, bool inputRedirected, IHarnessCatalog catalog)
    {
        if (Failed(found, catalog) is { } failed)
            return failed;

        var snapshot = found.Value!;
        AnsiConsole.MarkupLine(
            $"This deletes the snapshot of [{Theme.Accent}]{Markup.Escape(snapshot.MachineName)}[/] and its {snapshot.Version} " +
            $"version{(snapshot.Version == 1 ? "" : "s")}. The machine and its files are not touched.");
        if (yes)
            return null;
        if (inputRedirected)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not deleted: confirmation is needed and there is no terminal to ask on. Pass --yes to delete without asking.[/]");
            return 1;
        }

        if (AnsiConsole.Confirm($"Delete the snapshot of [{Theme.Accent}]{Markup.Escape(snapshot.MachineName)}[/]?", defaultValue: false))
            return null;
        AnsiConsole.MarkupLine("Not deleted.");
        return 0;
    }

    public static int RenderDeleted(RemoteSnapshot snapshot, ConfigRun<bool> run, IHarnessCatalog catalog)
    {
        if (Failed(run, catalog) is { } failed)
            return failed;
        AnsiConsole.MarkupLine($"{Theme.Done}Deleted the snapshot of [{Theme.Accent}]{Markup.Escape(snapshot.MachineName)}[/].");
        return 0;
    }

    /// <summary>One <c>config list --json</c> record.</summary>
    internal static JsonObject Record(RemoteSnapshot s, bool thisMachine) => new()
    {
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
        var notFound = run.Refusal?.Type is ConfigurationService.MachineNotFound or ConfigRefusal.UnknownSnapshot;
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
        else if (notFound)
        {
            Theme.Line($"{Command("protostar config list")} shows the machines that have one.");
        }

        return 1;
    }

    private static string Command(string command) => $"[{Theme.Accent}]`{Markup.Escape(command)}`[/]";
}
