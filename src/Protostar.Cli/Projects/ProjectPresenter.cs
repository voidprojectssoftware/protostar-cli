using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Agents;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Skills;
using Spectre.Console;

namespace Protostar.Cli.Projects;

/// <summary>The console face of <see cref="IProjectService"/>: which project a folder is in, and what a link or unlink did.</summary>
internal static class ProjectPresenter
{
    /// <summary>Renders a folder's project and returns the exit code: 0 when the registry answered, 1 when only local facts could be shown.</summary>
    public static int RenderShow(ProjectShowResult result, bool json)
    {
        if (json)
        {
            SessionsJson.WriteObject(JsonSerializer.SerializeToNode(
                new { facts = result.Facts, project = result.Project, registryError = result.Project is null ? Problem(result.Failure, result.Detail, result.Registry) : null },
                TranscriptJson.Options)!);
            return result.Project is null ? 1 : 0;
        }

        var grid = Grid();
        grid.AddRow($"[{Theme.Muted}]Folder[/]", Markup.Escape(result.Facts.WorkingDirectory));
        if (result.Project is { } project)
            AddProject(grid, project, result.Facts);
        else
            AddLocalIdentity(grid, result.Facts);
        AddGit(grid, result.Facts);
        AnsiConsole.Write(grid);

        if (result.Project is null)
        {
            AnsiConsole.MarkupLine($"[{Theme.Warn}]The project could not be checked with the registry: {Markup.Escape(Problem(result.Failure, result.Detail, result.Registry))}[/]");
            AnsiConsole.MarkupLine($"[{Theme.Muted}]What is shown is what can be worked out on this machine; the project's name and id come from the registry.[/]");
            return 1;
        }

        RenderSuggestions(result.Project);
        return 0;
    }

    /// <summary>Renders the user's projects, short name first and origin second, and returns the exit code: 0 when listed, 1 on failure.</summary>
    public static int RenderList(ProjectListResult result, bool json)
    {
        if (result.Projects is not { } projects)
        {
            if (json)
                return SessionsJson.Error(Code(result.Failure), Sentence(Problem(result.Failure, result.Detail, result.Registry)));
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(Sentence(Problem(result.Failure, result.Detail, result.Registry)))}[/]");
            return 1;
        }

        if (json)
        {
            SessionsJson.WriteArray(projects.Select(p => JsonSerializer.SerializeToNode(p, TranscriptJson.Options)!));
            return 0;
        }

        if (projects.Count == 0)
        {
            AnsiConsole.MarkupLine($"[{Theme.Muted}]No projects yet. The first backup from a folder creates its project.[/]");
            return 0;
        }

