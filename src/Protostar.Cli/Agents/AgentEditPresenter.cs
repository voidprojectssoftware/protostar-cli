using System.Text.Json.Nodes;
using System.Text;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Agents;

/// <summary>The console face of <see cref="IAgentEditService"/>: <c>agents show</c>, <c>agents create</c> and <c>agents edit</c>.</summary>
internal static class AgentEditPresenter
{
    /// <summary>Prints the registry's redacted copy, or why there is none, and returns the exit code.</summary>
    public static int RenderShow(AgentShowResult result, IHarnessCatalog catalog, bool json)
    {
        if (result.Content is not { } content)
        {
            var message = FindFailure(result.Find, catalog) ?? result.Error ?? "Could not read the agent.";
            return json ? SessionsJson.Error(AgentJson.Code(result.Find.Failure) ?? SessionsJson.RegistryUnreachable, message) : Fail(message);
        }

        var agent = result.Find.Target!.Agent;
        var text = Encoding.UTF8.GetString(content.Content);
        if (json)
        {
            var record = Record(content.Name, agent.ProjectId is null ? "personal" : "project", agent.ProjectName, content.Version, content.Path, null, content.Description, true, text, agent.Id);
            if (RegistryProvenance.Json(content.Provenance) is { } provenance)
                record["provenance"] = provenance;
            SessionsJson.WriteObject(record);
            return 0;
        }

        Header(content.Name,
            $"{Scope(agent.ProjectName)} · v{content.Version}{(content.Version == agent.Version ? "" : $", not the current v{agent.Version}")} · {content.Path} · secrets redacted" +
            (agent.Id is { } id ? $" · id {id}" : "") +
            (RegistryProvenance.Compact(content.Provenance) is { } from ? $" · from {from}" : ""));
        Body(text);
        return 0;
    }

    /// <summary>Prints this machine's copy, or why there is none, and returns the exit code.</summary>
    public static int RenderShowLocal(AgentLocalShow result, bool json)
    {
        if (result is not { Agent: { } agent, Content: { } bytes })
            return json ? SessionsJson.Error(SessionsJson.NotFound, result.Problem!) : Fail(result.Problem!);

        var text = Encoding.UTF8.GetString(bytes);
        var scope = agent.Scope == AgentScope.Personal ? "personal" : "project";
        if (json)
        {
            SessionsJson.WriteObject(Record(agent.Name!, scope, null, null, agent.RelativePath, agent.Path, agent.Description, false, text));
            return 0;
        }

        Header(agent.Name!, $"{scope} · this machine · {agent.Path}");
        Body(text);
        return 0;
    }

    /// <summary>Prints why an edit could not start and returns the exit code, or returns <c>null</c> when the draft is ready.</summary>
    public static int? RenderEditStart(AgentEditStart start, IHarnessCatalog catalog)
    {
        if (FindFailure(start.Find, catalog) is { } failed)
            return Fail(failed);
        if (start.Edited.Count > 0)
        {
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not edited:[/] this machine's copy has changes that were never pushed. Push them with " +
                $"{Paste($"protostar agents push {start.Find.Target!.Agent.Name}")} or drop them with " +
                $"{Paste($"protostar agents pull {start.Find.Target!.Agent.Name} --force")} first.");
            foreach (var copy in start.Edited)
                Theme.Line($"  [{Theme.Muted}]{Markup.Escape(copy.Path)}[/]");
            return 1;
        }

