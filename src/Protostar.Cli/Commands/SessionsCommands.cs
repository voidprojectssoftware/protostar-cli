using System.ComponentModel;
using Protostar.Cli.Capture;
using Protostar.Cli.Clusters;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Install;
using Protostar.Cli.Memory;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>Options shared by the <c>protostar sessions</c> commands.</summary>
internal class SessionsSettings : CommandSettings
{
    [CommandOption("--registry <URL>")]
    [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
    public string? Registry { get; init; }
}

/// <summary>Options for the commands that read transcripts from disk.</summary>
internal class LocalSessionsSettings : SessionsSettings
{
    [CommandOption("-H|--harness <ID>")]
    [Description("Only this harness id.")]
    public string? Harness { get; init; }

    [CommandOption("--harness-home <DIR>")]
    [Description("Override the harness config root (testing or a non-default location).")]
    public string? HarnessHome { get; init; }
}

/// <summary><c>protostar sessions push</c>: backs up every session transcript on this machine.</summary>
/// <remarks>
/// <para>Newest transcripts first, with progress, and resumable: Ctrl+C stops it cleanly and the next push carries on.</para>
/// <para>
/// With the hidden <c>--session</c> option it is the background push a capture hook starts (see
/// <see cref="BackgroundPush"/>): one session, no progress display, and problems go to <c>capture.log</c>. It then
/// backs up the memory of that session's project (<see cref="MemoryPushRequest.SessionPath"/>), which costs a stat per
/// memory file when nothing changed, so agent memory goes up as it is written without a full scan.
/// </para>
/// </remarks>
internal sealed class SessionsPushCommand : AsyncCommand<SessionsPushCommand.Settings>
{
    private readonly ISessionSyncService _sessions;
    private readonly IMemorySyncService _memory;
    private readonly IClusterChoice _clusters;
    private readonly IHarnessCatalog _catalog;

    public SessionsPushCommand(ISessionSyncService sessions, IMemorySyncService memory, IHarnessCatalog catalog, IClusterChoice clusters)
    {
        _clusters = clusters;
        _sessions = sessions;
        _memory = memory;
        _catalog = catalog;
    }

    public sealed class Settings : LocalSessionsSettings
    {
        [CommandOption("--session <PATH>", IsHidden = true)]
        [Description("Push only this session transcript (and its subagents), detached from the terminal. Started by the capture hooks.")]
        public string? Session { get; init; }

        [CommandOption("--throttle <SECONDS>", IsHidden = true)]
        [Description("With --session: skip a transcript whose last push started less than this many seconds ago.")]
        public int? Throttle { get; init; }

        [CommandOption("--session-ended", IsHidden = true)]
        [Description("With --session: the session has ended, so its last chunk tells a registry that can hear it to compact it now. Started by the SessionEnd hook.")]
        public bool SessionEnded { get; init; }

        [CommandOption("--verify")]
        [Description("Ask the registry what it holds of every backed-up transcript, in batches, and back up again what it lost.")]
        public bool Verify { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array, a record per transcript, instead of progress and a table, for agents and scripts.")]
        public bool Json { get; init; }

        // Hooks run on every turn; a verify costs requests even when nothing changed, so it is never part of one. A
        // hook's push writes to capture.log, not standard output, so it has nothing to print as JSON.
        public override ValidationResult Validate() =>
            Verify && Session is not null
                ? ValidationResult.Error("--verify cannot be combined with --session; capture hooks never verify.")
                : Json && Session is not null
                    ? ValidationResult.Error("--json cannot be combined with --session; a hook's push logs to capture.log.")
                    : SessionEnded && Session is null
                        ? ValidationResult.Error("--session-ended needs --session; only the SessionEnd hook's push says a session ended.")
                        : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        if (settings.Session is { } session)
            return await PushFromHookAsync(settings, session, cancellation);

        // Ctrl+C stops between or during chunks, with the ledger and locks left clean, rather than killing the process.
        using var ctrlC = new CtrlCCancellation(cancellation);
        var request = new SessionSyncRequest(settings.Registry, settings.Harness, settings.HarnessHome, null, null, null, settings.Verify);
        // Progress lines would put text that is not JSON on standard output.
        var result = settings.Json
            ? await _sessions.SyncAsync(request, null, ctrlC.Token)
            : await SessionsPresenter.WithProgressAsync(settings.Registry, progress => _sessions.SyncAsync(request, progress, ctrlC.Token));
        CapturePresenter.RecordSettled(result, CaptureRecords.Append);
        return SessionsPresenter.RenderSync(result, _catalog, settings.Json);
    }

