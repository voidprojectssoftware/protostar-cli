using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Agents;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Configurations;

internal static partial class ConfigurationPresenter
{
    /// <summary>One named configuration in <c>configs list --json</c>.</summary>
    internal static JsonObject Record(RemoteConfiguration c) => new()
    {
        ["id"] = c.Id,
        ["name"] = c.Name,
        ["harness"] = c.Harness,
        ["version"] = c.Version,
        ["entries"] = c.Entries,
        ["size"] = c.Size,
        ["documentHash"] = c.DocumentHash,
        ["pushedAt"] = c.PushedAt,
    };

    /// <summary>Shows one named configuration, redacted: where it came from, then every entry.</summary>
    public static int RenderShowConfiguration(ConfigRun<ConfigurationContent> run, bool json, IHarnessCatalog catalog)
    {
        if (Failed(run, catalog, json) is { } failed)
            return failed;

        var content = run.Value!;
        if (json)
        {
            SessionsJson.WriteObject(JsonSerializer.SerializeToNode(content, TranscriptJson.Options)!);
            return 0;
        }

        var from = content.Source is { } source
            ? $", copied from [{Theme.Accent}]{Markup.Escape(source.MachineName)}[/] ({Markup.Escape(source.OperatingSystem)}, version {source.Version})"
            : "";
        AnsiConsole.MarkupLine(
            $"The configuration [{Theme.Accent}]{Markup.Escape(content.Name)}[/], version {content.Version}, " +
            $"saved {content.PushedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}{from}.");
        var table = new CliTable().Column("Entry").Column("Kind", drop: 1).Column("Value", CellFit.Text, min: 16);
        foreach (var entry in content.Document["entries"]?.AsArray().OfType<JsonObject>() ?? [])
            table.AddRow(Markup.Escape(entry["key"]?.GetValue<string>() ?? ""), Markup.Escape(entry["kind"]?.GetValue<string>() ?? ""), Summary(entry));
        table.Write();
        return 0;
    }

    /// <summary>Says which version an edit starts from; returns <c>null</c> to open the editor, otherwise the exit code.</summary>
    public static int? RenderEditStart(ConfigRun<ConfigurationDraft> run, IHarnessCatalog catalog)
    {
        if (Failed(ReadOnly(run), catalog) is { } failed)
            return failed;
        Theme.Line($"[{Theme.Muted}]Editing {Markup.Escape(run.Value!.Name)} version {run.Value.Version}. Values held back stay as markers; set them on each machine with protostar configs secrets.[/]");
        return null;
    }

    /// <summary>Prints why the editor or <c>--from</c> gave nothing to send, and where the draft is when it was kept.</summary>
    public static int RenderEditorProblem(string problem, string? draft) => AgentEditPresenter.RenderEditorProblem(problem, draft);

