using System.Text.Json.Nodes;
using System.Text;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Skills;

/// <summary>The console face of <see cref="ISkillEditService"/>: <c>skills show</c>, <c>skills create</c> and <c>skills edit</c>.</summary>
/// <remarks>The skills' copy of <see cref="Agents.AgentEditPresenter"/>: the text shown and edited is <c>SKILL.md</c>, and the other files are named.</remarks>
internal static class SkillEditPresenter
{
    /// <summary>Prints the registry's redacted <c>SKILL.md</c> and names the other files, or says why not, and returns the exit code.</summary>
    public static int RenderShow(SkillShowResult result, IHarnessCatalog catalog, bool json)
    {
        if (result.Content is not { } content)
        {
            var message = FindFailure(result.Find, catalog) ?? result.Error ?? "Could not read the skill.";
            return json ? SessionsJson.Error(SkillJson.Code(result.Find.Failure) ?? SessionsJson.RegistryUnreachable, message) : Fail(message);
        }

        var skill = result.Find.Target!.Skill;
        var files = content.Files.Select(f => (f.RelativePath, (long)f.Content.Length, f.Binary, f.Content)).ToList();
        if (json)
        {
            var record = Record(content.Name, skill.ProjectId is null ? "global" : "project", skill.ProjectName, content.Version, null, true, files, skill.Id);
            if (RegistryProvenance.Json(content.Provenance) is { } provenance)
                record["provenance"] = provenance;
            SessionsJson.WriteObject(record);
            return 0;
        }

        Header(content.Name,
            $"{(skill.ProjectName is { } p ? $"project {p}" : "personal")} · v{content.Version}{(content.Version == skill.Version ? "" : $", not the current v{skill.Version}")} · secrets redacted" +
            (skill.Id is { } id ? $" · id {id}" : "") +
            (RegistryProvenance.Compact(content.Provenance) is { } from ? $" · from {from}" : ""));
        Body(files);
        return 0;
    }

    /// <summary>Prints this machine's <c>SKILL.md</c> and names the other files, or says why not, and returns the exit code.</summary>
    public static int RenderShowLocal(SkillLocalShow result, bool json)
    {
        if (result is not { Skill: { } skill, Files: { } read })
            return json ? SessionsJson.Error(SessionsJson.NotFound, result.Problem!) : Fail(result.Problem!);

        var files = read.Select(f => (f.RelativePath, (long)f.Content.Length, false, f.Content)).ToList();
        if (json)
        {
            SessionsJson.WriteObject(Record(skill.Name, skill.Scope == SkillScope.Global ? "global" : "project", null, null, skill.Path, false, files));
            return 0;
        }

        Header(skill.Name, $"{SkillsPresenter.ScopeWord(skill.Scope)} · this machine · {skill.Path}");
        Body(files);
        return 0;
    }

    /// <summary>Prints why an edit could not start and returns the exit code, or returns <c>null</c> when the draft is ready.</summary>
    public static int? RenderEditStart(SkillEditStart start, IHarnessCatalog catalog)
    {
        if (FindFailure(start.Find, catalog) is { } failed)
            return Fail(failed);
        var name = start.Find.Target!.Skill.Name;
        if (start.Edited.Count > 0)
        {
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not edited:[/] this machine's copy has changes that were never pushed. Push them with " +
                $"{Paste($"protostar skills push {name}")} or drop them with {Paste($"protostar skills pull {name} --force")} first.");
            foreach (var copy in start.Edited)
                Theme.Line($"  [{Theme.Muted}]{Markup.Escape(copy.Path)}[/]");
            return 1;
        }

        if (start.Error is { } error)
            return Fail($"Could not download the skill: {error}");