    // The background push a capture hook starts: one session and its project's memory, silent, exit 0.
    [HookMode("--session")]
    private async Task<int> PushFromHookAsync(Settings settings, string session, CancellationToken cancellation)
    {
        BackgroundPush.DetachFromTerminal();
        LoadedProgram.LoadAll();
        var throttle = settings.Throttle is { } seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
        var one = new SessionSyncRequest(settings.Registry, settings.Harness, settings.HarnessHome, session, null, throttle, SessionEnded: settings.SessionEnded);
        var pushed = await _sessions.SyncAsync(one, null, cancellation);
        if (pushed.Throttled)
            CliActivity.Skipped();
        var exit = CapturePresenter.RenderBackgroundPush(pushed, TextWriter.Null, CaptureLog.Append, CaptureRecords.AppendFromHook);
        // The session itself went whatever the cluster: history is always backed up.
        var memory = await _memory.PushAsync(
            new MemoryPushRequest(settings.Registry, settings.HarnessHome, session) { Cluster = _clusters.ForHook(settings.Registry) }, cancellation);
        CapturePresenter.RenderBackgroundMemoryPush(memory, TextWriter.Null, CaptureLog.Append, CaptureRecords.AppendFromHook);
        return exit;
    }
}

/// <summary><c>protostar sessions status</c>: what is and is not backed up on this machine. Works offline, except with <c>--verify</c>.</summary>
internal sealed class SessionsStatusCommand : AsyncCommand<SessionsStatusCommand.Settings>
{
    private readonly ISessionSyncService _sessions;
    private readonly IHarnessCatalog _catalog;

    public SessionsStatusCommand(ISessionSyncService sessions, IHarnessCatalog catalog)
    {
        _sessions = sessions;
        _catalog = catalog;
    }

    public sealed class Settings : LocalSessionsSettings
    {
        [CommandOption("-a|--all")]
        [Description("List every transcript, backed up ones too, not only the pending ones.")]
        public bool All { get; init; }

        [CommandOption("--verify")]
        [Description("Also ask the registry what it holds, to confirm the backups are really there (before wiping a machine). Changes nothing.")]
        public bool Verify { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON array, a record per transcript, instead of a table, for agents and scripts.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var result = settings.Verify
            ? await Waiting.ForAsync($"Checking backups with {Waiting.Registry(settings.Registry)}", () => _sessions.VerifyAsync(settings.Registry, settings.Harness, settings.HarnessHome, cancellation))
            : _sessions.Status(settings.Registry, settings.Harness, settings.HarnessHome);
        return SessionsPresenter.RenderStatus(result, _catalog, settings.All, settings.Json);
    }
}

/// <summary><c>protostar sessions list</c>: the sessions backed up from every machine, plus this machine's not backed up yet.</summary>
internal sealed class SessionsListCommand : AsyncCommand<SessionsListCommand.Settings>
{
    private readonly ISessionSyncService _sessions;
    private readonly IHarnessCatalog _catalog;

    public SessionsListCommand(ISessionSyncService sessions, IHarnessCatalog catalog)
    {
        _sessions = sessions;
        _catalog = catalog;
    }

    public sealed class Settings : LocalSessionsSettings
    {
        [CommandOption("-p|--project <ID|NAME>")]
        [Description("Only sessions in this project: its name or id, or text in its name.")]
        public string? Project { get; init; }

        [CommandOption("--machine <ID>")]
        [Description("Only sessions from this machine id.")]
        public Guid? Machine { get; init; }

        [CommandOption("--since <DATE>")]
        [Description("Only sessions active on or after this date or time.")]
        public DateTimeOffset? Since { get; init; }

        [CommandOption("-n|--limit <N>")]
        [Description("How many to show (1 to 200). Defaults to 25.")]
        public int Limit { get; init; } = 25;

        [CommandOption("--json")]
        [Description("Print one JSON array, a record per session, instead of a table, for agents and scripts.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var query = new TranscriptListQuery(settings.Project, settings.Machine, settings.Harness, settings.Since, settings.Limit);
        var result = await Waiting.ForAsync($"Looking for sessions on {Waiting.Registry(settings.Registry)}", () => _sessions.ListAsync(settings.Registry, settings.HarnessHome, query, cancellation));
        return SessionsPresenter.RenderList(result, _catalog, query, settings.Json);
    }
}

/// <summary><c>protostar sessions delete</c>: deletes one backed-up session from the registry for good, after asking.</summary>
internal sealed class SessionsDeleteCommand : AsyncCommand<SessionsDeleteCommand.Settings>
{
    private readonly ISessionDeleteService _delete;
    private readonly IHarnessCatalog _catalog;

    public SessionsDeleteCommand(ISessionDeleteService delete, IHarnessCatalog catalog)
    {
        _delete = delete;
        _catalog = catalog;
    }

    public sealed class Settings : SessionsSettings
    {
        [CommandArgument(0, "<ID>")]
        [Description("The session's id or its key, as `protostar sessions list` shows them, or enough of the key's start to name one session. A whole id that is the registry's id for a session wins over a key that is the same. With --yes, a whole id or key.")]
        public string Id { get; init; } = "";