        var table = new CliTable()
            .Column("Name")
            .Column("Origin", CellFit.Path, min: 20);
        foreach (var project in projects)
            table.AddRow(Markup.Escape(project.Name), Markup.Escape(project.Origin));
        table.Write();
        AnsiConsole.MarkupLine($"[{Theme.Muted}]Name a project by its name or id: `protostar projects link NAME`, `protostar projects rename NAME NEW-NAME`.[/]");
        return 0;
    }

    /// <summary>Renders a rename and returns the exit code: 0 when the project has the name, 1 when it was refused or failed.</summary>
    public static int RenderRename(ProjectRenameResult result, bool json)
    {
        if (result.Rename is not { } rename)
        {
            var problem = Sentence(Problem(result.Failure, result.Detail, result.Registry));
            if (json)
                return SessionsJson.Error(Code(result.Failure), problem);
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(problem)}[/]");
            return 1;
        }

        if (json)
        {
            SessionsJson.WriteObject(JsonSerializer.SerializeToNode(rename, TranscriptJson.Options)!);
            return 0;
        }

        AnsiConsole.MarkupLine(rename.Outcome == "unchanged"
            ? $"The project is already named [bold]{Markup.Escape(rename.Project.Name)}[/]. Nothing changed."
            : $"Renamed the project to [bold]{Markup.Escape(rename.Project.Name)}[/]. Its old name is free now, and nothing redirects from it.");
        var grid = Grid();
        grid.AddRow($"[{Theme.Muted}]Project[/]", $"[bold]{Markup.Escape(rename.Project.Name)}[/]");
        grid.AddRow($"[{Theme.Muted}]Origin[/]", Markup.Escape(rename.Project.Origin));
        grid.AddRow($"[{Theme.Muted}]Id[/]", rename.Project.Id.ToString());
        AnsiConsole.Write(grid);
        return 0;
    }

    /// <summary>Renders a link or unlink and returns the exit code: 0 when it was done, 1 when it failed.</summary>
    /// <param name="json"><c>--json</c>: the <see cref="ChangeRecord"/>, or the error object.</param>
    public static int RenderChange(ProjectLinkResult result, bool json = false)
    {
        if (result.Change is not { } change)
        {
            if (json)
                return SessionsJson.Error(Code(result.Failure), Sentence(Problem(result.Failure, result.Detail, result.Registry)));
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(Sentence(Problem(result.Failure, result.Detail, result.Registry)))}[/]");
            return 1;
        }

        if (json)
        {
            SessionsJson.WriteObject(ChangeRecord(result, change));
            return 0;
        }

        AnsiConsole.MarkupLine(change.Outcome switch
        {
            "linked" => $"Linked this folder to [bold]{Markup.Escape(change.Project.Name)}[/]. Its sessions moved with it.",
            "unlinked" => $"Unlinked this folder. It now belongs to [bold]{Markup.Escape(change.Project.Name)}[/].",
            "separated" => $"This folder shared its project with other copies of the repo. It now has its own: [bold]{Markup.Escape(change.Project.Name)}[/]. Run `protostar projects unlink` again to rejoin.",
            "nothingToUnlink" => "This folder is not linked and is already its own project. Nothing changed.",
            _ => Markup.Escape(change.Outcome),
        });

        var grid = Grid();
        grid.AddRow($"[{Theme.Muted}]Folder[/]", Markup.Escape(result.Facts.WorkingDirectory));
        AddProject(grid, change.Project, result.Facts);
        if (change.Outcome != "nothingToUnlink")
        {
            if (change.MovedSkills.Count > 0 || result.LeftSkills is null)
            {
                grid.AddRow($"[{Theme.Muted}]Skills moved[/]", change.MovedSkills.Count == 0
                    ? $"[{Theme.Muted}]none[/]"
                    : Markup.Escape(string.Join(", ", change.MovedSkills)));
            }
            if (change.MovedAgents.Count > 0)
                grid.AddRow($"[{Theme.Muted}]Agents moved[/]", Markup.Escape(string.Join(", ", change.MovedAgents)));
            if (change.MovedMemory.Count > 0)
                grid.AddRow($"[{Theme.Muted}]Memory moved[/]", Markup.Escape(string.Join(", ", change.MovedMemory.Select(f => f.Path))));
            if (change.MergedMemory.Count > 0)
                grid.AddRow($"[{Theme.Muted}]Memory merged[/]", Markup.Escape(string.Join(", ", change.MergedMemory.Select(f => f.Path))));
        }
        AnsiConsole.Write(grid);

        if (change.MergedMemory.Count > 0)
            RenderMergedMemory(change.MergedMemory, change.Project.Name);
        if (change.Outcome == "unlinked")
            AnsiConsole.MarkupLine($"[{Theme.Muted}]Memory stays where the link put it. This folder's next memory push goes to {Markup.Escape(change.Project.Name)}.[/]");

        if (result.LeftSkills is { } left)
            RenderLeftSkills(left, result.LeftFrom ?? "the earlier project", change.Project.Name);
        if (result.LeftAgents is { } leftAgents)
            RenderLeftAgents(leftAgents, result.LeftFrom ?? "the earlier project", change.Project.Name);
        return 0;
    }

    /// <summary>A link or unlink as <c>--json</c> prints it: the registry's change, then <c>folder</c> and <c>leftBehind</c>.</summary>
    /// <remarks>
    /// The change is <c>outcome</c>, <c>project</c> (as <c>projects --json</c> prints it), <c>movedSkills</c>, <c>movedAgents</c>,
    /// <c>movedMemory</c> and <c>mergedMemory</c>. <c>leftBehind</c>, when the folder holds copies that stay the earlier project's,
    /// is <c>from</c>, <c>skills</c> and <c>agents</c>, each <c>name</c> and <c>fate</c>.
    /// </remarks>
    internal static JsonObject ChangeRecord(ProjectLinkResult result, ProjectLinkChange change)
    {
        var record = JsonSerializer.SerializeToNode(change, TranscriptJson.Options)!.AsObject();
        record["folder"] = result.Facts.WorkingDirectory;
        if (result.LeftSkills is not null || result.LeftAgents is not null)
        {
            var left = new JsonObject();
            if (result.LeftFrom is { } from)
                left["from"] = from;
            left["skills"] = JsonSerializer.SerializeToNode(result.LeftSkills ?? [], TranscriptJson.Options);
            left["agents"] = JsonSerializer.SerializeToNode(result.LeftAgents ?? [], TranscriptJson.Options);
            record["leftBehind"] = left;
        }

        return record;
    }

    // Memory files at a path the project already had: their versions are kept in its file, but only one content is live (registry#160).
    private static void RenderMergedMemory(IReadOnlyList<LinkedMemoryFile> merged, string project)
    {
        var (files, them) = merged.Count == 1 ? ("This file was", "it") : ("These files were", "them");
        AnsiConsole.MarkupLine($"{files} already in {Markup.Escape(project)}. Each now keeps both folders' versions in one file, so nothing is lost. " +
            "The copy changed last is the live content. Other machines get the other copy on their next pull, beside the file or merged into MEMORY.md.");
        Theme.Line($"  The text was not merged. Tidy {them} with {Markup.Escape("`protostar memories edit <path>`")}.");
        Theme.Line($"  A note that belongs elsewhere moves with {Markup.Escape("`protostar memories move <id> --to <project>`")}.");
        foreach (var file in merged)
            Theme.Line($"  [{Theme.Muted}]{Markup.Escape(file.Path)}  {file.Id}[/]");
    }

    // The project skills that stay in the folder as the earlier project's, and what becomes of each (cli#129).
    private static void RenderLeftSkills(IReadOnlyList<SkillLeftBehind> left, string from, string here)
    {
        var (skills, stay, they) = left.Count == 1 ? ("1 skill", "stays", "It") : ($"{left.Count} skills", "stay", "They");
        AnsiConsole.MarkupLine($"{skills} of project [bold]{Markup.Escape(from)}[/] {stay} in this folder. " +
            $"{they} synced here as that project's and did not move with the folder:");
        var grid = Grid();
        foreach (var skill in left)
            grid.AddRow($"  [bold]{Markup.Escape(skill.Name)}[/]", Markup.Escape(Fate(skill, from, here)));
        AnsiConsole.Write(grid);
    }

    internal static string Fate(SkillLeftBehind skill, string from, string here)
    {
        const string next = "the next backup (the capture hook, `protostar skills push` or `protostar setup`)";
        return skill.Fate switch
        {
            LeftSkillFate.StillLinked =>
                $"unchanged here, so it stays {from}'s skill and `protostar skills pull` keeps it up to date from there. " +
                $"If you change it here, {next} backs it up as a new skill of {here} instead.",
            LeftSkillFate.ChangedHere => $"changed here since it was pulled, so it now belongs to {here}: {next} backs it up there as a new skill.",
            LeftSkillFate.FolderHasOwn =>
                $"{here} has its own '{skill.Name}', and this copy now counts as a copy of that one. Run `protostar skills list` to compare them.",
            LeftSkillFate.GoneFromProject => $"{from} no longer has it, so it now belongs to {here}: {next} backs it up there as a new skill.",
            LeftSkillFate.Removed => "deleted or renamed in the registry since it was pulled, so it is not backed up. `protostar skills list` says what to do with it.",
            _ => "the registry did not list its skills, so this could not be worked out. `protostar skills list` says what becomes of it.",
        };
    }

    // The project agents that stay in the folder as the earlier project's, and what becomes of each: the skills' list, for agents.
    private static void RenderLeftAgents(IReadOnlyList<AgentLeftBehind> left, string from, string here)
    {
        var (agents, stay, they) = left.Count == 1 ? ("1 agent", "stays", "It") : ($"{left.Count} agents", "stay", "They");
        AnsiConsole.MarkupLine($"{agents} of project [bold]{Markup.Escape(from)}[/] {stay} in this folder. " +
            $"{they} synced here as that project's and did not move with the folder:");
        var grid = Grid();
        foreach (var agent in left)
            grid.AddRow($"  [bold]{Markup.Escape(agent.Name)}[/]", Markup.Escape(Fate(agent, from, here)));
        AnsiConsole.Write(grid);
    }

    internal static string Fate(AgentLeftBehind agent, string from, string here)
    {
        const string next = "the next backup (the capture hook at the end of a session, `protostar agents push` or `protostar setup`)";
        return agent.Fate switch
        {
            LeftAgentFate.StillLinked =>
                $"unchanged here, so it stays {from}'s agent and `protostar agents pull` keeps it up to date from there. " +
                $"If you change it here, {next} backs it up as a new agent of {here} instead.",
            LeftAgentFate.ChangedHere => $"changed here since it was pulled, so it now belongs to {here}: {next} backs it up there as a new agent.",
            LeftAgentFate.FolderHasOwn =>
                $"{here} has its own '{agent.Name}', and this copy now counts as a copy of that one. Run `protostar agents list` to compare them.",
            LeftAgentFate.GoneFromProject => $"{from} no longer has it, so it now belongs to {here}: {next} backs it up there as a new agent.",
            LeftAgentFate.Removed => "deleted or renamed in the registry since it was pulled, so it is not backed up. `protostar agents list` says what to do with it.",
            _ => "the registry did not list its agents, so this could not be worked out. `protostar agents list` says what becomes of it.",
        };
    }

    private static Grid Grid()
    {
        var grid = new Grid();
        grid.AddColumn(new GridColumn().NoWrap().PadRight(2));
        grid.AddColumn();
        return grid;
    }

    private static void AddProject(Grid grid, RemoteProject project, ProjectFacts facts)
    {
        grid.AddRow($"[{Theme.Muted}]Project[/]", $"[bold]{Markup.Escape(project.Name)}[/]");
        if (project.Origin is { Length: > 0 } origin && !string.Equals(origin, project.Name, StringComparison.Ordinal))
            grid.AddRow($"[{Theme.Muted}]Origin[/]", Markup.Escape(origin));
        grid.AddRow($"[{Theme.Muted}]Id[/]", project.ProjectId is { } id ? id.ToString() : $"[{Theme.Muted}]none yet: the first backup from here creates it[/]");
        grid.AddRow($"[{Theme.Muted}]Recognised by[/]", Markup.Escape(Recognition(project.RecognisedBy, facts)));
        if (project.Subpath is { Length: > 0 } subpath)
            grid.AddRow($"[{Theme.Muted}]Subfolder[/]", Markup.Escape(subpath));
        if (!string.Equals(project.Folder, facts.WorkingDirectory, StringComparison.Ordinal))
            grid.AddRow($"[{Theme.Muted}]Filed by[/]", Markup.Escape(project.Folder) + (facts.IsGit ? $" [{Theme.Muted}](the repo's main worktree on this machine)[/]" : ""));
    }

    // Offline: what the registry would key the folder by, without its project name or id.
    private static void AddLocalIdentity(Grid grid, ProjectFacts facts)
    {
        var identity = facts switch
        {
            { IsGit: true, RootCommit: { } root } => $"the repo whose root commit is {Short(root)}",
            { IsGit: true, Shallow: true } => "a shallow clone: matched by its remote once the registry knows it, else by this machine and path",
            { IsGit: true } => "a repo with no commits yet: this machine and path",
            _ => "this machine and path (not a git repo)",
        };
        grid.AddRow($"[{Theme.Muted}]Identity[/]", Markup.Escape(identity));
        if (facts.Subpath is { Length: > 0 } subpath)
            grid.AddRow($"[{Theme.Muted}]Subfolder[/]", Markup.Escape(subpath.TrimEnd('/', '\\')));
    }

    private static void AddGit(Grid grid, ProjectFacts facts)
    {
        if (!facts.IsGit)
        {
            grid.AddRow($"[{Theme.Muted}]Git[/]", $"[{Theme.Muted}]not a git repo[/]");
            return;
        }

        var parts = new List<string>();
        if (facts.RootCommit is { } root)
            parts.Add($"root {Short(root)} on {facts.DefaultBranch}");
        if (facts.Shallow)
            parts.Add("shallow clone");
        if ((facts.Remotes.FirstOrDefault(r => r.Name == "origin") ?? facts.Remotes.FirstOrDefault()) is { } remote)
            parts.Add($"{remote.Name} {remote.Url}");
        if (facts.MainWorktree is { } main && facts.TopLevel is { } top && !string.Equals(main, top, StringComparison.Ordinal))
            parts.Add($"worktree of {main}");
        grid.AddRow($"[{Theme.Muted}]Git[/]", Markup.Escape(string.Join(", ", parts)));
    }

    private static void RenderSuggestions(RemoteProject project)
    {
        if (project.Suggestions.Count == 0)
            return;

        AnsiConsole.MarkupLine("This folder might belong to another project. Nothing is linked until you say so:");
        foreach (var suggestion in project.Suggestions)
        {
            AnsiConsole.MarkupLine($"  [bold]{Markup.Escape(suggestion.Name)}[/] [{Theme.Muted}]({suggestion.ProjectId}): {Markup.Escape(suggestion.Reason)}[/]");
            AnsiConsole.MarkupLine($"    protostar projects link {suggestion.ProjectId}");
        }
    }

    private static string Recognition(string recognisedBy, ProjectFacts facts) => recognisedBy switch
    {
        "link" => "a link you made from this folder (`protostar projects unlink` removes it)",
        "rootCommit" => $"the repo's root commit {Short(facts.RootCommit)}",
        "previousRootCommit" => "a root commit this checkout had before its history changed",
        "remote" => "its remote: a shallow clone's own root commit cannot be trusted",
        "folder" => facts.IsGit ? "this machine and path (a shallow clone of a remote no full clone has reported yet)" : "this machine and path (not a git repo)",
        "new" => facts.RootCommit is { } root
            ? $"the repo's root commit {Short(root)}, which no backup has reported yet"
            : "this machine and path, which no backup has reported yet",
        _ => recognisedBy,
    };

    private static string Short(string? commit) => commit is null ? "(none)" : commit[..Math.Min(12, commit.Length)];

    // The --json error code for a list or rename that failed (docs/reference/json-output.md#errors).
    private static string Code(ProjectFailure failure) => failure switch
    {
        ProjectFailure.InvalidRegistry => SessionsJson.InvalidRegistry,
        ProjectFailure.NotLoggedIn => SessionsJson.NotSignedIn,
        ProjectFailure.SessionExpired => SessionsJson.SessionExpired,
        ProjectFailure.Incompatible => SessionsJson.RegistryIncompatible,
        ProjectFailure.ReadOnlyToken => SessionsJson.ReadOnlyToken,
        ProjectFailure.Refused => "refused",
        _ => SessionsJson.RegistryUnreachable,
    };

    // A problem printed on its own line starts with a capital; Problem's text is written to follow "could not be checked: ".
    private static string Sentence(string problem) => problem.Length == 0 ? problem : char.ToUpperInvariant(problem[0]) + problem[1..];

    private static string Problem(ProjectFailure failure, string? detail, Uri? registry)
    {
        var authority = registry?.GetLeftPart(UriPartial.Authority) ?? "";
        return failure switch
        {
            ProjectFailure.NotLoggedIn => $"not signed in to {authority}. Run `protostar setup` to sign in and set this machine up.",
            ProjectFailure.SessionExpired => detail ?? $"your session for {authority} has expired. Run `protostar auth login` again.",
            ProjectFailure.InvalidRegistry => detail ?? "invalid registry URL.",
            ProjectFailure.ReadOnlyToken => Auth.AccessTokenPresenter.ReadOnlyChange,
            _ => detail ?? $"could not reach {authority}.",
        };
    }
}
