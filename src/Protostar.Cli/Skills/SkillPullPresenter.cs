using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Spectre.Console;

namespace Protostar.Cli.Skills;

/// <summary>
/// The console face of <see cref="ISkillPullService"/>: the registry comparison table and the pull results.
/// </summary>
internal static class SkillPullPresenter
{
    /// <summary>Whether <paramref name="failure"/> means the registry could not be asked, so <c>skills list</c> lists this machine instead.</summary>
    public static bool RegistryNotAsked(SkillPullRunFailure failure) => failure is
        SkillPullRunFailure.NotLoggedIn or SkillPullRunFailure.SessionExpired or SkillPullRunFailure.RegistryUnreachable
        or SkillPullRunFailure.Incompatible or SkillPullRunFailure.ListFailed or SkillPullRunFailure.SyncStateFailed;

    /// <summary>
    /// Renders the skills on this machine alone, for <c>skills list --local</c> or when <paramref name="failure"/> says the
    /// registry could not be asked, and returns the exit code: 0, or 1 when there is a failure.
    /// </summary>
    /// <param name="names">Only these skills, matched ignoring case; empty lists every one.</param>
    /// <param name="backups">How each skill stands against what this machine backed up, by directory; see <see cref="SkillsPresenter.Render"/>.</param>
    public static int RenderLocal(SkillDiscoveryResult here, IReadOnlyList<string> names, SkillRemoteResult? failure, IHarnessCatalog catalog, bool json,
        IReadOnlyDictionary<string, Sync.LocalBackup>? backups = null)
    {
        var skills = here.Skills.Where(s => names.Count == 0 || names.Contains(s.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        var problem = failure is null ? null : FailureMessage(failure.Failure, failure.Detail, failure.Registry, catalog);
        if (json)
        {
            if (here.Failure != SkillQueryFailure.None)
                return Sessions.SessionsJson.Error(Sessions.SessionsJson.UnknownHarness, LocalFailure(here, catalog));
            if (problem is not null)
                return Sessions.SessionsJson.FailedList(SkillJson.Code(failure!.Failure)!, problem, skills.Select(SkillJson.LocalRecord));
            Sessions.SessionsJson.WriteArray(skills.Select(SkillJson.LocalRecord));
            return 0;
        }

        if (here.Failure != SkillQueryFailure.None)
        {
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(LocalFailure(here, catalog))}[/]");
            return 1;
        }

        if (skills.Count > 0)
            SkillsPresenter.Render(here with { Skills = skills }, catalog, backups);

        if (problem is not null)
        {
            AnsiConsole.MarkupLine(
                $"[{Theme.Fail}]{Markup.Escape(problem)}[/] [{Theme.Muted}]" +
                (skills.Count > 0 ? "Showing only the skills on this machine." : "No skills on this machine to show.") + "[/]");
            return 1;
        }

        if (skills.Count == 0)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]{(names.Count == 0 ? "No skills on this machine." : "No skill by that name on this machine.")}[/]");
        return 0;
    }

    private static string LocalFailure(SkillDiscoveryResult here, IHarnessCatalog catalog) => here.Failure == SkillQueryFailure.UnknownHarness
        ? $"Unknown harness '{here.OffendingHarnessId}'. Known: {catalog.KnownIds}"
        : $"Harness '{here.OffendingHarnessId}' does not support skills.";

