using System.Globalization;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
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

        // An MCP client the registry registered as a machine is not a computer, so it is listed apart (cli#331).
        var label = MachineLabels.For(machines.Select(m => (m.Machine.Id, (string?)m.Machine.Name)));
        var computers = machines.Where(m => !m.Machine.ConnectedApp).ToList();
        var apps = machines.Where(m => m.Machine.ConnectedApp).ToList();
        if (computers.Count > 0)
        {
            var table = ComputerTable(computers, result.SnapshotsKnown, label);
            table.Write();
            if (table.LeftOut("and --json has everything.") is { } leftOut)
                AnsiConsole.MarkupLine($"[{Theme.Muted}]{Markup.Escape(leftOut)}[/]");
            AnsiConsole.MarkupLine($"[{Theme.Muted}]{LastSeen}[/]");
        }

        if (apps.Count > 0)
        {
            if (computers.Count > 0)
                AnsiConsole.WriteLine();
            Theme.Line(Theme.Decorated ? "[bold]Connected apps[/]" : "Connected apps");
            var width = apps.Max(a => label(a.Machine.Id, a.Machine.Name).Length);
            foreach (var app in apps)
                Theme.Line($"  {Markup.Escape(label(app.Machine.Id, app.Machine.Name).PadRight(width))}  [{Theme.Muted}]last seen {Markup.Escape(SessionsPresenter.Ago(app.Machine.LastSeenAt))}[/]");
            AnsiConsole.MarkupLine($"[{Theme.Muted}]{ConnectedApps}[/]");
            if (apps.Any(a => a.Machine.Name == AuthConstants.ClientId))
                Theme.Line($"[{Theme.Muted}]{Markup.Escape(ThisCli)}[/]");
        }

        var counted = SessionsPresenter.Count(computers.Count, "machine") + (apps.Count == 0 ? "" : $" and {SessionsPresenter.Count(apps.Count, "connected app")}");
        Theme.Line($"{counted} on [{Theme.Muted}]{registry}[/]. " +
            $"[{Theme.Accent}]`protostar machines --json`[/] gives their ids, for [{Theme.Accent}]`protostar sessions list --machine ID`[/].");
        return 0;
    }

    // Memory is what each machine backed up; what it only pulled is counted apart, so a copy is never credited as a backup.
    // Counts only, so the table reads at 80 columns; --json has the times and the projects.
    private static CliTable ComputerTable(IEnumerable<MachineHoldings> machines, bool snapshotsKnown, Func<Guid, string?, string> label)
    {
        var table = new CliTable().Column("Machine").Column("System", drop: 1).Column("Last seen").Column("Sessions").Column("Setup").Column("Memory")
            .Column("Memory pulled", drop: 2);
        foreach (var m in machines)
        {
            table.AddRow(
                Markup.Escape(label(m.Machine.Id, m.Machine.Name)) + (m.ThisMachine ? $" [{Theme.Muted}](this machine)[/]" : ""),
                Markup.Escape(m.Machine.OperatingSystem),
                Markup.Escape(SessionsPresenter.Ago(m.Machine.LastSeenAt)),
                Sessions(m),
                !snapshotsKnown ? Unknown : m.Snapshot is { } s ? $"v{s.Version}" : None,
                m.MemoryFiles switch
                {
                    null => Unknown,
                    0 => None,
                    var files => SessionsPresenter.Count(files.Value, "file"),
                },
                m.MemoryFiles is null ? Unknown : m.MemoryPulled == 0 ? None : SessionsPresenter.Count(m.MemoryPulled, "file"));
        }

        return table;
    }

    /// <summary>Renders a rename and returns the exit code: 0 when the registry has the new name, otherwise 1.</summary>
    public static int RenderRename(MachineRenameResult result, IHarnessCatalog catalog)
    {
        if (SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } failure)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(failure)}[/]");
            return 1;
        }

        if (result.NoMatch)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(result.Detail!)}[/] Name one by its id:");
            var label = MachineLabels.For(result.Candidates.Select(m => (m.Id, (string?)m.Name)));
            foreach (var m in result.Candidates)
                Theme.Line($"  [{Theme.Accent}]{Markup.Escape(label(m.Id, m.Name))}[/]  [{Theme.Muted}]{m.Id}[/]");
            return 1;
        }

        var name = $"[{Theme.Accent}]{Markup.Escape(result.Name)}[/]";
        var which = result.ThisMachine ? "This machine" : "The machine";
        AnsiConsole.MarkupLine(result.Before is { } before && before.Name != result.Name
            ? $"{Theme.Done}{which} is now {name} in the registry, not {Markup.Escape(before.Name)}."
            : $"{Theme.Done}{which} is {name} in the registry.");
        Theme.Line($"[{Theme.Muted}]History, sessions and search show the new name. {Markup.Escape(ShellWord.Inline($"protostar machines"))} lists them all.[/]");
        return 0;
    }

    /// <summary>Prints <c>machines rename --json</c> and returns the exit code: the <see cref="RenameRecord"/>, or the error object.</summary>
    /// <remarks>
    /// A <c>--machine</c> that matched no machine is <c>not_found</c> and one that matched several is <c>ambiguous</c>, each with
    /// <c>candidates</c> (<c>id</c>, <c>name</c>): every machine for no match, the ones it could mean for several.
    /// </remarks>
    public static int RenderRenameJson(MachineRenameResult result, IHarnessCatalog catalog)
    {
        if (SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } failure)
            return SessionsJson.Error(SessionsJson.Code(result.Failure)!, failure);
        if (result.NoMatch)
        {
            var candidates = new JsonArray([.. result.Candidates.Select(m => (JsonNode)new JsonObject { ["id"] = m.Id.ToString(), ["name"] = m.Name })]);
            return SessionsJson.Error(result.Several ? Ambiguous : SessionsJson.NotFound, result.Detail!, extra: new JsonObject { ["candidates"] = candidates });
        }

        SessionsJson.WriteObject(RenameRecord(result));
        return 0;
    }

    /// <summary>A rename as <c>--json</c> prints it: <c>outcome</c>, <c>id</c>, <c>name</c>, <c>previousName</c> and <c>thisMachine</c>.</summary>
    /// <remarks><c>outcome</c> is <c>renamed</c>, or <c>unchanged</c> when it had the name already. <c>previousName</c> is left out for this machine before its first registration.</remarks>
    internal static JsonObject RenameRecord(MachineRenameResult result)
    {
        var record = new JsonObject
        {
            ["outcome"] = result.Before is { } before && before.Name == result.Name ? "unchanged" : "renamed",
            ["id"] = result.MachineId.ToString(),
            ["name"] = result.Name,
        };
        if (result.Before is { } previous)
            record["previousName"] = previous.Name;
        record["thisMachine"] = result.ThisMachine;
        return record;
    }

    /// <summary>The error code of a <c>--machine</c> that could mean several machines.</summary>
    internal const string Ambiguous = "ambiguous";

    /// <summary>What "last seen" means, under the table, said once (council wave 5: "1 min ago? I haven't opened that laptop").</summary>
    /// <remarks>The registry sets it when a machine first registers and moves it only when the machine sends a session or its settings.
    /// A re-registration or a rename leaves it alone (registry#234).</remarks>
    internal const string LastSeen = "Last seen: when the machine last sent the registry a backup.";

    /// <summary>What a connected app is, under their list.</summary>
    internal const string ConnectedApps = "A connected app is a program signed in to the registry's MCP tools.\nWhat it writes is filed under its name.";

    /// <summary>
    /// What the connected app named after this CLI's OAuth client is: the <c>/mcp</c> sign-in <c>auth login</c> makes, which the
    /// registry files apart from the machine it came from (registry#220).
    /// </summary>
    internal const string ThisCli = $"{AuthConstants.ClientId} is not another computer.\nIt is the sign-in `protostar mcp` uses, made by `protostar auth login`.";

    private static string None => $"[{Theme.Muted}]none[/]";

    // A part the registry could not be asked about: it does not offer it, or the request failed.
    private static string Unknown => $"[{Theme.Muted}]?[/]";

    private static string Sessions(MachineHoldings m) => m.Sessions switch
    {
        null => Unknown,
        0 => None,
        var n => m.MoreSessions ? $"{n}+" : $"{n}",
    };

    /// <summary>One machine as <c>machines --json</c> writes it; a part that could not be asked about is left out, as is a snapshot it has none of.</summary>
    /// <remarks><c>kind</c> is <c>computer</c>, or <c>mcp-client</c> for a connected app, which the table lists apart.</remarks>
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
            ["kind"] = m.Machine.ConnectedApp ? RemoteMachine.ConnectedAppSystem : "computer",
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
            record["memory"] = new JsonObject { ["files"] = files, ["projects"] = m.MemoryProjects, ["pulled"] = m.MemoryPulled };
        return record;
    }

    private static string Time(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
