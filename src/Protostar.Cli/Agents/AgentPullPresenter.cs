using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sync;
using Spectre.Console;

namespace Protostar.Cli.Agents;

/// <summary>The console face of <see cref="IAgentPullService"/>: the registry comparison table and the pull results.</summary>
internal static class AgentPullPresenter
{
    /// <summary>Whether <paramref name="failure"/> means the registry could not be asked, so <c>agents list</c> lists this machine instead.</summary>
    public static bool RegistryNotAsked(AgentPullRunFailure failure) => failure is
        AgentPullRunFailure.NotLoggedIn or AgentPullRunFailure.SessionExpired or AgentPullRunFailure.RegistryUnreachable
        or AgentPullRunFailure.Incompatible or AgentPullRunFailure.RegistryTooOld or AgentPullRunFailure.ListFailed
        or AgentPullRunFailure.SyncStateFailed;

    /// <summary>
    /// Renders the agents on this machine alone, for <c>agents list --local</c> or when <paramref name="failure"/> says the
    /// registry could not be asked, and returns the exit code: 0, or 1 when there is a failure.
    /// </summary>
    /// <param name="names">Only these agents, matched ignoring case; empty lists every one.</param>
    public static int RenderLocal(AgentDiscoveryResult here, IReadOnlyList<string> names, AgentRemoteResult? failure, IHarnessCatalog catalog, bool json,
        IReadOnlyDictionary<string, LocalBackup>? backups = null)
    {
        var agents = here.Agents.Where(a => names.Count == 0 || names.Contains(a.Name!, StringComparer.OrdinalIgnoreCase)).ToList();
        var problem = failure is null ? null : FailureMessage(failure.Failure, failure.Detail, failure.Registry, catalog);
        var unknown = here.Failure == Skills.SkillQueryFailure.None ? null
            : here.Failure == Skills.SkillQueryFailure.UnknownHarness ? FailureMessage(AgentPullRunFailure.UnknownHarness, here.OffendingHarnessId, null, catalog)
            : FailureMessage(AgentPullRunFailure.Unsupported, here.OffendingHarnessId, null, catalog);
        if (json)
        {
            if (unknown is not null)
                return Sessions.SessionsJson.Error(Sessions.SessionsJson.UnknownHarness, unknown);
            if (problem is not null)
                return Sessions.SessionsJson.FailedList(AgentJson.Code(failure!.Failure)!, problem, agents.Select(AgentJson.LocalRecord));
            Sessions.SessionsJson.WriteArray(agents.Select(AgentJson.LocalRecord));
            return 0;
        }

        if (unknown is not null)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(unknown)}[/]");
            return 1;
        }

        if (agents.Count > 0)
        {
            var table = new CliTable()
                .Column("Scope")
                .Column("Name");
            if (backups is not null)
                table.Column(LocalBackupPresenter.Heading);
            table.Column("File", CellFit.Path, drop: 2, min: 16)
                .Column("Description", CellFit.Text, drop: 1, max: 60);
            foreach (var agent in agents)
            {
                var cells = new List<CliCell> { agent.Scope == AgentScope.Personal ? "personal" : "project", Markup.Escape(agent.Name!) };
                if (backups is not null)
                    cells.Add(LocalBackupPresenter.Cell(backups.GetValueOrDefault(agent.Path)));
                cells.Add($"[{Theme.Muted}]{Markup.Escape(agent.RelativePath)}[/]");
                cells.Add(agent.Description is { } description ? Markup.Escape(description) : $"[{Theme.Muted}](no description)[/]");
                table.AddRow([.. cells]);
            }
            table.Write();
            if (backups is not null)
                LocalBackupPresenter.WriteNotBackedUp(agents.Select(a => backups.GetValueOrDefault(a.Path)), "agent", "protostar agents push");
        }

        if (problem is not null)
        {
            AnsiConsole.MarkupLine(
                $"[{Theme.Fail}]{Markup.Escape(problem)}[/] [{Theme.Muted}]" +
                (agents.Count > 0 ? "Showing only the agents on this machine." : "No agents on this machine to show.") + "[/]");
            return 1;
        }

        if (agents.Count == 0)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]{(names.Count == 0 ? "No agents on this machine." : "No agent by that name on this machine.")}[/]");
        return 0;
    }

    /// <summary>Renders a registry comparison, as a table or as <see cref="AgentJson"/> records, and returns the exit code (0 on success, otherwise 1).</summary>
    /// <param name="names">The names the list was filtered to; empty or <c>null</c> for the whole registry, which the closing line then speaks for.</param>
    /// <param name="ids"><c>--ids</c>: put each agent's registry id under its name. <c>--json</c> always has them.</param>
    public static int RenderList(AgentRemoteResult result, IHarnessCatalog catalog, bool json, IReadOnlyList<string>? names = null, bool ids = false)
    {
        if (json)
        {
            if (FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } message)
                return Sessions.SessionsJson.Error(AgentJson.Code(result.Failure)!, message);
            Sessions.SessionsJson.WriteArray(result.Agents.Select(AgentJson.CompareRecord));
            return 0;
        }

        if (Failure(result.Failure, result.Detail, result.Registry, catalog) is { } code)
            return code;

        var authority = Authority(result.Registry);
        if (result.Agents.Count == 0)
        {
            AnsiConsole.MarkupLine($"[{Theme.Muted}]No agents in {Markup.Escape(authority)} and none here.[/]");
            return 0;
        }

        var showHarness = result.Agents.Select(a => a.Harness.Id).Distinct().Count() > 1;
        var table = new CliTable();
        if (showHarness)
            table.Column("Harness", drop: 1);
        // Scope tells two agents of one name apart, so it stays; the file, then the machine, give way first.
        table.Column("Scope", CellFit.Path).Column("Name").Column("Registry").Column("This machine").Column("From", drop: 3).Column("File", CellFit.Path, drop: 2, min: 16);
        foreach (var agent in result.Agents)
        {
            var cells = new List<CliCell>();
            if (showHarness)
                cells.Add(Markup.Escape(agent.Harness.Id));
            cells.Add(Scope(agent.Project));
            cells.Add(Markup.Escape(agent.Name) + (ids && agent.Remote?.Id is { } id ? $"\n[{Theme.Muted}]{id}[/]" : ""));
            cells.Add(agent.Remote is { } remote ? $"v{remote.Version}" : $"[{Theme.Muted}]-[/]");
            var (state, note) = Parts(agent, result.Version);
            cells.Add(note is null ? state : state + table.Note(Markup.Escape(note)));
            cells.Add(Machines.MachineLabels.Cell(agent.Remote?.Provenance, table));
            cells.Add($"[{Theme.Muted}]{Markup.Escape(FileCell(agent))}[/]");
            table.AddRow(cells.ToArray());
        }
        table.Write();

        var pullable = result.Agents.Count(a => a.State is AgentSyncState.NotInstalled or AgentSyncState.UpdateAvailable);
        if (result.Version is { } version)
        {
            var name = result.Agents.FirstOrDefault(a => a.Remote is not null)?.Remote?.Name ?? string.Empty;
            AnsiConsole.MarkupLine(pullable > 0
                ? $"Run {Markup.Escape(ShellWord.Inline($"protostar agents pull {name} --version {version}"))} to install v{version}."
                : $"Nothing here would be replaced by v{version} without --force.");
            return 0;
        }

        var conflicts = result.Agents.Count(a => a.State == AgentSyncState.Conflict);
        var changedBoth = result.Agents.Count(a => a.State == AgentSyncState.ChangedBoth);
        var elsewhere = result.Agents.Count(a => a.State == AgentSyncState.OtherProject);
        AnsiConsole.MarkupLine(pullable > 0
            ? $"{pullable} can be pulled from [{Theme.Muted}]{Markup.Escape(authority)}[/]. Run `protostar agents pull` to get {(pullable == 1 ? "it" : "them")}."
            : conflicts > 0 || changedBoth > 0
                ? $"Nothing else can be pulled from [{Theme.Muted}]{Markup.Escape(authority)}[/]."
                : Skills.SkillPullPresenter.AllHere(names, authority, result.Agents.All(a => a.State == AgentSyncState.UpToDate)));
        if (conflicts > 0)
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{conflicts} cannot be pulled until the conflict is resolved[/] [{Theme.Muted}](--force does not override a conflict)[/].");
        if (elsewhere > 0)
            AnsiConsole.MarkupLine(elsewhere == 1
                ? $"[{Theme.Muted}]1 belongs to another project and is only pulled from a checkout of that project.[/]"
                : $"[{Theme.Muted}]{elsewhere} belong to other projects and are only pulled from a checkout of their project.[/]");
        foreach (var both in result.Agents.Where(a => a.State == AgentSyncState.ChangedBoth))
            AgentPushPresenter.ResolutionHelp(both.Name, both.Remote?.Version);
        return 0;
    }

    /// <summary>Renders a pull run and returns the exit code (0 when no agent failed or conflicted, otherwise 1).</summary>
    public static int RenderPull(AgentPullRunResult result, IHarnessCatalog catalog)
    {
        if (Failure(result.Failure, result.Detail, result.Registry, catalog) is { } code)
            return code;

        var authority = Authority(result.Registry);
        if (result.Entries.Count == 0)
        {
            AnsiConsole.MarkupLine($"[{Theme.Muted}]No agents in {Markup.Escape(authority)}. Nothing to pull.[/]");
            return 0;
        }

        var showHarness = result.Entries.Select(e => e.Harness.Id).Distinct().Count() > 1;
        var table = new CliTable();
        if (showHarness)
            table.Column("Harness", drop: 1);
        table.Column("Scope", CellFit.Path, drop: 3).Column("Name").Column("Result").Column("Path", CellFit.Path, drop: 2, min: 16);
        foreach (var entry in result.Entries)
        {
            var cells = new List<CliCell>();
            if (showHarness)
                cells.Add(Markup.Escape(entry.Harness.Id));
            cells.Add(Scope(entry.Project));
            cells.Add(Markup.Escape(entry.Name));
            cells.Add(entry.Message is { } message ? Outcome(entry) + table.Note(Markup.Escape(message)) : Outcome(entry));
            cells.Add($"[{Theme.Muted}]{Markup.Escape(CliTable.FromHome(entry.Path))}[/]");
            table.AddRow(cells.ToArray());
        }
        table.Write();

        int Of(AgentPullStatus status) => result.Entries.Count(e => e.Status == status && !e.Dismissed);
        var came = Of(AgentPullStatus.Installed) + Of(AgentPullStatus.Updated) + Of(AgentPullStatus.FollowedRename);
        var quiet = Of(AgentPullStatus.UpToDate) + Of(AgentPullStatus.OtherProject) + result.Entries.Count(e => e.Dismissed);
        if (came > 0 && came + quiet == result.Entries.Count && result.Warning is null)
        {
            // Everything that moved, moved: the milestone replaces the counts line.
            var already = Theme.Counts(
                (Of(AgentPullStatus.UpToDate), "already here", null),
                (Of(AgentPullStatus.OtherProject), "left for other projects' checkouts", null),
                (result.Entries.Count(e => e.Dismissed), "dismissed", null));
            Array.ForEach(Theme.Milestone(
                $"{(came == 1 ? "1 agent" : $"{came} agents")} came down from [{Theme.Muted}]{Markup.Escape(authority)}[/]{(already is null ? "" : $"; {already}")}.",
                $"New Claude Code sessions here pick {(came == 1 ? "it" : "them")} up."), Theme.Line);
            return 0;
        }

        AnsiConsole.MarkupLine($"From [{Theme.Muted}]{Markup.Escape(authority)}[/]: " + Theme.Counts(
            (Of(AgentPullStatus.Installed), "installed", null),
            (Of(AgentPullStatus.Updated), "updated", null),
            (Of(AgentPullStatus.UpToDate), "already up to date", null),
            (Of(AgentPullStatus.LocalChanges), "kept because of local changes", Theme.Warn),
            (Of(AgentPullStatus.ChangedBoth), "kept because they changed here and in the registry", Theme.Warn),
            (Of(AgentPullStatus.Conflict), "skipped as conflicts", Theme.Fail),
            (Of(AgentPullStatus.Failed), "failed", Theme.Fail),
            (Of(AgentPullStatus.OtherProject), "left for other projects' checkouts", Theme.Muted),
            (Of(AgentPullStatus.FollowedRename), "renamed here to follow the registry", null),
            (Of(AgentPullStatus.RemovedInRegistry), "kept although deleted or renamed in the registry", Theme.Warn),
            (Of(AgentPullStatus.OffDefaultBranch), "not written on this branch", Theme.Warn),
            (Of(AgentPullStatus.Unknown), "left as they are: the registry gave no answer about them", Theme.Fail),
            (result.Entries.Count(e => e.Dismissed), "dismissed (kept here unsynced)", Theme.Muted)) + ".");
        if (result.Warning is { } warning)
            AnsiConsole.MarkupLine($"[{Theme.Warn}]{Markup.Escape(warning)}[/]");
        if (result.Entries.Any(e => e.Status == AgentPullStatus.LocalChanges))
            AnsiConsole.MarkupLine($"[{Theme.Muted}]Back up local changes with `protostar agents push`, or overwrite them with `protostar agents pull NAME --force`.[/]");
        foreach (var entry in result.Entries.Where(e => e.Status == AgentPullStatus.ChangedBoth))
            AgentPushPresenter.ResolutionHelp(entry.Name, result.Version is null ? entry.Version : null);

        return result.Succeeded ? 0 : 1;
    }

    /// <summary>Renders an <c>agents dismiss</c> run: one line per copy now kept here unsynced, and returns the exit code.</summary>
    public static int RenderDismiss(AgentPullRunResult result, IHarnessCatalog catalog)
    {
        if (Failure(result.Failure, result.Detail, result.Registry, catalog) is { } code)
            return code;

        foreach (var entry in result.Entries)
            AnsiConsole.MarkupLine($"Dismissed [bold]{Markup.Escape(entry.Name)}[/] at [{Theme.Muted}]{Markup.Escape(entry.Path)}[/]: {Markup.Escape(entry.Message ?? string.Empty)}");
        return 0;
    }

    // The states whose text does not already carry the note get it after, when there is one.
    internal static string Describe(AgentComparison agent, int? version = null)
    {
        var (state, note) = Parts(agent, version);
        var labelled = agent.State is AgentSyncState.Conflict or AgentSyncState.OtherProject or AgentSyncState.RemovedInRegistry or AgentSyncState.Unknown;
        return labelled ? $"{state}: {Markup.Escape(note ?? string.Empty)}"
            : note is null ? state
            : $"{state} {Markup.Escape(note)}";
    }

    // The state as markup, and the note that explains it, which a table prints under itself.
    private static (string State, string? Note) Parts(AgentComparison agent, int? version) => agent.State switch
    {
        AgentSyncState.Conflict => ($"[{Theme.Fail}]conflict[/]", agent.Note),
        AgentSyncState.OtherProject => ($"[{Theme.Muted}]other project[/]", agent.Note),
        AgentSyncState.RemovedInRegistry when agent.Remote is not null => ($"[{Theme.Warn}]a new agent took this name[/]", agent.Note),
        AgentSyncState.RemovedInRegistry => ($"[{Theme.Warn}]gone from the registry[/]", agent.Note),
        AgentSyncState.Unknown => ($"[{Theme.Fail}]unknown[/]", agent.Note),
        AgentSyncState.UpToDate or AgentSyncState.UpdateAvailable or AgentSyncState.LocalOnly => (State(agent, version), agent.Note),
        _ => (State(agent, version), null),
    };

    private static string State(AgentComparison agent, int? version) => agent.State switch
    {
        AgentSyncState.UpToDate when version is { } pinned => $"[{Theme.Ok}]matches v{pinned}[/]",
        AgentSyncState.UpToDate => $"[{Theme.Ok}]up to date[/]",
        AgentSyncState.NotInstalled => $"[{Theme.Accent}]not installed[/]",
        AgentSyncState.UpdateAvailable when version is { } pinned => agent.LocalVersion is { } have
            ? $"[{Theme.Warn}]can be replaced with v{pinned} (have v{have}, unedited)[/]"
            : $"[{Theme.Warn}]can be replaced with v{pinned} (unedited)[/]",
        AgentSyncState.UpdateAvailable => agent.LocalVersion is { } v ? $"[{Theme.Warn}]update available (have v{v})[/]" : $"[{Theme.Warn}]update available[/]",
        AgentSyncState.LocalChanges => $"[{Theme.Fail}]local changes[/]",
        AgentSyncState.ChangedBoth => agent.LocalVersion is { } based and > 0
            ? $"[{Theme.Fail}]changed here and in the registry[/] (this copy is based on v{based})"
            : $"[{Theme.Fail}]changed here and in the registry[/]",
        _ => $"[{Theme.Muted}]only here (not backed up)[/]",
    };

    /// <summary>Markup for what a pull did with one agent, with its message. Also used by <c>setup</c>.</summary>
    internal static string Describe(AgentPullEntry entry) =>
        entry.Status is AgentPullStatus.Conflict or AgentPullStatus.OtherProject or AgentPullStatus.FollowedRename or AgentPullStatus.RemovedInRegistry or AgentPullStatus.OffDefaultBranch
            or AgentPullStatus.Unknown
            ? $"{Outcome(entry)}: {Markup.Escape(entry.Message ?? string.Empty)}"
        : entry.Message is { } message ? $"{Outcome(entry)} {Markup.Escape(message)}"
        : Outcome(entry);

    // What a pull did, as markup, without the message that explains it, which a table prints under itself.
    private static string Outcome(AgentPullEntry entry) => entry.Status switch
    {
        AgentPullStatus.Installed => $"[{Theme.Ok}]installed v{entry.Version}[/]",
        AgentPullStatus.Updated => $"[{Theme.Ok}]updated to v{entry.Version}[/]",
        AgentPullStatus.UpToDate => $"[{Theme.Muted}]up to date (v{entry.Version})[/]",
        AgentPullStatus.LocalChanges => $"[{Theme.Warn}]kept: has local changes[/]",
        AgentPullStatus.ChangedBoth => $"[{Theme.Warn}]kept: changed here and in the registry[/]",
        AgentPullStatus.Conflict => $"[{Theme.Fail}]conflict[/]",
        AgentPullStatus.OtherProject => $"[{Theme.Muted}]not here[/]",
        AgentPullStatus.FollowedRename => $"[{Theme.Ok}]followed the rename[/]",
        AgentPullStatus.RemovedInRegistry when entry.Dismissed => $"[{Theme.Muted}]kept, removed from the registry[/]",
        AgentPullStatus.RemovedInRegistry => $"[{Theme.Warn}]kept, removed from the registry[/]",
        AgentPullStatus.OffDefaultBranch => $"[{Theme.Warn}]not synced here[/]",
        AgentPullStatus.Unknown => $"[{Theme.Fail}]unknown, left as it is[/]",
        _ => $"[{Theme.Fail}]failed[/]",
    };

    /// <summary>The agent's file, relative to the agents folder: this machine's when it has one, otherwise the registry's.</summary>
    /// <remarks>
    /// This machine's file comes first because it is the one the user can open, and a rename moves it while the registry keeps
    /// the path the current version was pushed from (cli#258). Its folder is the registry's, as a pull puts it there.
    /// </remarks>
    internal static string FileCell(AgentComparison agent)
    {
        if (agent.LocalPath is not { } local)
            return agent.Remote?.Path ?? "";
        var folder = agent.Remote?.Path is { } remote ? Path.GetDirectoryName(remote) : null;
        return string.IsNullOrEmpty(folder) ? Path.GetFileName(local) : $"{folder.Replace('\\', '/')}/{Path.GetFileName(local)}";
    }

    /// <summary>Why a run stopped early, as plain text; <c>null</c> when it went ahead. Also used by <c>setup</c>.</summary>
    internal static string? FailureMessage(AgentPullRunFailure failure, string? detail, Uri? registry, IHarnessCatalog catalog)
    {
        var authority = Authority(registry);
        return failure switch
        {
            AgentPullRunFailure.None => null,
            AgentPullRunFailure.UnknownHarness => $"Unknown harness '{detail}'. Known: {catalog.KnownIds}",
            AgentPullRunFailure.Unsupported => $"Harness '{detail}' has no custom agents.",
            AgentPullRunFailure.NoHarness => "No harness with custom agents was found on this machine.",
            AgentPullRunFailure.NotLoggedIn => SignInPresenter.NotSignedIn(authority),
            AgentPullRunFailure.SessionExpired => detail ?? $"Your session for {authority} has expired. Run `protostar auth login` again.",
            AgentPullRunFailure.RegistryUnreachable => $"Could not reach the registry at {authority}.",
            AgentPullRunFailure.ListFailed => $"Could not list agents in {authority}: {detail}",
            AgentPullRunFailure.SyncStateFailed => Skills.SkillPullPresenter.SyncStateFailure("agents", authority, detail),
            AgentPullRunFailure.AgentNotFound => $"There is no agent named '{detail}' in {authority}. Run `protostar agents list` to see what is there.",
            AgentPullRunFailure.VersionNotFound => $"Could not fetch that version from {authority}: {detail}",
            AgentPullRunFailure.ReadOnlyToken => Auth.AccessTokenPresenter.ReadOnlyChange,
            AgentPullRunFailure.NothingToDismiss =>
                $"Nothing to dismiss: no copy of '{detail}' here is a copy of an agent deleted or renamed in {authority}. Run `protostar agents list` to see what is there.",
            _ => detail,
        };
    }

    private static int? Failure(AgentPullRunFailure failure, string? detail, Uri? registry, IHarnessCatalog catalog)
    {
        if (FailureMessage(failure, detail, registry, catalog) is not { } message)
            return null;
        AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
        return 1;
    }

    private static string Scope(string? project) => project is null ? "personal" : $"project ({Markup.Escape(project)})";

    private static string Authority(Uri? registry) => registry?.GetLeftPart(UriPartial.Authority) ?? string.Empty;
}
