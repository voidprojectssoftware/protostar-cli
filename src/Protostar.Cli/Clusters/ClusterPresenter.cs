using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Clusters;

/// <summary>The console face of <see cref="IClusterService"/>.</summary>
internal static class ClusterPresenter
{
    /// <summary>The <c>--json</c> error code for a request the registry refused.</summary>
    private const string Refused = "refused";

    public static int RenderList(ClusterRun<IReadOnlyList<RemoteCluster>> run, bool json, IHarnessCatalog catalog)
    {
        if (Failed(run, catalog, json) is { } failed)
            return failed;

        var clusters = run.Value!;
        if (json)
        {
            SessionsJson.WriteArray(clusters.Select(c => JsonSerializer.SerializeToNode(c, TranscriptJson.Options)!));
            return 0;
        }

        if (clusters.Count == 0)
        {
            Theme.Line($"No clusters. Create one with {Command("protostar clusters create NAME")}.");
            return 0;
        }

        var table = new CliTable().Column("Cluster").Column("Skills").Column("Agents").Column("Projects").Column("Configuration");
        foreach (var c in clusters)
            table.AddRow(Markup.Escape(c.Name), $"{c.Skills.Count}", $"{c.Agents.Count}", $"{c.Projects.Count}", Markup.Escape(c.Configurations.FirstOrDefault()?.Name ?? "none"));
        table.Write();
        return 0;
    }

    public static int RenderShow(ClusterRun<RemoteCluster> run, bool json, IHarnessCatalog catalog)
    {
        if (Failed(run, catalog, json) is { } failed)
            return failed;

        var cluster = run.Value!;
        if (json)
        {
            SessionsJson.WriteObject(JsonSerializer.SerializeToNode(cluster, TranscriptJson.Options)!);
            return 0;
        }

        AnsiConsole.MarkupLine($"{Name(cluster.Name)} holds {Contents(cluster)}.");
        if (Size(cluster) == 0)
        {
            AddHint(cluster);
            return 0;
        }

        var table = new CliTable().Column("Kind").Column("Name");
        foreach (var (kind, members) in new[] { ("skill", cluster.Skills), ("agent", cluster.Agents), ("project", cluster.Projects), ("configuration", cluster.Configurations) })
            foreach (var member in members)
                table.AddRow(kind, Markup.Escape(member.Name));
        table.Write();
        return 0;
    }

    /// <summary>Says the cluster was made, or with <paramref name="json"/> prints its record as <c>clusters show --json</c> does, and returns the exit code.</summary>
    public static int RenderCreated(ClusterRun<RemoteCluster> run, IHarnessCatalog catalog, bool json = false)
    {
        if (Failed(run, catalog, json) is { } failed)
            return failed;
        if (json)
        {
            SessionsJson.WriteObject(Record(run.Value!));
            return 0;
        }

        AnsiConsole.MarkupLine($"{Theme.Done}Created the cluster {Name(run.Value!.Name)}. It is empty.");
        AddHint(run.Value);
        return 0;
    }

    /// <summary>Says the cluster was renamed, or with <paramref name="json"/> prints its record and <c>previousName</c>, and returns the exit code.</summary>
    public static int RenderRenamed(string name, ClusterRun<RemoteCluster> run, IHarnessCatalog catalog, bool json = false)
    {
        if (Failed(run, catalog, json) is { } failed)
            return failed;
        if (json)
        {
            SessionsJson.WriteObject(RenamedRecord(name, run.Value!));
            return 0;
        }

        AnsiConsole.MarkupLine($"{Theme.Done}Renamed the cluster {Name(name)} to {Name(run.Value!.Name)}. It holds {Contents(run.Value)}.");
        return 0;
    }

    /// <summary>Says what a delete would do and asks to go ahead; returns <c>null</c> to go ahead, otherwise the exit code.</summary>
    /// <param name="found">The cluster to delete, or why there is none.</param>
    /// <param name="yes"><c>--yes</c>: go ahead without asking.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <param name="json"><c>--json</c>, which comes with <c>--yes</c>: a failure is the error object, and nothing else is printed.</param>
    public static int? ConfirmDelete(ClusterRun<RemoteCluster> found, bool yes, bool inputRedirected, IHarnessCatalog catalog, bool json = false)
    {
        if (Failed(found, catalog, json) is { } failed)
            return failed;
        if (json)
            return null;

        var cluster = found.Value!;
        var view = new PlanView($"This deletes the cluster {Name(cluster.Name)}.").Note(Markup.Escape(Staying(cluster)));
        return Configurations.ConfigurationPresenter.AskToDelete(view, yes, inputRedirected, $"Delete the cluster {Name(cluster.Name)}?");
    }

