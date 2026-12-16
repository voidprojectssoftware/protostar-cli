using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Configurations;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Protostar.Cli.Telemetry;
using Spectre.Console;

namespace Protostar.Cli.Status;

/// <summary>The console face of <see cref="ISyncStatusService"/>: a short report, or one JSON object with <c>--json</c>.</summary>
/// <remarks>
/// Exit codes: 0 when this machine is syncing, 1 when anything in <see cref="SyncStatus.Problems"/> needs attention or
/// the registry setting is unusable. The JSON follows the contract of the <c>sessions</c> commands, written through <see cref="SessionsJson"/>:
/// data only on standard output, camelCase names, absent values left out, enums as camelCase strings, and a failure as
/// <c>{"error":{"code":...,"message":...}}</c> on standard error.
/// </remarks>
internal static class SyncStatusPresenter
{
    /// <summary>Renders <paramref name="status"/> and returns the exit code.</summary>
    public static int Render(SyncStatus status, bool json)
    {
        var problems = status.Problems;
        if (json)
        {
            SessionsJson.WriteObject(ToJson(status));
            return problems.Count == 0 ? 0 : 1;
        }

        var grid = new Grid().AddColumn(new GridColumn().NoWrap().PadRight(2)).AddColumn();
        grid.AddRow($"[{Theme.Muted}]Registry[/]", $"{Markup.Escape(status.Registry.GetLeftPart(UriPartial.Authority))} [{Theme.Muted}](from {Markup.Escape(SignInPresenter.Describe(status.Source))})[/]");
        grid.AddRow($"[{Theme.Muted}]Sign-in[/]", SignIn(status));
        if (status.Cluster is { } cluster)
        {
            grid.AddRow($"[{Theme.Muted}]Cluster[/]", cluster.Problem is not null
                ? $"[{Theme.Fail}]{(cluster.Name is { } gone ? $"{Markup.Escape(gone)}, which was deleted" : "its record cannot be read")}[/]"
                : $"[{Theme.Accent}]{Markup.Escape(cluster.Name!)}[/] [{Theme.Muted}](skills, agents and memory keep to it)[/]");
        }
        grid.AddRow($"[{Theme.Muted}]Hooks[/]", Hooks(status, ValueWidth()));
        foreach (var backup in status.Backups)
            grid.AddRow($"[{Theme.Muted}]{Name(backup.Kind)}[/]", Backup(backup, registryCompared: status.Standing is not null));
        if (status.FailedSessions.Count > 0)
            grid.AddRow($"[{Theme.Muted}]Retrying[/]", $"[{Theme.Warn}]{SessionsPresenter.Count(status.FailedSessions.Count, "session")} whose backup failed[/], " +
                $"oldest {SessionsPresenter.Ago(status.FailedSessions[0].FailedAt)}; the next hook that reaches the registry retries them.");
        grid.AddRow($"[{Theme.Muted}]Pending[/]", status.Token is { ReadOnly: true } && status.PendingBytes > 0
            ? $"{SessionsPresenter.Bytes(status.PendingBytes)} in {SessionsPresenter.Count(status.PendingTranscripts, "transcript")} [{Theme.Muted}](not backed up: the access token is read-only)[/]"
            : status.PendingBytes == 0
            ? "nothing; every transcript is backed up"
            : $"{SessionsPresenter.Bytes(status.PendingBytes)} in {SessionsPresenter.Count(status.PendingTranscripts, "transcript")} [{Theme.Muted}](goes with the next hook, or run `protostar sessions push`)[/]");
        if (status.Telemetry is { } telemetry)
            grid.AddRow($"[{Theme.Muted}]Telemetry[/]", TelemetryPresenter.StatusLine(telemetry));
        AnsiConsole.Write(grid);
        AnsiConsole.WriteLine();
        if (status.Standing is { } standing)
        {
            Standing(status, standing);
            AnsiConsole.WriteLine();
        }

        if (problems.Count == 0)
        {
            AnsiConsole.MarkupLine(Theme.Done + (status.Token is { ReadOnly: true }
                ? $"[{Theme.Ok}]This machine can pull.[/] Its access token is read-only, so nothing is backed up from here."
                : WithoutHooks(status)
                ? $"[{Theme.Ok}]Nothing needs attention.[/] Without capture hooks, this machine backs up when you run `protostar sync`."
                : $"[{Theme.Ok}]This machine is syncing.[/]"));
            return 0;
        }

        AnsiConsole.MarkupLine($"{Theme.Warning}[{Theme.Fail}]Needs attention:[/]");
        foreach (var problem in problems)
            Theme.Line($"  - {Markup.Escape(Advice(problem, status))}");
        return 1;
    }