    /// <summary>Renders a registry comparison, as a table or as <see cref="SkillJson"/> records, and returns the exit code (0 on success, otherwise 1).</summary>
    /// <param name="names">The names the list was filtered to; empty or <c>null</c> for the whole registry, which the closing line then speaks for.</param>
    /// <param name="ids"><c>--ids</c>: put each skill's registry id under its name. <c>--json</c> always has them.</param>
    public static int RenderList(SkillRemoteResult result, IHarnessCatalog catalog, bool json, IReadOnlyList<string>? names = null, bool ids = false)
    {
        if (json)
        {
            if (FailureMessage(result.Failure, result.Detail, result.Registry, catalog) is { } message)
                return Sessions.SessionsJson.Error(SkillJson.Code(result.Failure)!, message);
            Sessions.SessionsJson.WriteArray(result.Skills.Select(SkillJson.CompareRecord));
            return 0;
        }

        if (Failure(result.Failure, result.Detail, result.Registry, catalog) is { } code)
            return code;

        var authority = Authority(result.Registry);
        if (result.Skills.Count == 0)
        {
            AnsiConsole.MarkupLine($"[{Theme.Muted}]No skills in {Markup.Escape(authority)} and none installed here.[/]");
            return 0;
        }

        var showHarness = result.Skills.Select(s => s.Harness.Id).Distinct().Count() > 1;
        var showProject = result.Skills.Any(s => s.Project is not null);
        var table = new CliTable();
        if (showHarness)
            table.Column("Harness", drop: 1);
        // Scope tells two skills of one name apart, so it stays; the description, then the machine, give way first.
        if (showProject)
            table.Column("Scope", CellFit.Path);
        table.Column("Name").Column("Registry").Column("This machine").Column("From", drop: 3).Column("Description", CellFit.Text, drop: 2, max: 60);
        foreach (var skill in result.Skills)
        {
            var cells = new List<CliCell>();
            if (showHarness)
                cells.Add(Markup.Escape(skill.Harness.Id));
            if (showProject)
                cells.Add(Scope(skill.Project));
            cells.Add(Markup.Escape(skill.Name) + (ids && skill.Remote?.Id is { } id ? $"\n[{Theme.Muted}]{id}[/]" : ""));
            cells.Add(skill.Remote is { } remote ? $"v{remote.Version}" : $"[{Theme.Muted}]-[/]");
            var (state, note) = Parts(skill, result.Version);
            cells.Add(note is null ? state : state + table.Note(Markup.Escape(note)));
            cells.Add(Machines.MachineLabels.Cell(skill.Remote?.Provenance, table));
            cells.Add(Markup.Escape(skill.Remote?.Description ?? string.Empty));
            table.AddRow(cells.ToArray());
        }
        table.Write();

        var pullable = result.Skills.Count(s => s.State is SkillSyncState.NotInstalled or SkillSyncState.UpdateAvailable);
        if (result.Version is { } version)
        {
            // A single skill compared with an earlier version: say what `pull --version` would do.
            var name = result.Skills.FirstOrDefault(s => s.Remote is not null)?.Remote?.Name ?? string.Empty;
            AnsiConsole.MarkupLine(pullable > 0
                ? $"Run {Markup.Escape(ShellWord.Inline($"protostar skills pull {name} --version {version}"))} to install v{version}."
                : $"Nothing here would be replaced by v{version} without --force.");
            foreach (var both in result.Skills.Where(s => s.State == SkillSyncState.ChangedBoth))
                SkillPushPresenter.ResolutionHelp(both.Name, registryVersion: null);
            return 0;
        }

        var conflicts = result.Skills.Count(s => s.State == SkillSyncState.Conflict);
        var changedBoth = result.Skills.Count(s => s.State == SkillSyncState.ChangedBoth);
        var elsewhere = result.Skills.Count(s => s.State == SkillSyncState.OtherProject);
        AnsiConsole.MarkupLine(pullable > 0
            ? $"{pullable} can be pulled from [{Theme.Muted}]{Markup.Escape(authority)}[/]. Run `protostar skills pull` to get them."
            : conflicts > 0 || changedBoth > 0
                ? $"Nothing else can be pulled from [{Theme.Muted}]{Markup.Escape(authority)}[/]."
                : AllHere(names, authority, result.Skills.All(s => s.State == SkillSyncState.UpToDate)));
        if (conflicts > 0)
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{conflicts} cannot be pulled until the conflict is resolved[/] [{Theme.Muted}](--force does not override a conflict)[/].");
        if (elsewhere > 0)
            AnsiConsole.MarkupLine(elsewhere == 1
                ? $"[{Theme.Muted}]1 belongs to another project and is only pulled from a checkout of that project.[/]"
                : $"[{Theme.Muted}]{elsewhere} belong to other projects and are only pulled from a checkout of their project.[/]");
        foreach (var both in result.Skills.Where(s => s.State == SkillSyncState.ChangedBoth))
            SkillPushPresenter.ResolutionHelp(both.Name, both.Remote?.Version);
        return 0;
    }