    /// <summary>Says the cluster is deleted, or with <paramref name="json"/> prints its record as it was, and returns the exit code.</summary>
    public static int RenderDeleted(RemoteCluster cluster, ClusterRun<bool> run, IHarnessCatalog catalog, bool json = false)
    {
        if (Failed(run, catalog, json) is { } failed)
            return failed;
        if (json)
        {
            // Every delete's object starts with its type, so one script can read them all.
            var record = JsonSerializer.SerializeToNode(cluster, TranscriptJson.Options)!.AsObject();
            record.Insert(0, "type", "cluster");
            SessionsJson.WriteObject(record);
            return 0;
        }
        AnsiConsole.MarkupLine($"{Theme.Done}Deleted the cluster {Name(cluster.Name)}.");
        return 0;
    }

    public static int RenderAdded(ClusterRun<ClusterChange> run, ClusterMembersCommandLine typed, IHarnessCatalog catalog, bool json = false) =>
        RenderChange(run, typed, "Added", "Already in it", catalog, json);

    public static int RenderRemoved(ClusterRun<ClusterChange> run, ClusterMembersCommandLine typed, IHarnessCatalog catalog, bool json = false) =>
        RenderChange(run, typed, "Removed", "Not in it", catalog, json);

    /// <summary>A cluster as <c>clusters show --json</c> prints it.</summary>
    internal static JsonObject Record(RemoteCluster cluster) => JsonSerializer.SerializeToNode(cluster, TranscriptJson.Options)!.AsObject();

    /// <summary>What <c>clusters rename --json</c> prints: the cluster's <see cref="Record"/> under its new name, then <c>previousName</c>.</summary>
    internal static JsonObject RenamedRecord(string previousName, RemoteCluster cluster)
    {
        var record = Record(cluster);
        record["previousName"] = previousName;
        return record;
    }

    /// <summary>What <c>clusters add --json</c> and <c>clusters remove --json</c> print.</summary>
    /// <remarks>
    /// <c>cluster</c> is the cluster afterwards, as <see cref="Record"/>; <c>changed</c> the items added or removed and
    /// <c>unchanged</c> those already in it, or not in it to remove, each <c>kind</c> (when known) and <c>name</c>; <c>created</c>
    /// is <c>true</c> when <c>add</c> made the cluster first.
    /// </remarks>
    internal static JsonObject ChangeRecord(ClusterChange change)
    {
        var record = new JsonObject
        {
            ["cluster"] = Record(change.Cluster),
            ["changed"] = JsonSerializer.SerializeToNode(change.Changed, TranscriptJson.Options),
            ["unchanged"] = JsonSerializer.SerializeToNode(change.Unchanged, TranscriptJson.Options),
        };
        if (change.Created)
            record["created"] = true;
        return record;
    }

    /// <summary>The error object of an item the registry refused, with <c>item</c>, and <c>candidates</c> or <c>configuration</c> when it gave them.</summary>
    /// <remarks>A name that could mean several items is <c>ambiguous</c>; anything else, <c>refused</c>.</remarks>
    internal static (string Code, JsonObject Extra) RefusedItem(ClusterRefusal refusal)
    {
        var extra = new JsonObject { ["item"] = JsonSerializer.SerializeToNode(refusal.Item, TranscriptJson.Options) };
        if (refusal.Candidates is { Count: > 0 } candidates)
            extra["candidates"] = JsonSerializer.SerializeToNode(candidates.Select(c => new { c.Kind, c.Id, c.Name }), TranscriptJson.Options);
        if (refusal.Configuration is { } carried)
            extra["configuration"] = JsonSerializer.SerializeToNode(carried, TranscriptJson.Options);
        return (refusal.Type == ClusterRefusal.ItemAmbiguous ? Ambiguous : Refused, extra);
    }

    /// <summary>The <c>--json</c> error code of an item name that could mean several.</summary>
    private const string Ambiguous = "ambiguous";

    private static int RenderChange(ClusterRun<ClusterChange> run, ClusterMembersCommandLine typed, string changed, string unchanged, IHarnessCatalog catalog, bool json)
    {
        if (run.Refusal is { Item: not null } refusal)
        {
            if (!json)
                return RenderRefusedItem(refusal, typed);
            var (code, extra) = RefusedItem(refusal);
            return SessionsJson.Error(code, $"{refusal.Title} Nothing changed.", extra: extra);
        }

        if (Failed(run, catalog, json) is { } failed)
            return failed;
        if (json)
        {
            SessionsJson.WriteObject(ChangeRecord(run.Value!));
            return 0;
        }

        var change = run.Value!;
        if (change.Created)
            AnsiConsole.MarkupLine($"Created the cluster {Name(change.Cluster.Name)}: you had none of that name.");
        Items(changed, change.Changed);
        Items(unchanged, change.Unchanged);
        AnsiConsole.MarkupLine($"{Theme.Done}{Name(change.Cluster.Name)} now holds {Contents(change.Cluster)}.");
        return 0;
    }