    /// <summary>Renders an unusable registry setting and returns 1.</summary>
    public static int RenderInvalidRegistry(string message, bool json)
    {
        if (json)
            return SessionsJson.Error(SessionsJson.InvalidRegistry, message);
        AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
        return 1;
    }

    internal static JsonObject ToJson(SyncStatus status)
    {
        var json = Fields(status);
        if (status.Cluster is { } cluster)
            json["cluster"] = Node(new { id = cluster.Id, name = cluster.Name, since = cluster.Since, problem = cluster.Problem });
        if (status.Telemetry is { } telemetry)
            json["telemetry"] = TelemetryPresenter.StatusJson(telemetry);
        if (status.Standing is { } standing)
        {
            json["standing"] = Node(standing.Select(k => new
            {
                kind = k.Kind, inStep = k.InStep, ahead = k.Ahead, behind = k.Behind, decisions = k.Decisions, fix = k.Fix, problem = k.Problem,
            }));
        }

        return json;
    }

    private static JsonObject Fields(SyncStatus status) => new()
    {
        ["ok"] = status.Problems.Count == 0,
        ["registry"] = status.Registry.GetLeftPart(UriPartial.Authority),
        ["registrySource"] = Node(status.Source),
        ["signIn"] = Node(new
        {
            state = status.SignIn,
            login = status.Login,
            problem = status.SignInProblem,
            accessToken = status.IsAccessToken
                ? new
                {
                    name = status.Token?.Name, readOnly = status.Token?.ReadOnly, expiresAt = status.Token?.ExpiresAt, problem = status.TokenProblem,
                    source = status.FromEnvironment ? "environment" : "stored",
                }
                : null,
        }),
        ["hooks"] = Node(status.Hooks.Select(h => new { harness = h.Harness, settingsPath = h.SettingsPath, installed = h.Installed, error = h.Error })),
        ["hooksChosen"] = status.HooksChosen,
        ["backups"] = Node(status.Backups.Select(b => new
        {
            kind = b.Kind,
            failing = b.Failing,
            lastSuccessAt = b.LastSuccessAt,
            lastFailureAt = b.LastFailureAt,
            failuresSinceSuccess = b.FailuresSinceSuccess,
            lastReason = b.LastReason,
            lastError = b.LastError,
            lastNoteAt = b.LastNoteAt,
            lastNote = b.LastNote,
            synced = b.Here?.Items,
            cameDown = b.Here?.CameDown,
            lastPulledAt = b.Here?.LastPulledAt,
            appliedFrom = b.Applied?.Name,
            appliedFromKind = b.Applied?.Kind,
            appliedAt = b.Applied?.AppliedAt,
        })),
        ["failedSessions"] = Node(status.FailedSessions.Select(f => new { id = f.Key, harness = f.Harness, path = f.Path, failedAt = f.FailedAt })),
        ["pending"] = Node(new { bytes = status.PendingBytes, transcripts = status.PendingTranscripts }),
        ["problems"] = Node(status.Problems),
    };

