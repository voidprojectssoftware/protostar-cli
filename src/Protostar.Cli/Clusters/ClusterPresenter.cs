using System.Text.Json;
using Protostar.Cli.Harness;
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
            Theme.Line($"No clusters. Create one with {Command("protostar cluster create NAME")}.");
            return 0;
        }

        var table = new Table().Border(TableBorder.Rounded).AddColumns("Cluster", "Skills", "Agents", "Projects");
        foreach (var c in clusters)
            table.AddRow(Markup.Escape(c.Name), $"{c.Skills.Count}", $"{c.Agents.Count}", $"{c.Projects.Count}");
        AnsiConsole.Write(table);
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

        var table = new Table().Border(TableBorder.Rounded).AddColumns("Kind", "Name");
        foreach (var (kind, members) in new[] { ("skill", cluster.Skills), ("agent", cluster.Agents), ("project", cluster.Projects) })
            foreach (var member in members)
                table.AddRow(kind, Markup.Escape(member.Name));
        AnsiConsole.Write(table);
        return 0;
    }

    public static int RenderCreated(ClusterRun<RemoteCluster> run, IHarnessCatalog catalog)
    {
        if (Failed(run, catalog) is { } failed)
            return failed;
        AnsiConsole.MarkupLine($"{Theme.Done}Created the cluster {Name(run.Value!.Name)}. It is empty.");
        AddHint(run.Value);
        return 0;
    }

    public static int RenderRenamed(string name, ClusterRun<RemoteCluster> run, IHarnessCatalog catalog)
    {
        if (Failed(run, catalog) is { } failed)
            return failed;
        AnsiConsole.MarkupLine($"{Theme.Done}Renamed the cluster {Name(name)} to {Name(run.Value!.Name)}. It holds {Contents(run.Value)}.");
        return 0;
    }

    /// <summary>Says what a delete would do and asks to go ahead; returns <c>null</c> to go ahead, otherwise the exit code.</summary>
    /// <param name="found">The cluster to delete, or why there is none.</param>
    /// <param name="yes"><c>--yes</c>: go ahead without asking.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    public static int? ConfirmDelete(ClusterRun<RemoteCluster> found, bool yes, bool inputRedirected, IHarnessCatalog catalog)
    {
        if (Failed(found, catalog) is { } failed)
            return failed;

        var cluster = found.Value!;
        AnsiConsole.MarkupLine($"This deletes the cluster {Name(cluster.Name)}. {Staying(cluster)}");
        if (yes)
            return null;
        if (inputRedirected)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Not deleted: confirmation is needed and there is no terminal to ask on. Pass --yes to delete without asking.[/]");
            return 1;
        }

        if (AnsiConsole.Confirm($"Delete the cluster {Name(cluster.Name)}?", defaultValue: false))
            return null;
        AnsiConsole.MarkupLine("Not deleted.");
        return 0;
    }

    public static int RenderDeleted(string name, ClusterRun<bool> run, IHarnessCatalog catalog)
    {
        if (Failed(run, catalog) is { } failed)
            return failed;
        AnsiConsole.MarkupLine($"{Theme.Done}Deleted the cluster {Name(name)}.");
        return 0;
    }

    public static int RenderAdded(ClusterRun<ClusterChange> run, ClusterMembersCommandLine typed, IHarnessCatalog catalog) =>
        RenderChange(run, typed, "Added", "Already in it", catalog);

    public static int RenderRemoved(ClusterRun<ClusterChange> run, ClusterMembersCommandLine typed, IHarnessCatalog catalog) =>
        RenderChange(run, typed, "Removed", "Not in it", catalog);

    private static int RenderChange(ClusterRun<ClusterChange> run, ClusterMembersCommandLine typed, string changed, string unchanged, IHarnessCatalog catalog)
    {
        if (run.Refusal is { Item: not null } refusal)
            return RenderRefusedItem(refusal, typed);
        if (Failed(run, catalog) is { } failed)
            return failed;

        var change = run.Value!;
        Items(changed, change.Changed);
        Items(unchanged, change.Unchanged);
        AnsiConsole.MarkupLine($"{Theme.Done}{Name(change.Cluster.Name)} now holds {Contents(change.Cluster)}.");
        return 0;
    }

    // Each candidate becomes the whole command that means it, so the user can copy the line they want.
    private static int RenderRefusedItem(ClusterRefusal refusal, ClusterMembersCommandLine typed)
    {
        AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(refusal.Title)} Nothing changed.[/]");
        var candidates = refusal.Candidates ?? [];
        if (candidates.Count == 0)
            return 1;

        AnsiConsole.MarkupLine(candidates.Count == 1 ? "Run this instead:" : "Run the one you mean:");
        foreach (var candidate in candidates)
            Theme.Line($"  [{Theme.Accent}]{Markup.Escape(typed.With(refusal.Item!, candidate))}[/]");
        if (candidates.Any(c => !c.NameIsUnique))
            Theme.Line($"Those projects have the same name. {Command("protostar project")} in a checkout shows its project's id.");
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
            Theme.Line($"{Command("protostar cluster list")} shows the ones you have.");
        return 1;
    }

    private static void AddHint(RemoteCluster cluster) =>
        Theme.Line($"Add to it with {Command($"protostar cluster add {cluster.Name} ITEM...")}.");

    private static string Name(string cluster) => $"[{Theme.Accent}]{Markup.Escape(cluster)}[/]";

    private static string Command(string command) => $"[{Theme.Accent}]`{Markup.Escape(command)}`[/]";

    private static string Staying(RemoteCluster cluster) => Size(cluster) switch
    {
        0 => "It is empty.",
        1 => $"Its one member stays in the registry: {Contents(cluster)}.",
        var n => $"Its {n} members stay in the registry: {Contents(cluster)}.",
    };

    private static int Size(RemoteCluster cluster) => cluster.Skills.Count + cluster.Agents.Count + cluster.Projects.Count;

    /// <summary>"2 skills, 1 project", or "nothing".</summary>
    private static string Contents(RemoteCluster cluster)
    {
        var parts = new[] { (cluster.Skills.Count, "skill"), (cluster.Agents.Count, "agent"), (cluster.Projects.Count, "project") }
            .Where(p => p.Count > 0)
            .Select(p => $"{p.Count} {p.Item2}{(p.Count == 1 ? "" : "s")}")
            .ToList();
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }
}

/// <summary>A <c>cluster add</c> or <c>cluster remove</c> as it was typed, to print again with one item put right.</summary>
/// <param name="Verb"><c>add</c> or <c>remove</c>.</param>
internal sealed record ClusterMembersCommandLine(string Verb, string Cluster, IReadOnlyList<string> Items, string? Registry)
{
    /// <summary>The command line that says <paramref name="candidate"/> where this one said <paramref name="item"/>.</summary>
    public string With(ClusterItem item, ClusterCandidate candidate) =>
        $"protostar cluster {Verb} {Cluster} " +
        string.Join(' ', Items.Select(i => ClusterItemSyntax.Parse(i) == item ? ClusterItemSyntax.Write(candidate) : ClusterItemSyntax.Quote(i)).Distinct()) +
        (Registry is null ? "" : $" --registry {Registry}");
}