    /// <summary>Render a pull run and return the exit code (0 when no skill failed, otherwise 1).</summary>
    public static int RenderPull(SkillPullRunResult result, IHarnessCatalog catalog)
    {
        if (Failure(result.Failure, result.Detail, result.Registry, catalog) is { } code)
            return code;

        var authority = Authority(result.Registry);
        if (result.Entries.Count == 0)
        {
            AnsiConsole.MarkupLine($"[{Theme.Muted}]No skills in {Markup.Escape(authority)}. Nothing to pull.[/]");
            return 0;
        }

        var showHarness = result.Entries.Select(e => e.Harness.Id).Distinct().Count() > 1;
        var showProject = result.Entries.Any(e => e.Project is not null);
        var table = new CliTable();
        if (showHarness)
            table.Column("Harness", drop: 1);
        if (showProject)
            table.Column("Scope", CellFit.Path, drop: 3);
        table.Column("Name").Column("Result").Column("Path", CellFit.Path, drop: 2, min: 16);
        foreach (var entry in result.Entries)
        {
            var cells = new List<CliCell>();
            if (showHarness)
                cells.Add(Markup.Escape(entry.Harness.Id));
            if (showProject)
                cells.Add(Scope(entry.Project));
            cells.Add(Markup.Escape(entry.Name));
            cells.Add(entry.Message is { } message ? Outcome(entry) + table.Note(Markup.Escape(message)) : Outcome(entry));
            cells.Add($"[{Theme.Muted}]{Markup.Escape(CliTable.FromHome(entry.Path))}[/]");
            table.AddRow(cells.ToArray());
        }
        table.Write();

        int Of(SkillPullStatus status) => result.Entries.Count(e => e.Status == status && !e.Dismissed);
        var came = Of(SkillPullStatus.Installed) + Of(SkillPullStatus.Updated) + Of(SkillPullStatus.FollowedRename);
        var quiet = Of(SkillPullStatus.UpToDate) + Of(SkillPullStatus.OtherProject) + result.Entries.Count(e => e.Dismissed);
        if (came > 0 && came + quiet == result.Entries.Count && result.Warning is null)
        {
            // Everything that moved, moved: the milestone replaces the counts line.
            var already = Theme.Counts(
                (Of(SkillPullStatus.UpToDate), "already here", null),
                (Of(SkillPullStatus.OtherProject), "left for other projects' checkouts", null),
                (result.Entries.Count(e => e.Dismissed), "dismissed", null));
            Array.ForEach(Theme.Milestone(
                $"{(came == 1 ? "1 skill" : $"{came} skills")} came down from [{Theme.Muted}]{Markup.Escape(authority)}[/]{(already is null ? "" : $"; {already}")}.",
                $"New Claude Code sessions here pick {(came == 1 ? "it" : "them")} up."), Theme.Line);
            return 0;
        }

        AnsiConsole.MarkupLine($"From [{Theme.Muted}]{Markup.Escape(authority)}[/]: " + Theme.Counts(
            (Of(SkillPullStatus.Installed), "installed", null),
            (Of(SkillPullStatus.Updated), "updated", null),
            (Of(SkillPullStatus.UpToDate), "already up to date", null),
            (Of(SkillPullStatus.LocalChanges), "kept because of local changes", Theme.Warn),
            (Of(SkillPullStatus.ChangedBoth), "kept because they changed here and in the registry", Theme.Warn),
            (Of(SkillPullStatus.Conflict), "skipped as conflicts", Theme.Fail),
            (Of(SkillPullStatus.Failed), "failed", Theme.Fail),
            (Of(SkillPullStatus.OtherProject), "left for other projects' checkouts", Theme.Muted),
            (Of(SkillPullStatus.FollowedRename), "renamed here to follow the registry", null),
            (Of(SkillPullStatus.RemovedInRegistry), "kept although deleted or renamed in the registry", Theme.Warn),
            (Of(SkillPullStatus.OffDefaultBranch), "not written on this branch", Theme.Warn),
            (Of(SkillPullStatus.Unknown), "left as they are: the registry gave no answer about them", Theme.Fail),
            (result.Entries.Count(e => e.Dismissed), "dismissed (kept here unsynced)", Theme.Muted)) + ".");
        if (result.Warning is { } warning)
            AnsiConsole.MarkupLine($"[{Theme.Warn}]{Markup.Escape(warning)}[/]");
        if (Of(SkillPullStatus.LocalChanges) > 0)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]Back up local changes with `protostar skills push`, or overwrite them with `protostar skills pull --force`.[/]");
        foreach (var entry in result.Entries.Where(e => e.Status == SkillPullStatus.ChangedBoth))
            SkillPushPresenter.ResolutionHelp(entry.Name, result.Version is null ? entry.Version : null);