        if (start.Error is { } error)
            return Fail($"Could not download the agent: {error}");
        return null;
    }

    /// <summary>Prints why the editor step failed, keeping the draft, and returns the exit code.</summary>
    /// <param name="format">For a create, the help that shows the file's format, so a file for --from can be written from it.</param>
    public static int RenderEditorProblem(string problem, string? draft, string? format = null)
    {
        Theme.Line($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(problem)}[/]");
        if (draft is not null)
            Theme.Line($"[{Theme.Muted}]Nothing was sent. The file is at {Markup.Escape(draft)}[/]");
        if (format is not null)
            Theme.Line($"[{Theme.Accent}]`{format}`[/] shows the file's format.");
        return 1;
    }

    /// <summary>The help that shows an agent file's format, for <see cref="RenderEditorProblem"/>.</summary>
    public const string CreateHelp = "protostar agents create --help";

    /// <summary>Prints how an edit ended and returns the exit code: 0 when the edit is in the registry or nothing changed.</summary>
    public static int RenderEdit(AgentEditResult result)
    {
        var name = result.Draft.Target.Agent.Name;
        switch (result.Outcome)
        {
            case EditOutcome.Unchanged:
                AnsiConsole.MarkupLine($"{Theme.Done}Nothing changed in [{Theme.Accent}]{Markup.Escape(name)}[/], so nothing was sent.");
                return 0;

            case EditOutcome.NameChanged:
                AnsiConsole.MarkupLine(
                    $"{Theme.Failed}[{Theme.Fail}]Not sent:[/] the `name:` line now says {(result.NewName is { } n ? $"'{Markup.Escape(n)}'" : "nothing")}, which would rename the agent.");
                Theme.Line(result.NewName is { } newName
                    ? $"To rename it, run {Paste($"protostar agents rename {name} {newName}")}, then edit it again."
                    : "Put the `name:` line back to edit it.");
                Kept(result.Draft.Path);
                return 1;

            case EditOutcome.Unreadable:
                AnsiConsole.MarkupLine($"{Theme.Failed}[{Theme.Fail}]The edited file could not be read back:[/] {Markup.Escape(result.Problem ?? "")}");
                Kept(result.Draft.Path);
                return 1;

            case EditOutcome.Refused:
                var push = result.Push!;
                AnsiConsole.MarkupLine(push.Status == Registry.AgentPushStatus.Stale
                    ? $"{Theme.Failed}[{Theme.Fail}]Not sent:[/] the registry moved on to v{push.Version} while you were editing v{result.Draft.Version}, and edit never overwrites it."
                    : $"{Theme.Failed}[{Theme.Fail}]The registry refused the edit:[/] {Markup.Escape(push.Message ?? push.Status.ToString())}");
                Kept(result.Draft.Path);
                if (push.Status == Registry.AgentPushStatus.Stale)
                    Theme.Line($"Run {Paste($"protostar agents edit {name}")} again to edit v{push.Version}, and copy your changes across from the kept file.");
                return 1;
        }

        AnsiConsole.MarkupLine($"{Theme.Done}Edited [{Theme.Accent}]{Markup.Escape(name)}[/]: the registry has it as v{result.Push!.Version}.");
        foreach (var copy in result.Copies ?? [])
            Theme.Line($"  This machine's copy: {AgentPullPresenter.Describe(copy)} [{Theme.Muted}]{Markup.Escape(copy.Path)}[/]");
        if (result.Problem is { } problem)
            AnsiConsole.MarkupLine($"[{Theme.Warn}]This machine's copy was not updated: {Markup.Escape(problem)}[/] Run `protostar agents pull` to bring it level.");
        return 0;
    }

    /// <summary>Prints why a create stopped before anything was written and returns the exit code, or returns <c>null</c> to go ahead.</summary>
    public static int? RenderCreateCheck(AgentCreateCheck check, IHarnessCatalog catalog)
    {
        if (check.Failure == AgentPullRunFailure.None)
            return null;
        return Fail(check.Failure == AgentPullRunFailure.NameRefused
            ? check.Detail!
            : AgentPullPresenter.FailureMessage(check.Failure, check.Detail, check.Registry, catalog) ?? "Failed.");
    }

    /// <summary>Prints what a create did and returns the exit code: 0 when the agent is written and backed up.</summary>
    /// <param name="record">Takes the push's capture record when it worked (<see cref="Capture.CapturePresenter.RecordSettled(AgentPushRunResult, Action{Capture.CaptureRecord})"/>).</param>
    public static int RenderCreate(AgentCreateResult result, IHarnessCatalog catalog, string? draft, Action<Capture.CaptureRecord> record)
    {
        var name = result.Check.Request.Name;
        if (!result.Written)
        {
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not created:[/] {Markup.Escape(result.Problem ?? "")}");
            if (draft is not null)
                Kept(draft);
            return 1;
        }

        if (draft is not null)
            Infrastructure.Draft.Discard(draft);

        Theme.Line($"Wrote [{Theme.Accent}]{Markup.Escape(name)}[/] to [{Theme.Muted}]{Markup.Escape(result.Check.Path!)}[/].");
        var push = result.Push!;
        Capture.CapturePresenter.RecordSettled(push, record);
        if (AgentPushPresenter.FailureMessage(push, catalog) is { } failure)
        {
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not backed up: {Markup.Escape(failure)}[/]");
            Theme.Line($"The file stays. Back it up later with {Paste($"protostar agents push {name}")}.");
            return 1;
        }

        var entry = push.Entries.FirstOrDefault();
        if (entry is null || !entry.Outcome.Succeeded)
        {
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not backed up:[/] {(entry is null ? "push did not find the file." : Markup.Escape(entry.Outcome.Message ?? entry.Outcome.Status.ToString()))}");
            Theme.Line($"The file stays. Back it up later with {Paste($"protostar agents push {name}")}.");
            return 1;
        }

        if (result.Cluster is { } cluster)
        {
            AnsiConsole.MarkupLine($"Backed up, but not in the cluster {Markup.Escape(cluster)}. To add it:");
            Theme.Line($"  {Paste($"protostar clusters add {cluster} {"agent:" + name}")}");
        }

        AnsiConsole.MarkupLine($"{Theme.Done}Created [{Theme.Accent}]{Markup.Escape(name)}[/] and backed it up as v{entry.Outcome.Version}.");
        return 0;
    }

    /// <summary>The <c>--json</c> object of <c>agents show</c>: one agent's file, from the registry (redacted) or this machine.</summary>
    private static JsonNode Record(
        string name, string scope, string? project, int? version, string file, string? path, string? description, bool redacted, string content, Guid? id = null)
    {
        var record = new JsonObject { ["type"] = "agent", ["name"] = name, ["scope"] = scope };
        if (id is { } known)
            record["id"] = known;
        if (project is not null)
            record["project"] = project;
        if (version is { } v)
            record["version"] = v;
        record["file"] = file;
        if (path is not null)
            record["path"] = path;
        if (description is not null)
            record["description"] = description;
        if (redacted)
            record["redacted"] = true;
        record["content"] = content;
        return record;
    }

    internal static string? FindFailure(AgentTargetResult find, IHarnessCatalog catalog) => find.Failure switch
    {
        AgentPullRunFailure.None => null,
        AgentPullRunFailure.AgentNotFound or AgentPullRunFailure.Ambiguous => find.Detail ?? "No such agent.",
        _ => AgentPullPresenter.FailureMessage(find.Failure, find.Detail, find.Registry, catalog),
    };

    // The name and one muted line about it, then the file itself on standard output, unwrapped, so it can be piped.
    private static void Header(string name, string about)
    {
        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(name)}[/]");
        Theme.Line($"[{Theme.Muted}]{Markup.Escape(about)}[/]");
        if (Machines.MachineLabels.NamesUnregistered(about))
            Theme.Line($"[{Theme.Muted}]{Machines.MachineLabels.UnregisteredNote}[/]");
        Console.Out.WriteLine();
    }

    private static void Body(string text)
    {
        Console.Out.Write(text);
        if (!text.EndsWith('\n'))
            Console.Out.WriteLine();
    }

    private static void Kept(string path) => Theme.Line($"Your edit is kept at [{Theme.Muted}]{Markup.Escape(path)}[/]");

    // Not wrapped: a message may hold a path or a command.
    private static int Fail(string message)
    {
        Theme.Line($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
        return 1;
    }

    private static string Scope(string? project) => project is null ? "personal" : $"project {project}";

    private static string Command(string command) => $"[{Theme.Accent}]{Markup.Escape(command)}[/]";

    // A command with a name in it, quoted for any shell; in words when the name cannot be.
    private static string Paste(FormattableString command) => Command(ShellWord.Line(command) ?? ShellWord.Words(command));
}