    /// <summary>Prints what a create or an edit stored and returns the exit code: 0 when the registry has it.</summary>
    /// <param name="run">The create or the edit.</param>
    /// <param name="draft">The edit's draft, kept on a refusal; <c>null</c> for a create.</param>
    /// <param name="catalog">The harnesses, for failure messages.</param>
    public static int RenderSaved(ConfigRun<ConfigSaved> run, ConfigurationDraft? draft, IHarnessCatalog catalog)
    {
        var verb = draft is null ? "Not created" : "Not saved";
        if (run.Refusal?.Secrets is { Count: > 0 } secrets)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]{verb}: the registry found values it never stores. Nothing was stored.[/]");
            foreach (var secret in secrets)
                Theme.Line($"  {Markup.Escape(secret.Key)}  [{Theme.Muted}]{Markup.Escape(secret.Type)}[/]");
            Theme.Line("Write each as {\"heldBack\": true} and set it on each machine with protostar configs secrets.");
            KeptDraft(draft);
            return 1;
        }

        if (run.Refusal?.Type == ConfigRefusal.StaleConfiguration && draft is not null)
        {
            Theme.Line(
                $"{Theme.Failed}[{Theme.Fail}]{verb}:[/] the registry moved on to version {run.Refusal.CurrentVersion?.ToString(CultureInfo.InvariantCulture) ?? "?"} " +
                $"while you were editing version {draft.Version}, and an edit never overwrites it.");
            KeptDraft(draft);
            Theme.Line($"Run {Command(ShellWord.Line($"protostar configs edit {draft.Name}") ?? ShellWord.Words($"protostar configs edit {draft.Name}"))} again, and copy your changes across from the kept file.");
            return 1;
        }

        if (run.Refusal?.Type == ConfigurationService.DocumentProblem)
        {
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]{verb}:[/] {Markup.Escape(run.Refusal.Title)} Nothing was sent.");
            KeptDraft(draft);
            return 1;
        }

        if (Failed(ReadOnly(run), catalog) is { } failed)
        {
            KeptDraft(draft);
            return failed;
        }

        var saved = run.Value!;
        var name = $"[{Theme.Accent}]{Markup.Escape(saved.Name)}[/]";
        var entries = $"{saved.Entries} {(saved.Entries == 1 ? "entry" : "entries")}";
        AnsiConsole.MarkupLine((draft, saved) switch
        {
            (not null, { Sent: false }) => $"{Theme.Done}Nothing changed in {name}, so nothing was sent.",
            (not null, { Created: false }) => $"{Theme.Done}The registry already has this as {name} version {saved.Version}.",
            (not null, _) => $"{Theme.Done}Saved {name} as version {saved.Version}, {entries}.",
            (null, { From: { } machine }) => $"{Theme.Done}Created the configuration {name} as version {saved.Version}, {entries}, copied from {Markup.Escape(machine)}'s snapshot.",
            _ => $"{Theme.Done}Created the configuration {name} as version {saved.Version}, {entries}.",
        });

        if (saved.HeldBack.Count > 0)
        {
            var named = saved.HeldBack.Take(Named).Select(h => $"{h.Key} ({h.Reason})");
            var rest = saved.HeldBack.Count > Named ? $" and {saved.HeldBack.Count - Named} more" : "";
            Theme.Line($"  Held back, sent by name only: {Markup.Escape(string.Join(", ", named))}{rest}.");
        }

        if (draft is null)
            Theme.Line($"  Apply it to a machine with {Command(ShellWord.Line($"protostar configs pull {saved.Name}") ?? ShellWord.Words($"protostar configs pull {saved.Name}"))}.");
        return 0;
    }

    public static int RenderRenamed(string name, string newName, ConfigRun<bool> run, IHarnessCatalog catalog)
    {
        if (Failed(ReadOnly(run), catalog) is { } failed)
            return failed;
        AnsiConsole.MarkupLine($"{Theme.Done}Renamed the configuration [{Theme.Accent}]{Markup.Escape(name)}[/] to [{Theme.Accent}]{Markup.Escape(newName)}[/]. Its versions stay.");
        return 0;
    }

    /// <summary>Says what deleting a configuration would do and asks to go ahead; returns <c>null</c> to go ahead, otherwise the exit code.</summary>
    /// <param name="found">The configuration to delete, or why there is none.</param>
    /// <param name="yes"><c>--yes</c>: go ahead without asking.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so there is nobody to ask.</param>
    /// <param name="catalog">The harnesses, for failure messages.</param>
    /// <param name="json"><c>--json</c>, which comes with <c>--yes</c>: a failure is the error object, and nothing else is printed.</param>
    public static int? ConfirmDeleteConfiguration(ConfigRun<RemoteConfiguration> found, bool yes, bool inputRedirected, IHarnessCatalog catalog, bool json = false)
    {
        if (json)
            return Failed(found, catalog, json);
        if (Failed(ReadOnly(found), catalog) is { } failed)
            return failed;

        var configuration = found.Value!;
        var versions = configuration.Version - configuration.FirstVersion + 1;
        var view = new PlanView($"This deletes the configuration [{Theme.Accent}]{Markup.Escape(configuration.Name)}[/].")
            .Group("From the registry", new PlanItem(versions == 1 ? "its only version" : $"all {versions} versions"))
            .Note("No machine's files change.");
        return AskToDelete(view, yes, inputRedirected, $"Delete the configuration [{Theme.Accent}]{Markup.Escape(configuration.Name)}[/]?");
    }

    /// <summary>Says the configuration is deleted, or with <paramref name="json"/> prints its record with <c>"type":"configuration"</c>, and returns the exit code.</summary>
    public static int RenderDeletedConfiguration(RemoteConfiguration configuration, ConfigRun<bool> run, IHarnessCatalog catalog, bool json = false)
    {
        if (json)
            return Failed(run, catalog, json) ?? Deleted("configuration", Record(configuration));
        if (Failed(ReadOnly(run), catalog) is { } failed)
            return failed;
        AnsiConsole.MarkupLine($"{Theme.Done}Deleted the configuration [{Theme.Accent}]{Markup.Escape(configuration.Name)}[/].");
        return 0;
    }

    // A read-only token's refusal, worded for a change to a configuration rather than a backup.
    private static ConfigRun<T> ReadOnly<T>(ConfigRun<T> run) => run.Failure == SessionSyncFailure.ReadOnlyToken
        ? run with { Refusal = new ConfigRefusal(null, "The access token in use is read-only, so it cannot change configurations in the registry. Reading, comparing and pulling work. " + Auth.AccessTokenPresenter.WriteAccess) }
        : run;

    private static void KeptDraft(ConfigurationDraft? draft)
    {
        if (draft is not null && File.Exists(draft.Path))
            Theme.Line($"Your edit is kept at [{Theme.Muted}]{Markup.Escape(draft.Path)}[/]");
    }
}