        // Said before the editor opens, so nobody looks for the other files in it.
        if (start.Draft!.Files.Count > 1)
            Theme.Line($"[{Theme.Muted}]Editing {SkillEditService.Manifest} only; the skill's other {start.Draft.Files.Count - 1} file(s) are kept as they are.[/]");
        return null;
    }

    /// <summary>Prints why the editor step failed, keeping the draft, and returns the exit code.</summary>
    public static int RenderEditorProblem(string problem, string? draft, string? format = null) => Agents.AgentEditPresenter.RenderEditorProblem(problem, draft, format);

    /// <summary>The help that shows a SKILL.md's format, for <see cref="RenderEditorProblem"/>.</summary>
    public const string CreateHelp = "protostar skills create --help";

    /// <summary>Prints how an edit ended and returns the exit code: 0 when the edit is in the registry or nothing changed.</summary>
    public static int RenderEdit(SkillEditResult result)
    {
        var name = result.Draft.Target.Skill.Name;
        switch (result.Outcome)
        {
            case EditOutcome.Unchanged:
                AnsiConsole.MarkupLine($"{Theme.Done}Nothing changed in [{Theme.Accent}]{Markup.Escape(name)}[/], so nothing was sent.");
                return 0;

            case EditOutcome.NameChanged:
                Theme.Line(
                    $"{Theme.Failed}[{Theme.Fail}]Not sent:[/] the `name:` line now says {(result.NewName is { } n ? $"'{Markup.Escape(n)}'" : "nothing")}, which would rename the skill.");
                Theme.Line(result.NewName is { } newName
                    ? $"To rename it, run {Paste($"protostar skills rename {name} {newName}")}, then edit it again."
                    : "Put the `name:` line back to edit it.");
                Kept(result.Draft.Path);
                return 1;

            case EditOutcome.Unreadable:
                Theme.Line($"{Theme.Failed}[{Theme.Fail}]The edited file could not be read back:[/] {Markup.Escape(result.Problem ?? "")}");
                Kept(result.Draft.Path);
                return 1;

            case EditOutcome.Refused:
                var push = result.Push!;
                Theme.Line(push.Status == SkillPushStatus.Stale
                    ? $"{Theme.Failed}[{Theme.Fail}]Not sent:[/] the registry moved on to v{push.Version} while you were editing v{result.Draft.Version}, and edit never overwrites it."
                    : $"{Theme.Failed}[{Theme.Fail}]The registry refused the edit:[/] {Markup.Escape(push.Message ?? push.Status.ToString())}");
                Kept(result.Draft.Path);
                if (push.Status == SkillPushStatus.Stale)
                    Theme.Line($"Run {Paste($"protostar skills edit {name}")} again to edit v{push.Version}, and copy your changes across from the kept file.");
                return 1;
        }

        AnsiConsole.MarkupLine($"{Theme.Done}Edited [{Theme.Accent}]{Markup.Escape(name)}[/]: the registry has it as v{result.Push!.Version}.");
        foreach (var copy in result.Copies ?? [])
            Theme.Line($"  This machine's copy: {SkillPullPresenter.Describe(copy)} [{Theme.Muted}]{Markup.Escape(copy.Path)}[/]");
        if (result.Problem is { } problem)
            AnsiConsole.MarkupLine($"[{Theme.Warn}]This machine's copy was not updated: {Markup.Escape(problem)}[/] Run `protostar skills pull` to bring it level.");
        return 0;
    }

    /// <summary>Prints why a create stopped before anything was written and returns the exit code, or returns <c>null</c> to go ahead.</summary>
    public static int? RenderCreateCheck(SkillCreateCheck check, IHarnessCatalog catalog)
    {
        if (check.Failure == SkillPullRunFailure.None)
            return null;
        return Fail(check.Failure == SkillPullRunFailure.NameRefused
            ? check.Detail!
            : SkillPullPresenter.FailureMessage(check.Failure, check.Detail, check.Registry, catalog) ?? "Failed.");
    }

    /// <summary>Prints what a create did and returns the exit code: 0 when the skill is written and backed up.</summary>
    /// <param name="record">Takes the push's capture record when it worked (<see cref="Capture.CapturePresenter.RecordSettled(SkillPushRunResult, Action{Capture.CaptureRecord})"/>).</param>
    public static int RenderCreate(SkillCreateResult result, IHarnessCatalog catalog, string? draft, Action<Capture.CaptureRecord> record)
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
            Draft.Discard(draft);

        Theme.Line($"Wrote [{Theme.Accent}]{Markup.Escape(name)}[/] to [{Theme.Muted}]{Markup.Escape(result.Check.Path!)}[/].");
        var push = result.Push!;
        Capture.CapturePresenter.RecordSettled(push, record);
        var entry = push.Entries.FirstOrDefault();
        if (SkillPushPresenter.FailureMessage(push, catalog) is { } failure || entry is null || !entry.Outcome.Succeeded)
        {
            Theme.Line($"{Theme.Failed}[{Theme.Fail}]Not backed up:[/] " + Markup.Escape(
                SkillPushPresenter.FailureMessage(push, catalog) ?? entry?.Outcome.Message ?? "push did not find the skill."));
            Theme.Line($"The folder stays. Back it up later with {Paste($"protostar skills push {name}")}.");
            return 1;
        }

        if (result.Cluster is { } cluster)
        {
            AnsiConsole.MarkupLine($"Backed up, but not in the cluster {Markup.Escape(cluster)}. To add it:");
            Theme.Line($"  {Paste($"protostar clusters add {cluster} {"skill:" + name}")}");
        }

        AnsiConsole.MarkupLine($"{Theme.Done}Created [{Theme.Accent}]{Markup.Escape(name)}[/] and backed it up as v{entry.Outcome.Version}.");
        return 0;
    }

    private static JsonNode Record(
        string name, string scope, string? project, int? version, string? path, bool redacted, IReadOnlyList<(string Path, long Size, bool Binary, byte[] Content)> files,
        Guid? id = null)
    {
        var record = new JsonObject { ["type"] = "skill", ["name"] = name, ["scope"] = scope };
        if (id is { } known)
            record["id"] = known;
        if (project is not null)
            record["project"] = project;
        if (version is { } v)
            record["version"] = v;
        if (path is not null)
            record["path"] = path;
        if (redacted)
            record["redacted"] = true;
        record["files"] = new JsonArray([.. files.Select(f =>
        {
            var file = new JsonObject { ["path"] = f.Path };
            // A file the registry left out of a redacted read has no size here worth giving.
            if (!f.Binary)
                file["size"] = f.Size;
            if (f.Binary || !IsText(f.Content))
                file["binary"] = true;
            else
                file["content"] = Encoding.UTF8.GetString(f.Content);
            return (JsonNode)file;
        })]);
        return record;
    }

    private static bool IsText(byte[] content)
    {
        try
        {
            _ = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    internal static string? FindFailure(SkillTargetResult find, IHarnessCatalog catalog) => find.Failure switch
    {
        SkillPullRunFailure.None => null,
        SkillPullRunFailure.SkillNotFound or SkillPullRunFailure.Ambiguous => find.Detail ?? "No such skill.",
        _ => SkillPullPresenter.FailureMessage(find.Failure, find.Detail, find.Registry, catalog),
    };

    private static void Header(string name, string about)
    {
        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(name)}[/]");
        Theme.Line($"[{Theme.Muted}]{Markup.Escape(about)}[/]");
        if (Machines.MachineLabels.NamesUnregistered(about))
            Theme.Line($"[{Theme.Muted}]{Machines.MachineLabels.UnregisteredNote}[/]");
        Console.Out.WriteLine();
    }

    // SKILL.md on standard output, unwrapped, then the other files by name.
    private static void Body(IReadOnlyList<(string Path, long Size, bool Binary, byte[] Content)> files)
    {
        if (files.FirstOrDefault(f => f.Path == SkillEditService.Manifest) is { Content: { } manifest })
        {
            var text = Encoding.UTF8.GetString(manifest);
            Console.Out.Write(text);
            if (!text.EndsWith('\n'))
                Console.Out.WriteLine();
        }

        var others = files.Where(f => f.Path != SkillEditService.Manifest).ToList();
        if (others.Count == 0)
            return;
        Console.Out.WriteLine();
        Theme.Line($"[{Theme.Muted}]Other files:[/]");
        foreach (var file in others)
            Theme.Line($"  {Markup.Escape(file.Path)} [{Theme.Muted}]({(file.Binary ? "not text, left out" : $"{file.Size} bytes")})[/]");
    }

    private static void Kept(string path) => Theme.Line($"Your edit is kept at [{Theme.Muted}]{Markup.Escape(path)}[/]");

    // Not wrapped: a message may hold a path or a command.
    private static int Fail(string message)
    {
        Theme.Line($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
        return 1;
    }

    private static string Command(string command) => $"[{Theme.Accent}]{Markup.Escape(command)}[/]";

    // A command with a name in it, quoted for any shell; in words when the name cannot be.
    private static string Paste(FormattableString command) => Command(ShellWord.Line(command) ?? ShellWord.Words(command));
}