        return result.Succeeded ? 0 : 1;
    }

    /// <summary>Renders a <c>skills dismiss</c> run: one line per copy now kept here unsynced, and returns the exit code.</summary>
    public static int RenderDismiss(SkillPullRunResult result, IHarnessCatalog catalog)
    {
        if (Failure(result.Failure, result.Detail, result.Registry, catalog) is { } code)
            return code;

        foreach (var entry in result.Entries)
            AnsiConsole.MarkupLine($"Dismissed [bold]{Markup.Escape(entry.Name)}[/] at [{Theme.Muted}]{Markup.Escape(entry.Path)}[/]: {Markup.Escape(entry.Message ?? string.Empty)}");
        return 0;
    }

    // The states whose text does not already carry the note get it after, when there is one (cli#95's notes on whose a copy is).
    internal static string Describe(SkillComparison skill, int? version = null)
    {
        var (state, note) = Parts(skill, version);
        var labelled = skill.State is SkillSyncState.Conflict or SkillSyncState.OtherProject or SkillSyncState.RemovedInRegistry or SkillSyncState.Unknown;
        return labelled ? $"{state}: {Markup.Escape(note ?? string.Empty)}"
            : note is null ? state
            : $"{state} {Markup.Escape(note)}";
    }

    // The state as markup, and the note that explains it, which a table prints under itself.
    private static (string State, string? Note) Parts(SkillComparison skill, int? version) => skill.State switch
    {
        SkillSyncState.Conflict => ($"[{Theme.Fail}]conflict[/]", skill.Note),
        SkillSyncState.OtherProject => ($"[{Theme.Muted}]other project[/]", skill.Note),
        SkillSyncState.RemovedInRegistry when skill.Remote is not null => ($"[{Theme.Warn}]a new skill took this name[/]", skill.Note),
        SkillSyncState.RemovedInRegistry => ($"[{Theme.Warn}]gone from the registry[/]", skill.Note),
        SkillSyncState.Unknown => ($"[{Theme.Fail}]unknown[/]", skill.Note),
        SkillSyncState.UpToDate or SkillSyncState.UpdateAvailable or SkillSyncState.LocalOnly => (State(skill, version), skill.Note),
        _ => (State(skill, version), null),
    };

    private static string State(SkillComparison skill, int? version) => skill.State switch
    {
        SkillSyncState.UpToDate when version is { } pinned => $"[{Theme.Ok}]matches v{pinned}[/]",
        SkillSyncState.UpToDate => $"[{Theme.Ok}]up to date[/]",
        SkillSyncState.NotInstalled => $"[{Theme.Accent}]not installed[/]",
        SkillSyncState.UpdateAvailable when version is { } pinned => skill.LocalVersion is { } have
            ? $"[{Theme.Warn}]can be replaced with v{pinned} (have v{have}, unedited)[/]"
            : $"[{Theme.Warn}]can be replaced with v{pinned} (unedited)[/]",
        SkillSyncState.UpdateAvailable => skill.LocalVersion is { } v ? $"[{Theme.Warn}]update available (have v{v})[/]" : $"[{Theme.Warn}]update available[/]",
        SkillSyncState.LocalChanges => $"[{Theme.Fail}]local changes[/]",
        SkillSyncState.ChangedBoth => skill.LocalVersion is { } based and > 0
            ? $"[{Theme.Fail}]changed here and in the registry[/] (this copy is based on v{based})"
            : $"[{Theme.Fail}]changed here and in the registry[/]",
        _ => $"[{Theme.Muted}]only here (not backed up)[/]",
    };

    // As agents say it: "personal", or "project (name)".
    private static string Scope(string? project) => project is null ? "personal" : $"project ({Markup.Escape(project)})";

    internal static string Describe(SkillPullEntry entry) =>
        entry.Status is SkillPullStatus.Conflict or SkillPullStatus.OtherProject or SkillPullStatus.FollowedRename or SkillPullStatus.RemovedInRegistry or SkillPullStatus.OffDefaultBranch
            or SkillPullStatus.Unknown
            ? $"{Outcome(entry)}: {Markup.Escape(entry.Message ?? string.Empty)}"
        : entry.Message is { } message ? $"{Outcome(entry)} {Markup.Escape(message)}"
        : Outcome(entry);

    // What a pull did, as markup, without the message that explains it, which a table prints under itself.
    private static string Outcome(SkillPullEntry entry) => entry.Status switch
    {
        SkillPullStatus.Installed => $"[{Theme.Ok}]installed v{entry.Version}[/]",
        SkillPullStatus.ChangedBoth => $"[{Theme.Warn}]kept: changed here and in the registry[/]",
        SkillPullStatus.Updated => $"[{Theme.Ok}]updated to v{entry.Version}[/]",
        SkillPullStatus.UpToDate => $"[{Theme.Muted}]up to date (v{entry.Version})[/]",
        SkillPullStatus.LocalChanges => $"[{Theme.Warn}]kept: has local changes[/]",
        SkillPullStatus.Conflict => $"[{Theme.Fail}]conflict[/]",
        SkillPullStatus.OtherProject => $"[{Theme.Muted}]not here[/]",
        SkillPullStatus.FollowedRename => $"[{Theme.Ok}]followed the rename[/]",
        SkillPullStatus.RemovedInRegistry when entry.Dismissed => $"[{Theme.Muted}]kept, removed from the registry[/]",
        SkillPullStatus.RemovedInRegistry => $"[{Theme.Warn}]kept, removed from the registry[/]",
        SkillPullStatus.OffDefaultBranch => $"[{Theme.Warn}]not synced here[/]",
        SkillPullStatus.Unknown => $"[{Theme.Fail}]unknown, left as it is[/]",
        _ => $"[{Theme.Fail}]failed[/]",
    };

    private static string Authority(Uri? registry) => registry?.GetLeftPart(UriPartial.Authority) ?? string.Empty;

    /// <summary>Prints why a run stopped early and returns its exit code, or returns <c>null</c> when it went ahead.</summary>
    /// <remarks>Also used by <see cref="SkillChangePresenter"/>, whose lookup stops for the same reasons.</remarks>
    internal static int? Failure(SkillPullRunFailure failure, string? detail, Uri? registry, IHarnessCatalog catalog)
    {
        var message = FailureMessage(failure, detail, registry, catalog);
        if (message is null)
            return null;

        AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
        return 1;
    }

    /// <summary>Why a run stopped early, as plain text; <c>null</c> when it went ahead. Also used by <c>setup</c>.</summary>
    /// <summary>The closing line of a list with nothing to pull: about the names asked for when the list was filtered, never the whole registry.</summary>
    /// <remarks>A filtered list says nothing about the rest of the registry, so "everything" would claim what was not checked (cli#258).</remarks>
    /// <param name="names">The names asked for; empty or <c>null</c> for the whole registry.</param>
    /// <param name="authority">The registry.</param>
    /// <param name="allMatch">Every row listed is up to date; otherwise some are only here or edited here, and the line says only that nothing can be pulled.</param>
    internal static string AllHere(IReadOnlyList<string>? names, string authority, bool allMatch) => names switch
    {
        null or [] => $"Everything in [{Theme.Muted}]{Markup.Escape(authority)}[/] is on this machine.",
        _ when !allMatch => $"Nothing to pull for {Named(names)}.",
        [var one] => $"[bold]{Markup.Escape(one)}[/] is on this machine and matches the registry.",
        _ => $"{Named(names)} are on this machine and match the registry.",
    };

    private static string Named(IReadOnlyList<string> names) =>
        names.Count <= 3 ? string.Join(", ", names.Select(n => $"[bold]{Markup.Escape(n)}[/]")) : $"the {names.Count} named";

    /// <summary>Why a push or pull of <paramref name="kind"/> stopped when the registry did not say how this machine's copies stand.</summary>
    /// <param name="kind"><c>skills</c> or <c>agents</c>.</param>
    /// <param name="authority">The registry, as scheme, host and port.</param>
    /// <param name="detail">What the sync-state request answered.</param>
    /// <remarks>The registry alone decides sync state (registry ADR 0007), so without its answer nothing is changed here.</remarks>
    internal static string SyncStateFailure(string kind, string authority, string? detail) =>
        $"Could not ask {authority} how the {kind} on this machine stand against it" + (string.IsNullOrWhiteSpace(detail) ? "" : $" ({detail.TrimEnd('.')})") +
        ". Nothing was changed here or uploaded; run the command again once the registry answers.";

    internal static string? FailureMessage(SkillPullRunFailure failure, string? detail, Uri? registry, IHarnessCatalog catalog)
    {
        var authority = Authority(registry);
        return failure switch
        {
            SkillPullRunFailure.None => null,
            SkillPullRunFailure.InvalidRegistry => detail,
            SkillPullRunFailure.UnknownHarness => $"Unknown harness '{detail}'. Known: {catalog.KnownIds}",
            SkillPullRunFailure.Unsupported => $"Harness '{detail}' does not support skills.",
            SkillPullRunFailure.NoHarness => "No harness that supports skills was found on this machine.",
            SkillPullRunFailure.NotLoggedIn => SignInPresenter.NotSignedIn(authority),
            SkillPullRunFailure.SessionExpired => detail ?? $"Your session for {authority} has expired. Run `protostar auth login` again.",
            SkillPullRunFailure.RegistryUnreachable => $"Could not reach the registry at {authority}.",
            SkillPullRunFailure.Incompatible => detail,
            SkillPullRunFailure.ListFailed => $"Could not list skills in {authority}: {detail}",
            SkillPullRunFailure.SyncStateFailed => SyncStateFailure("skills", authority, detail),
            SkillPullRunFailure.SkillNotFound => $"There is no skill named '{detail}' in {authority}. Run `protostar skills list` to see what is there.",
            SkillPullRunFailure.InvalidVersion => detail,
            SkillPullRunFailure.VersionNotFound => $"Could not fetch that version from {authority}: {detail}",
            SkillPullRunFailure.ReadOnlyToken => Auth.AccessTokenPresenter.ReadOnlyChange,
            SkillPullRunFailure.NothingToDismiss =>
                $"Nothing to dismiss: no copy of '{detail}' here is a copy of a skill deleted or renamed in {authority}. Run `protostar skills list` to see what is there.",
            _ => detail,
        };
    }
}
