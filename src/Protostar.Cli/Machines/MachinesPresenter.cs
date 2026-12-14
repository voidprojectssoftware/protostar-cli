using System.Globalization;
using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Machines;

/// <summary>The console face of <see cref="IMachineService"/>: a table of machines, or a JSON array with <c>--json</c>.</summary>
internal static class MachinesPresenter
{
    /// <summary>Renders the machines and returns the exit code: 0, or 1 when they could not be listed.</summary>
    public static int Render(MachineListResult result, bool json, IHarnessCatalog catalog)
    {
        if (SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } failure)
        {
            if (json)
                return SessionsJson.Error(SessionsJson.Code(result.Failure)!, failure);
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(failure)}[/]");
            return 1;
        }

        var machines = result.Machines;
        if (json)
        {
            SessionsJson.WriteArray(machines.Select(Record));
            return 0;
        }

        var registry = Markup.Escape(result.Registry!.GetLeftPart(UriPartial.Authority));
        if (machines.Count == 0)
        {
            Theme.Line($"No machine has backed anything up to [{Theme.Muted}]{registry}[/] yet. Set this one up with [{Theme.Accent}]`protostar setup`[/].");
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded).AddColumns("Machine", "System", "Last seen", "Sessions", "Setup", "Memory");
        foreach (var m in machines)
        {
            table.AddRow(
                Markup.Escape(m.Machine.Name) + (m.ThisMachine ? $" [{Theme.Muted}](this machine)[/]" : ""),
                Markup.Escape(m.Machine.OperatingSystem),
                Markup.Escape(SessionsPresenter.Ago(m.Machine.LastSeenAt)),
                Sessions(m),
                !result.SnapshotsKnown ? Unknown : m.Snapshot is { } s ? $"v{s.Version}, {Markup.Escape(SessionsPresenter.Ago(s.PushedAt))}" : None,
                m.MemoryFiles switch
                {
                    null => Unknown,
                    0 => None,
                    var files => $"{SessionsPresenter.Count(files.Value, "file")} in {SessionsPresenter.Count(m.MemoryProjects, "project")}",
                });
        }

        AnsiConsole.Write(table);
        Theme.Line($"{SessionsPresenter.Count(machines.Count, "machine")} on [{Theme.Muted}]{registry}[/]. " +
            $"One machine's setup: [{Theme.Accent}]`protostar configs show --machine NAME`[/]; its sessions: [{Theme.Accent}]`protostar sessions list --machine ID`[/], with the id from [{Theme.Accent}]`protostar machines --json`[/].");
        return 0;
    }

    private static string None => $"[{Theme.Muted}]none[/]";

    // A part the registry could not be asked about: it does not offer it, or the request failed.
    private static string Unknown => $"[{Theme.Muted}]?[/]";

    private static string Sessions(MachineHoldings m) => m.Sessions switch
    {
        null => Unknown,
        0 => None,
        var n => (m.MoreSessions ? $"{n}+" : $"{n}") + (m.LastSessionAt is { } last ? $", newest {Markup.Escape(SessionsPresenter.Ago(last))}" : ""),
    };

    /// <summary>One machine as <c>machines --json</c> writes it; a part that could not be asked about is left out, as is a snapshot it has none of.</summary>
    internal static JsonObject Record(MachineHoldings m)
    {
        var record = new JsonObject
        {
            ["id"] = m.Machine.Id.ToString(),
            ["name"] = m.Machine.Name,
            ["operatingSystem"] = m.Machine.OperatingSystem,
            ["registeredAt"] = Time(m.Machine.RegisteredAt),
            ["lastSeenAt"] = Time(m.Machine.LastSeenAt),
            ["thisMachine"] = m.ThisMachine,
        };
        if (m.Sessions is { } sessions)
        {
            var held = new JsonObject { ["count"] = sessions, ["more"] = m.MoreSessions };
            if (m.LastSessionAt is { } last)
                held["lastActivityAt"] = Time(last);
            record["sessions"] = held;
        }

        if (m.Snapshot is { } s)
            record["snapshot"] = new JsonObject { ["version"] = s.Version, ["entries"] = s.Entries, ["pushedAt"] = Time(s.PushedAt) };
        if (m.MemoryFiles is { } files)
            record["memory"] = new JsonObject { ["files"] = files, ["projects"] = m.MemoryProjects };
        return record;
    }

    private static string Time(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