    // Each candidate becomes the whole command that means it, so the user can copy the line they want.
    private static int RenderRefusedItem(ClusterRefusal refusal, ClusterMembersCommandLine typed)
    {
        AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(refusal.Title)} Nothing changed.[/]");
        if (refusal is { Type: ClusterRefusal.ConfigurationTaken, Configuration: { } carried })
        {
            AnsiConsole.MarkupLine($"A cluster carries one configuration. To carry {Markup.Escape(refusal.Item!.Name)} instead of {Markup.Escape(carried.Name)}:");
            var remove = typed with { Verb = "remove", Items = [$"{ClusterItemSyntax.Word(ClusterItemKind.Configuration)}:{carried.Name}"] };
            foreach (var line in new[] { remove.Line(), typed.Line() })
                Theme.Line($"  [{Theme.Accent}]{Markup.Escape(ShellWord.Line(line) ?? ShellWord.Words(line))}[/]");
            return 1;
        }

        var candidates = refusal.Candidates ?? [];
        if (candidates.Count == 0)
            return 1;

        AnsiConsole.MarkupLine(candidates.Count == 1 ? "Run this instead:" : "Run the one you mean:");
        foreach (var line in candidates.Select(c => typed.With(refusal.Item!, c)))
            Theme.Line($"  [{Theme.Accent}]{Markup.Escape(ShellWord.Line(line) ?? ShellWord.Words(line))}[/]");
        if (candidates.Any(c => !c.NameIsUnique))
            Theme.Line($"Those projects have the same name. {Command("protostar projects")} in a checkout shows its project's id.");
        return 1;
    }

    private static void Items(string what, IReadOnlyList<ClusterItem> items)
    {
        if (items.Count > 0)
            AnsiConsole.MarkupLine($"{what}: {Markup.Escape(string.Join(", ", items.Select(i => i.Kind is { } kind ? $"{ClusterItemSyntax.Word(kind)} {i.Name}" : i.Name)))}.");
    }

    private static int? Failed<T>(ClusterRun<T> run, IHarnessCatalog catalog, bool json = false)
    {
        if (run.Ok)
            return null;

        var message = run.Refusal?.Title ?? SessionsPresenter.FailureMessage(run.Failure, run.Detail, run.Registry, catalog)!;
        if (json)
        {
            return SessionsJson.Error(
                run.Refusal is { } refusal ? refusal.Type == ClusterRefusal.UnknownCluster ? SessionsJson.NotFound : Refused : SessionsJson.Code(run.Failure)!,
                message);
        }

        AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(message)}[/]");
        if (run.Refusal?.Type == ClusterRefusal.UnknownCluster)
            Theme.Line($"{Command("protostar clusters list")} shows the ones you have.");
        return 1;
    }

    private static void AddHint(RemoteCluster cluster) =>
        Theme.Line($"Add to it with {Paste($"protostar clusters add {cluster.Name} ITEM...")}.");

    internal static string Name(string cluster) => $"[{Theme.Accent}]{Markup.Escape(cluster)}[/]";

    private static string Command(string command) => $"[{Theme.Accent}]`{Markup.Escape(command)}`[/]";

    // A command with names in it: the names quoted, or the command in words when one cannot be.
    private static string Paste(FormattableString command) => $"[{Theme.Accent}]{Markup.Escape(ShellWord.Inline(command))}[/]";

    private static string Staying(RemoteCluster cluster) => Size(cluster) switch
    {
        0 => "It is empty.",
        1 => $"Its one member stays in the registry: {Contents(cluster)}.",
        var n => $"Its {n} members stay in the registry: {Contents(cluster)}.",
    };

    private static int Size(RemoteCluster cluster) => cluster.Skills.Count + cluster.Agents.Count + cluster.Projects.Count + cluster.Configurations.Count;

    /// <summary>"2 skills, 1 project", or "nothing".</summary>
    /// <summary>Why the cluster this machine keeps to cannot be used, then each way on, for <c>sync</c> and <c>setup</c>.</summary>
    /// <param name="consequence">What did not happen because of it.</param>
    internal static List<string> ProblemLines(ClusterProblem problem, string consequence) =>
    [
        $"[{Theme.Fail}]{Markup.Escape(problem.Message)}[/] {consequence}",
        .. problem.Ways.Select(w => $"  {Command(w.Command)}  [{Theme.Muted}]{w.Does}[/]"),
    ];

    /// <summary>What a run found to say about the cluster, each with its command; empty when there is no news.</summary>
    internal static List<string> NewsLines(ClusterReport report)
    {
        var lines = new List<string>();
        // Said every time it changes: the choice sticks, and nothing else in the run would say how to undo it.
        if (report.TakenOn)
        {
            lines.Add($"This machine now keeps to the cluster {Name(report.Name)}: this sync and every later sync, setup and hook bring only what is in it. To sync everything again:");
            lines.Add($"  {Paste(WithRegistry(report, "protostar sync --all"))}");
        }

        if (report.Empty)
        {
            lines.Add("The cluster is empty, so it brings nothing. To put something in it:");
            lines.Add($"  {Add(report, "ITEM")}");
        }

        if (Count(report.LeftAlone.Skills, report.LeftAlone.Agents) is { } leftAlone)
            lines.Add($"Left alone: {leftAlone} that {(report.LeftAlone.Skills + report.LeftAlone.Agents == 1 ? "was" : "were")} here already and not in the cluster.");
        if (report.TakenOut.Count > 0)
            lines.Add($"Taken out of the cluster: {string.Join(", ", report.TakenOut.Select(i => $"{ClusterItemSyntax.Word(i.Kind!.Value)} {Markup.Escape(i.Name)}"))}. What is here stays, and is no longer synced.");
        if (report.Outside is { } project)
        {
            lines.Add($"This folder's project{(project.ProjectName is { } name ? $", {Markup.Escape(name)}," : "")} is not in the cluster, so nothing of it was synced. To add it{(project.ProjectId is null ? ", first back something up from here" : "")}:");
            if (project.ProjectId is null)
                lines.Add($"  {Paste(WithRegistry(report, "protostar sessions push"))}");
            lines.Add($"  {Add(report, $"{ClusterItemSyntax.Word(ClusterItemKind.Project)}:{ClusterItemSyntax.ThisFolder}")}");
        }

        if (report.NotInIt.Count > 0)
        {
            lines.Add($"Backed up, but not in the cluster: {string.Join(", ", report.NotInIt.Select(i => $"{ClusterItemSyntax.Word(i.Kind!.Value)} {Markup.Escape(i.Name)}"))}. To add {(report.NotInIt.Count == 1 ? "it" : "them")}:");
            lines.Add($"  {Add(report, [.. report.NotInIt.Select(i => $"{ClusterItemSyntax.Word(i.Kind!.Value)}:{i.Name}")])}");
        }

        return lines;
    }

    private static string Add(ClusterReport report, params string[] items) =>
        Paste(WithRegistry(report, "protostar clusters add {0} {1}", report.Name, items));

    private static FormattableString WithRegistry(ClusterReport report, string format, params object[] arguments) =>
        report.RegistryOption is { } url
            ? FormattableStringFactory.Create($"{format} --registry {{{arguments.Length}}}", [.. arguments, url])
            : FormattableStringFactory.Create(format, arguments);

    // "2 skills and 1 agent", or null for neither.
    private static string? Count(int skills, int agents)
    {
        var parts = new[] { (N: skills, Noun: "skill"), (N: agents, Noun: "agent") }.Where(p => p.N > 0).Select(p => $"{p.N} {p.Noun}{(p.N == 1 ? "" : "s")}").ToList();
        return parts.Count == 0 ? null : string.Join(" and ", parts);
    }

    private static string Contents(RemoteCluster cluster)
    {
        var parts = new[] { (cluster.Skills.Count, "skill"), (cluster.Agents.Count, "agent"), (cluster.Projects.Count, "project"), (cluster.Configurations.Count, "configuration") }
            .Where(p => p.Count > 0)
            .Select(p => $"{p.Count} {p.Item2}{(p.Count == 1 ? "" : "s")}")
            .ToList();
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }
}

