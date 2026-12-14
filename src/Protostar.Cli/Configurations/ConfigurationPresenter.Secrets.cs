using System.Text.Json.Nodes;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Configurations;

/// <summary>The console face of <c>configs secrets</c>: the list, the hidden questions and what was set.</summary>
/// <remarks>Names only, everywhere: no value typed here is printed, put in <c>--json</c>, or echoed as it is typed.</remarks>
internal static partial class ConfigurationPresenter
{
    /// <summary>Lists what is missing; returns the exit code when there is nothing to ask, or nobody to ask it of.</summary>
    /// <param name="found">What was found; <c>null</c> when Claude Code is not on this machine.</param>
    /// <param name="json"><c>--json</c>: print the list as JSON and stop.</param>
    /// <param name="inputRedirected">Standard input is not a terminal, so a value cannot be typed at a hidden prompt.</param>
    public static int? RenderSecrets(SecretsFound? found, bool json, bool inputRedirected)
    {
        const string NoHarness = "Claude Code was not found on this machine, so there is nothing to fill in.";
        if (found is null)
        {
            if (json)
                return SessionsJson.Error(SessionsJson.UnknownHarness, NoHarness);
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]{NoHarness}[/]");
            return 1;
        }

        if (json)
        {
            SessionsJson.WriteObject(new JsonObject
            {
                ["missing"] = new JsonArray([.. found.Missing.Select(m => (JsonNode)Omit(new JsonObject
                {
                    ["key"] = m.Key,
                    ["place"] = PlaceName(m.Place),
                    ["name"] = m.Name,
                    ["entry"] = m.Entry,
                    ["server"] = m.Place == SecretPlace.SettingsEnv ? null : ServerName(m.Entry),
                    ["folder"] = m.Folder,
                    ["source"] = m.Source,
                }))]),
                ["cannotFill"] = new JsonArray([.. found.CannotFill.Select(c => (JsonNode)Omit(new JsonObject
                {
                    ["key"] = c.Key,
                    ["secretType"] = c.SecretType,
                    ["source"] = c.Source,
                }))]),
            });
            return 0;
        }

        if (!found.Pulled)
        {
            AnsiConsole.MarkupLine($"{Theme.Done}Nothing to fill in: no setup has been pulled onto this machine.");
            Theme.Line($"{Command("protostar configs pull --machine NAME")} applies another machine's.");
            return 0;
        }

        if (found.Missing.Count > 0)
        {
            AnsiConsole.MarkupLine("Secret values this machine has none for (the registry never holds them):");
            foreach (var missing in found.Missing)
                Theme.Line($"  {Markup.Escape(missing.Key)}  [{Theme.Muted}]{Markup.Escape(Where(missing))}, from {Markup.Escape(missing.Source)}[/]");
        }

        CannotFill(found.CannotFill);

        if (found.Missing.Count == 0)
        {
            AnsiConsole.MarkupLine($"{Theme.Done}Nothing to fill in: this machine has a value for every secret it can.");
            return 0;
        }

        if (inputRedirected)
        {
            AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]Nothing was asked: a value is typed at a hidden prompt, and {(Terminal.NoInput is null ? "there is no terminal here" : Terminal.WhyNotAsked)}.[/]");
            Theme.Line($"Run {Command("protostar configs secrets")} in a terminal.");
            return 1;
        }

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("Type each value; it is not shown. Leave one empty to skip it.");
        return null;
    }

    /// <summary>Asks for each missing value at a hidden prompt.</summary>
    /// <returns>The answers by key, empty ones included.</returns>
    public static IReadOnlyDictionary<string, string> AskSecrets(SecretsFound found)
    {
        var answers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var missing in found.Missing)
        {
            var prompt = new TextPrompt<string>($"[{Theme.Accent}]{Markup.Escape(missing.Name)}[/] for {Markup.Escape(Where(missing))}:")
                .Secret(null)
                .AllowEmpty();
            answers[missing.Key] = Terminal.Prompt(prompt);
        }

        return answers;
    }

    /// <summary>Says what was set, what was skipped and what could not be written.</summary>
    public static int RenderSecretsWritten(SecretsWritten written)
    {
        var failed = written.Outcomes.Where(o => !o.Done).ToList();
        if (written.Set.Count > 0)
        {
            AnsiConsole.MarkupLine($"{Theme.Done}Set {written.Set.Count} value{(written.Set.Count == 1 ? "" : "s")} on this machine. Nothing was sent to the registry.");
            foreach (var key in written.Set)
                Theme.Line($"  {Markup.Escape(key)}");
            foreach (var command in written.Outcomes.Where(o => o.Done).SelectMany(o => o.Commands))
                Theme.Line($"    [{Theme.Muted}]ran[/] {Markup.Escape(command)}");
        }

        foreach (var outcome in failed)
        {
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not set: {Markup.Escape(outcome.Key)}: {Markup.Escape(outcome.Problem ?? "")}[/]");
            if (outcome.Commands.Count > 0)
            {
                AnsiConsole.MarkupLine("  To set it by hand, with the values in place of the placeholders:");
                foreach (var command in outcome.Commands)
                    Theme.Line($"    {Markup.Escape(command)}");
            }
        }

        if (written.Skipped.Count > 0)
        {
            Theme.Line($"{Theme.Warning}[{Theme.Warn}]Skipped, still missing: {Markup.Escape(string.Join(", ", written.Skipped))}.[/]");
            Theme.Line($"Run {Command("protostar configs secrets")} again to set {(written.Skipped.Count == 1 ? "it" : "them")}.");
        }

        if (written.Set.Count == 0 && failed.Count == 0)
            AnsiConsole.MarkupLine("Nothing was set.");

        return failed.Count > 0 ? 1 : 0;
    }

    private static void CannotFill(IReadOnlyList<UnfillableSecret> cannot)
    {
        if (cannot.Count == 0)
            return;

        Theme.Line($"{Theme.Warning}[{Theme.Warn}]Held back whole, so they cannot be filled in here:[/]");
        foreach (var item in cannot)
        {
            var type = item.SecretType is { } t ? $"{t}, " : "";
            Theme.Line($"  {Markup.Escape(item.Key)}  [{Theme.Muted}]({Markup.Escape(type)}on {Markup.Escape(item.Source)})[/]");
        }

        AnsiConsole.MarkupLine("Move each secret into an environment variable the script or setting reads, then push from the machine that has it.");
    }

    private static string Where(MissingSecret missing) => missing.Place switch
    {
        SecretPlace.SettingsEnv => "the env block of settings.json",
        _ => $"MCP server {ServerName(missing.Entry)}'s {(missing.Place == SecretPlace.McpEnv ? "env" : "headers")}"
            + (missing.Folder is { } folder ? $" in {folder}" : ""),
    };

    private static string ServerName(string entry) => entry.Split('/')[^1];

    private static string PlaceName(SecretPlace place) => place switch
    {
        SecretPlace.SettingsEnv => "settingsEnv",
        SecretPlace.McpEnv => "mcpEnv",
        SecretPlace.McpHeader => "mcpHeader",
        _ => "entry",
    };

    // Absent values are left out, never written as null (the JSON output contract).
    private static JsonObject Omit(JsonObject record)
    {
        foreach (var name in record.Where(p => p.Value is null).Select(p => p.Key).ToList())
            record.Remove(name);
        return record;
    }
}