        [CommandOption("-H|--harness <ID>")]
        [Description("Only look in this harness's sessions.")]
        public string? Harness { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root where this machine's transcript is looked for (testing or a non-default location).")]
        public string? HarnessHome { get; init; }

        [CommandOption("-y|--yes")]
        [Description("Delete without asking. Needed when input is not a terminal, and only accepted with the session's whole id.")]
        public bool Yes { get; init; }

        [CommandOption("--json")]
        [Description("Print the session deleted as JSON, its `sessions list --json` record, for agents and scripts. Needs --yes, as nothing is asked.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Id) ? ValidationResult.Error("Give a session id. Run `protostar sessions list` to see them.")
            : Json && !Yes ? ValidationResult.Error("--json needs --yes: nothing is asked, and a delete cannot be undone.")
            : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var id = settings.Id.Trim();
        var found = await Waiting.ForAsync($"Looking for the session on {Waiting.Registry(settings.Registry)}", () => _delete.FindAsync(settings.Registry, settings.Harness, settings.HarnessHome, id, cancellation));
        if (SessionDeletePresenter.RenderFind(found, id, _catalog, settings.Json) is { } failed)
            return failed;
        // The session's whole id is as whole as its key, which --yes asks for.
        var named = found.Session.Id is { } registryId && Guid.TryParse(id, out var given) && given == registryId ? found.Session.Key : id;
        if (SessionDeletePresenter.Confirm(found, named, settings.Yes, !Terminal.CanAsk, settings.Json) is { } declined)
            return declined;
        return SessionDeletePresenter.RenderDelete(await Waiting.ForAsync($"Deleting the session from {Waiting.Registry(settings.Registry)}", () => _delete.DeleteAsync(found, cancellation)), settings.Json);
    }
}

/// <summary><c>protostar sessions show</c>: reads a backed-up session back as a conversation, from any machine.</summary>
internal sealed class SessionsShowCommand : AsyncCommand<SessionsShowCommand.Settings>
{
    private readonly ISessionReader _reader;
    private readonly ISessionSkills _skills;
    private readonly ISessionAgents _agents;
    private readonly ISessionPaths _paths;
    private readonly IHarnessCatalog _catalog;

    public SessionsShowCommand(ISessionReader reader, ISessionSkills skills, ISessionAgents agents, ISessionPaths paths, IHarnessCatalog catalog)
    {
        _reader = reader;
        _skills = skills;
        _agents = agents;
        _paths = paths;
        _catalog = catalog;
    }

    // Not LocalSessionsSettings: show reads the session from the registry; the harness home is only where it looks
    // for local skills, to mark the skills the session used that are not installed here.
    public sealed class Settings : SessionsSettings
    {
        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root whose skills count as installed here (testing or a non-default location).")]
        public string? HarnessHome { get; init; }

        [CommandArgument(0, "<ID>")]
        [Description("The session's id or its key, as `protostar sessions list` shows them, or enough of the key's start to name one session. A whole id that is the registry's id for a session wins over a key that is the same. A subagent's id or whole key works too.")]
        public string Id { get; init; } = "";

        [CommandOption("-H|--harness <ID>")]
        [Description("Only look in this harness's sessions.")]
        public string? Harness { get; init; }

        [CommandOption("--full")]
        [Description("Also show each tool call in full: its input and result (an edit or write as the lines it took out and put in), and each subagent's conversation where it ran.")]
        public bool Full { get; init; }

        [CommandOption("--json")]
        [Description("Print JSON Lines, one record per line for each message, instead of the conversation, for agents and scripts.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Id) ? ValidationResult.Error("Give a session id. Run `protostar sessions list` to see them.") : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var id = settings.Id.Trim();
        var opened = await Waiting.ForAsync($"Looking for the session on {Waiting.Registry(settings.Registry)}",
            () => _reader.OpenAsync(settings.Registry, settings.Harness, id, cancellation));
        if (SessionShowPresenter.RenderOpen(opened, id, _catalog, settings.Json) is { } exit)
            return exit;

        var session = opened.Session!;
        // Started now and awaited by the presenter once the content download has started too, so the two overlap.
        var skills = _skills.GetAsync(session, settings.HarnessHome, Directory.GetCurrentDirectory(), cancellation);
        var agents = _agents.GetAsync(session, cancellation);
        // Only the conversation shows paths relative to the project; --json keeps the session's own.
        var paths = settings.Json ? null : _paths.GetAsync(session, Directory.GetCurrentDirectory(), cancellation);
        return await SessionShowPresenter.RenderAsync(session, _reader.ReadAsync(session, settings.Full, cancellation), settings.Full, settings.Json, skills, agents, paths);
    }
}