    private static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, TranscriptJson.Options);

    private static string SignIn(SyncStatus status)
    {
        var who = status.Login is { Length: > 0 } login ? $" as [{Theme.Accent}]{Markup.Escape(login)}[/]" : string.Empty;
        if (status.SignIn == SignInState.Unreadable)
            return $"[{Theme.Fail}]not known: the credentials file could not be read[/]";
        if (status.FromEnvironment)
        {
            return status.SignIn switch
            {
                SignInState.SignedIn => $"[{Theme.Ok}]using the {Markup.Escape(AccessTokenPresenter.Describe(status.Token!))}[/]{who}",
                SignInState.NotChecked => $"using the access token in {AuthConstants.TokenEnvVar} [{Theme.Muted}](not checked with the registry: --offline)[/]",
                SignInState.Rejected => $"[{Theme.Fail}]the access token in {AuthConstants.TokenEnvVar} does not work[/]",
                _ => $"[{Theme.Warn}]using the access token in {AuthConstants.TokenEnvVar}, but the registry did not answer within {SyncStatusService.ProbeTimeout.TotalSeconds:0} s[/]",
            };
        }

        if (status.IsAccessToken)
        {
            return status.SignIn switch
            {
                SignInState.SignedIn => $"[{Theme.Ok}]signed in[/]{who} with the {Markup.Escape(AccessTokenPresenter.Describe(status.Token!))}",
                SignInState.NotChecked => $"signed in{who} with an access token [{Theme.Muted}](not checked with the registry: --offline)[/]",
                SignInState.Rejected => $"[{Theme.Fail}]the access token this machine signed in with does not work[/]",
                _ => $"[{Theme.Warn}]signed in{who} with an access token, but the registry did not answer within {SyncStatusService.ProbeTimeout.TotalSeconds:0} s[/]",
            };
        }

        return status.SignIn switch
        {
            SignInState.SignedIn => $"[{Theme.Ok}]signed in[/]{who}",
            SignInState.NotChecked => $"signed in{who} [{Theme.Muted}](not checked with the registry: --offline)[/]",
            SignInState.Rejected => $"[{Theme.Fail}]the registry refused the stored sign-in[/]{who} [{Theme.Muted}](expired or revoked)[/]",
            SignInState.Unreachable => $"[{Theme.Warn}]signed in{who}, but the registry did not answer within {SyncStatusService.ProbeTimeout.TotalSeconds:0} s[/]",
            _ => $"[{Theme.Fail}]not signed in[/]",
        };
    }

    // The labels down the left, and the room the values have beside them: the label column and its padding of 2.
    private static readonly string[] Labels =
        ["Registry", "Sign-in", "Cluster", "Hooks", .. Enum.GetValues<CaptureKind>().Select(Name), "Retrying", "Pending", "Telemetry"];

    private static int ValueWidth() => Math.Max(20, AnsiConsole.Profile.Width - Labels.Max(l => l.Length) - 2);

    // A path is a line of its own, shortened from the start as a table's path column is (CellFit.Path), so a narrow terminal
    // never breaks it mid-word ("/h ome/.claude", cli#326); the text around it still wraps at words.
    private static string Hooks(SyncStatus status, int width)
    {
        if (status.Hooks.Count == 0)
            return $"[{Theme.Fail}]no harness found that takes capture hooks[/]";
        return string.Join("\n", status.Hooks.Select(h =>
            h.Error is not null ? $"{Markup.Escape(h.Harness)}: [{Theme.Fail}]settings unreadable[/] [{Theme.Muted}]({Markup.Escape(h.Error)})[/]"
            : !h.Installed && status.Token is { ReadOnly: true } ? $"{Markup.Escape(h.Harness)}: not installed [{Theme.Muted}](not needed with a read-only access token)[/]"
            : h.Installed ? $"{Markup.Escape(h.Harness)}: [{Theme.Ok}]installed[/] in\n{PathLine(h.SettingsPath, width)}"
            : !status.HooksChosen ? $"{Markup.Escape(h.Harness)}: not installed [{Theme.Muted}](optional: `protostar install-hooks` backs up as you work)[/]"
            : $"{Markup.Escape(h.Harness)}: [{Theme.Fail}]not installed[/] in\n{PathLine(h.SettingsPath, width)}"));
    }

    private static string PathLine(string path, int width) =>
        "  " + CliTable.Shorten($"[{Theme.Muted}]{Markup.Escape(CliTable.FromHome(path))}[/]", CellFit.Path, width - 2);

    // Hooks the user never took on, on a machine that could back up: not a problem, but worth saying where things stand.
    private static bool WithoutHooks(SyncStatus status) => !status.HooksChosen && status.Hooks.Any(h => !h.Installed);

    private static string Name(CaptureKind kind) => kind switch
    {
        CaptureKind.Skills => "Skills",
        CaptureKind.Sessions => "Sessions",
        CaptureKind.Agents => "Agents",
        CaptureKind.Configuration => "Setup",
        _ => "Memory",
    };

    // Here and the registry, one line per kind: how many items are in step, ahead here and behind here, and the one command
    // that levels it (council wave 5). Lines are never wrapped, since each may end in a command to copy.
    private static void Standing(SyncStatus status, IReadOnlyList<KindStanding> standing)
    {
        Theme.Line(Theme.Decorated ? "[bold]Here and the registry[/]" : "Here and the registry");
        // Settings are this machine's own: compared only where Claude Code is, which status found when it looked for hooks.
        var rows = standing.Where(k => k.Kind != StandingKind.Settings || status.Hooks.Count > 0)
            .Select(k => (Label: Label(k.Kind), Counts: Counts(k), k.Fix)).ToList();
        var labelWidth = rows.Max(r => r.Label.Length);
        var countsWidth = rows.Max(r => Markup.Remove(r.Counts).Length);
        foreach (var (label, counts, fix) in rows)
        {
            var padded = counts + new string(' ', countsWidth - Markup.Remove(counts).Length);
            Theme.Line(($"  {label.PadRight(labelWidth)}  {padded}" + (fix is null ? "" : $"  [{Theme.Accent}]{Markup.Escape(fix)}[/]")).TrimEnd());
        }

        if (status.Cluster is { Problem: null })
            AnsiConsole.MarkupLine($"[{Theme.Muted}]These count everything in the registry, not only the cluster's.[/]");
    }

    private static string Label(StandingKind kind) => kind switch
    {
        StandingKind.Skills => "Skills",
        StandingKind.Agents => "Agents",
        StandingKind.Memory => "Memory",
        _ => "Settings",
    };

    private static string Counts(KindStanding k)
    {
        if (k.Problem is { } problem)
            return $"[{Theme.Warn}]not compared:[/] [{Theme.Muted}]{Markup.Escape(problem)}[/]";
        if (k.Kind == StandingKind.Settings)
            return k.Ahead > 0 ? "ahead here" : $"[{Theme.Ok}]in step[/]";
        return Theme.Counts(
                (k.InStep, "in step", Theme.Ok), (k.Ahead, "ahead here", null), (k.Behind, "behind here", null),
                (k.Decisions, k.Decisions == 1 ? "needs a decision" : "need a decision", Theme.Warn))
            ?? $"[{Theme.Muted}]none here or in the registry[/]";
    }

    private static string Backup(BackupStatus backup, bool registryCompared)
    {
        // A note is news, not a problem: it sits under the row whether or not later backups failed.
        var note = backup.LastNoteAt is { } noted ? $"\n[{Theme.Muted}]Note from {When(noted)}:[/] {Markup.Escape(backup.LastNote!)}" : "";
        if (!backup.Failing)
            return Standing(backup, registryCompared) + note;
        var failures = SessionsPresenter.Count(backup.FailuresSinceSuccess, "failure");
        var since = backup.LastSuccessAt is { } last ? $"since the last backup {When(last)}" : "and no backup recorded";
        return $"[{Theme.Fail}]{failures}[/] {since}; newest {When(backup.LastFailureAt!.Value)}: " +
            (backup.LastReason == CaptureFailure.NoCluster ? "the cluster could not be used" : Markup.Escape(backup.LastError ?? backup.LastReason?.ToString() ?? "unknown error")) + note;
    }

    // Where this kind stands with the registry, both ways (cli#326): what is here and came down, from the sync ledger, and
    // what went up from here, from the capture records. Either alone reads as a contradiction right after the other.
    // Once the registry was compared, what is in step is said under "Here and the registry", and only backups are said here.
    private static string Standing(BackupStatus backup, bool registryCompared)
    {
        var parts = new List<string>();
        // Setup only goes up from here, but another machine's settings can come down onto it (cli#329).
        if (backup.Applied is { } applied)
            parts.Add($"{Applied(applied)} {When(applied.AppliedAt)}");
        if (!registryCompared && backup.Here is { Items: > 0 } here)
        {
            parts.Add($"[{Theme.Ok}]{SessionsPresenter.Count(here.Items, Noun(backup.Kind))} in step with the registry[/]");
            if (here.LastPulledAt is { } pulled)
                parts.Add($"{here.CameDown} came down {When(pulled)}");
        }

        if (backup.LastSuccessAt is { } ok)
            parts.Add(parts.Count == 0 ? $"[{Theme.Ok}]backed up from here {When(ok)}[/]" : $"backed up from here {When(ok)}");
        else if (backup.Applied is not null)
            parts.Add("nothing backed up from here yet");
        if (parts.Count > 0)
            return string.Join("; ", parts);
        return backup.Here is null || registryCompared ? "nothing backed up from here yet" : "nothing here yet";
    }

    private static string Applied(ConfigApplied applied) => applied.Kind == "configuration"
        ? $"the configuration [{Theme.Accent}]{Markup.Escape(applied.Name)}[/] applied here"
        : $"[{Theme.Accent}]{Markup.Escape(applied.Name)}[/]'s settings applied here";

    private static string Noun(CaptureKind kind) => kind switch
    {
        CaptureKind.Skills => "skill",
        CaptureKind.Agents => "agent",
        _ => "memory file",
    };

    private static string When(DateTimeOffset at) => $"{SessionsPresenter.Ago(at)} [{Theme.Muted}]({at.ToLocalTime():yyyy-MM-dd HH:mm})[/]";

    private static string Advice(SyncProblem problem, SyncStatus status) => problem switch
    {
        SyncProblem.NotSignedIn => $"Not signed in to {status.Registry.GetLeftPart(UriPartial.Authority)}, so nothing backs up. Run `protostar setup` to sign in and set this machine up.",
        SyncProblem.SessionRejected when status.FromEnvironment => status.TokenProblem ?? $"The access token in {AuthConstants.TokenEnvVar} does not work.",
        SyncProblem.SessionRejected when status.IsAccessToken => status.TokenProblem ?? "The access token this machine signed in with does not work.",
        SyncProblem.SessionRejected => "The registry refused the stored sign-in. Run `protostar auth login`.",
        SyncProblem.RegistryUnreachable => "The registry did not answer. Backups wait until it does; check the URL and your connection, or run `protostar status --offline`.",
        SyncProblem.NoHarness => "No harness was found to install capture hooks into. Pass --harness-home if it lives elsewhere.",
        SyncProblem.HooksMissing => "Capture hooks are missing, so nothing backs up while you work. Run `protostar install-hooks`.",
        SyncProblem.SkillsFailing => $"Skill backups are failing{Hint(status, CaptureKind.Skills)}",
        SyncProblem.SessionsFailing => $"Session backups are failing{Hint(status, CaptureKind.Sessions)}",
        SyncProblem.MemoryFailing => $"Memory backups are failing{Hint(status, CaptureKind.Memory)}",
        SyncProblem.SignInUnreadable => status.SignInProblem!,
        SyncProblem.ClusterUnusable => $"{status.Cluster!.Problem} Until then skills, agents and memory do not sync.",
        SyncProblem.AgentsFailing => $"Agent backups are failing{Hint(status, CaptureKind.Agents)}",
        SyncProblem.ConfigurationFailing => $"Backups of this machine's setup are failing{Hint(status, CaptureKind.Configuration)}",
        _ => "Sessions whose backup failed are waiting to be retried. Run `protostar sessions push` to retry them now.",
    };

    private static string Hint(SyncStatus status, CaptureKind kind) => status.Backups.First(b => b.Kind == kind).LastReason switch
    {
        CaptureFailure.NotSignedIn or CaptureFailure.SessionExpired when status.IsAccessToken => $": {status.Backups.First(b => b.Kind == kind).LastError}",
        CaptureFailure.NotSignedIn or CaptureFailure.SessionExpired => ": not signed in. Run `protostar auth login`.",
        CaptureFailure.RegistryUnreachable => ": the registry could not be reached. They resume on their own once it can.",
        CaptureFailure.NoCluster => $": {status.Backups.First(b => b.Kind == kind).LastError}",
        CaptureFailure.Incompatible => ": the registry does not offer what they need (the newest failure says what). Update the registry; they resume on their own once it does.",
        CaptureFailure.Refused when kind == CaptureKind.Skills => ": the registry refused a skill. Run `protostar skills list` to choose which copy to keep.",
        CaptureFailure.Refused when kind == CaptureKind.Agents => ": the registry refused an agent. Run `protostar agents push` to see which and choose which copy to keep.",
        _ => $". Details are in {Path.Combine(ProtostarPaths.ConfigDir(), "capture.log")}.",
    };
}