/// <summary>A <c>clusters add</c> or <c>clusters remove</c> as it was typed, to print again with one item put right.</summary>
/// <param name="Verb"><c>add</c> or <c>remove</c>.</param>
internal sealed record ClusterMembersCommandLine(string Verb, string Cluster, IReadOnlyList<string> Items, string? Registry)
{
    /// <summary>This command line as it was typed.</summary>
    public FormattableString Line() => Registry is null
        ? FormattableStringFactory.Create($"protostar clusters {Verb} {{0}} {{1}}", Cluster, Items)
        : FormattableStringFactory.Create($"protostar clusters {Verb} {{0}} {{1}} --registry {{2}}", Cluster, Items, Registry);

    /// <summary>The command line that says <paramref name="candidate"/> where this one said <paramref name="item"/>.</summary>
    public FormattableString With(ClusterItem item, ClusterCandidate candidate)
    {
        var items = Items.Select(i => ClusterItemSyntax.Parse(i) == item ? ClusterItemSyntax.Write(candidate) : i).Distinct().ToList();
        return Registry is null
            ? FormattableStringFactory.Create($"protostar clusters {Verb} {{0}} {{1}}", Cluster, items)
            : FormattableStringFactory.Create($"protostar clusters {Verb} {{0}} {{1}} --registry {{2}}", Cluster, items, Registry);
    }
}
