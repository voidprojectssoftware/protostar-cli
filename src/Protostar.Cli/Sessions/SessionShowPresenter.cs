using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Spectre.Console;

namespace Protostar.Cli.Sessions;

/// <summary>The console face of <see cref="ISessionReader"/>: a session as a readable conversation, or as JSON Lines.</summary>
/// <remarks>
/// Each entry is written as it is read, so output starts before the download ends and memory stays flat. Prompts and
/// replies are shown in full; a tool call is one line (its tool and what it acted on), and so is a subagent, through
/// the call that started it; a path it acted on is cut from the start, so the file's name stays. With <c>--full</c>, each
/// call's input and result follow it (an edit, multi-edit or write as the lines it took out and put in), and each subagent's own
/// conversation is nested, marked with a bar, right after the call that ran it.
/// </remarks>
internal static class SessionShowPresenter
{
    // A collapsed tool call fits on one line of an 80-column terminal, with its indent.
    private const int SummaryWidth = 72;

    // A longer skill name is cut, so one long plugin name does not push every other row's columns off the line.
    private const int MaxSkillName = 40;

    /// <summary>Renders a lookup that found nothing to show and returns its exit code; <c>null</c> when a session was found.</summary>
    public static int? RenderOpen(SessionOpenResult result, string id, IHarnessCatalog catalog, bool json)
    {
        switch (result.Outcome)
        {
            case SessionOpenOutcome.Found:
                return null;
            case SessionOpenOutcome.NotFound:
                var notFound = $"No session matches '{id}'. Run `protostar sessions list` to see your sessions and their ids.";
                if (json)
                    return SessionsJson.Error(SessionsJson.NotFound, notFound);
                AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(notFound)}[/]");
                return 1;
            case SessionOpenOutcome.Ambiguous:
                var ambiguous = $"'{id}' matches {SessionsPresenter.Count(result.Candidates.Count, "session")}" +
                    (result.Candidates.Count >= SessionReader.MaxCandidates ? " or more" : "") + ". Give more of the id.";
                if (json)
                    return SessionsJson.Error(SessionsJson.AmbiguousId, ambiguous, extra: new JsonObject { ["candidates"] = new JsonArray([.. result.Candidates.Select(SessionsJson.Candidate)]) });
                AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(ambiguous)}[/]");
                foreach (var c in result.Candidates)
                    AnsiConsole.MarkupLine($"  {Markup.Escape(c.Key)}  [{Theme.Muted}]{Markup.Escape(When(c.LastActivityAt))}[/]  {Markup.Escape(Truncate(c.Title ?? "(untitled)", 48))}");
                return 1;
            default:
                var message = SessionsPresenter.FailureMessage(result.Failure, result.Detail, result.Registry, catalog)!;
                if (json)
                    return SessionsJson.Error(SessionsJson.Code(result.Failure)!, message);
                AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(message)}[/]");
                return 1;
        }
    }

    /// <summary>Writes the session's entries as they are read and returns the exit code: 0, or 1 when the download failed part way.</summary>
    /// <param name="skills">The skills the session used, from <see cref="ISessionSkills"/>, started alongside the download; shown when it gives a list.</param>
    /// <param name="agents">The custom agents the session used, from <see cref="ISessionAgents"/>, started the same way; shown when it gives a list.</param>
    /// <param name="paths">Where the session's project is on the machine it ran on and on this one, from <see cref="ISessionPaths"/>; its paths are then shown relative to the project.</param>
    public static Task<int> RenderAsync(
        OpenedSession session, IAsyncEnumerable<ShownEntry> entries, bool full, bool json, Task<IReadOnlyList<UsedSkill>?>? skills,
        Task<IReadOnlyList<SessionAgent>?>? agents, Task<SessionPaths?>? paths = null) =>
        RenderAsync(session, entries, full, json, json ? null : ConversationWriter.ForConsole(), skills, agents, paths);

    /// <summary>Writes the session's entries through <paramref name="writer"/>, or as JSON Lines when it is <c>null</c>.</summary>
    internal static async Task<int> RenderAsync(
        OpenedSession session, IAsyncEnumerable<ShownEntry> entries, bool full, bool json, ConversationWriter? writer, Task<IReadOnlyList<UsedSkill>?>? skills = null,
        Task<IReadOnlyList<SessionAgent>?>? agents = null, Task<SessionPaths?>? paths = null)
    {
        var harness = session.Detail.Transcript.Harness;
        var view = writer is null ? null : new ConversationView(writer);
        view?.Header(session.Detail.Transcript);
        var headed = false;
        var reading = entries.GetAsyncEnumerator();
        try
        {
            while (true)
            {
                // What is written so far goes out whenever the next entry is not ready yet, so a slow download still
                // shows as it arrives, while a fast one is written in large pieces.
                var next = reading.MoveNextAsync();
                if (!next.IsCompleted)
                    writer?.Flush();
                bool more;
                IReadOnlyList<UsedSkill>? used = null;
                IReadOnlyList<SessionAgent>? delegated = null;
                SessionPaths? mapped = null;
                using (next.IsCompleted && headed ? null : Waiting.Start($"Reading the session from {RegistryEndpoint.CredentialKey(session.Registry)}"))
                {
                    more = await next;
                    // The skills and agents are awaited once the download has answered, so their requests run alongside
                    // it rather than before it, and they are written before the first message.
                    if (!headed)
                    {
                        used = skills is null ? null : await skills;
                        delegated = agents is null ? null : await agents;
                        mapped = paths is null || view is null ? null : await paths;
                    }
                }

                if (!headed)
                {
                    headed = true;
                    if (view is null)
                        SessionsJson.WriteObject(SessionsJson.SessionRecord(session.Detail.Transcript, used, delegated));
                    else
                    {
                        if (mapped is not null)
                            view.Paths(mapped);
                        if (used is not null)
                            view.Skills(used);
                        if (delegated is not null)
                            view.Agents(delegated);
                    }
                }

                if (!more)
                    break;
                if (view is null)
                    SessionsJson.WriteObject(SessionsJson.ShowRecord(reading.Current, harness, full));
                else
                    view.Write(reading.Current, full);
            }
        }
        catch (SessionReadException ex)
        {
            if (json)
                return SessionsJson.ErrorLine(SessionsJson.RegistryUnreachable, ex.Message);
            writer!.Flush();
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{Markup.Escape(ex.Message)}[/] [{Theme.Muted}]What came before it is shown above.[/]");
            return 1;
        }
        finally
        {
            writer?.Flush();
            await reading.DisposeAsync();
        }

        view?.End(full);
        writer?.Flush();
        return 0;
    }

    // Writes entries as a conversation; remembers who spoke last so a run of replies and tool calls gets one heading.
    // Each line is written as spans rather than markup, which keeps a transcript of millions of lines fast (see
    // ConversationWriter); the output is what the equivalent Spectre markup renders.
    private sealed class ConversationView
    {
        private static readonly Span Bar = new("│", Theme.Muted);
        private static readonly Span Space = new(" ");

        private readonly ConversationWriter _out;
        private string? _speaker;
        private int _calls;
        private SessionPaths? _paths;

        public ConversationView(ConversationWriter writer) => _out = writer;

        /// <summary>Ends the conversation: without <c>--full</c>, says how to see the tool calls it showed as one line each.</summary>
        public void End(bool full)
        {
            if (!full && _calls > 0)
            {
                _out.Line();
                _out.Line(new Span("Each tool call is one line. Add --full to see its input and result, an edit as the lines it changed.", Theme.Muted));
            }
        }

        // An edit, a multi-edit or a write, in full, as the file it changed and the lines it took out and put in, instead of
        // the JSON of its input. False for any other call, or one whose input is not shaped as the harness writes it.
        private bool Edits(bool nested, ToolCallEntry call)
        {
            var input = call.Input;
            if (input.ValueKind != JsonValueKind.Object || Text(input, "file_path") is not { } path)
                return false;

            List<(string? Old, string New, bool All)> edits = [];
            if (call.Name is "Edit" && Text(input, "old_string") is { } old && Text(input, "new_string") is { } added)
                edits.Add((old, added, input.TryGetProperty("replace_all", out var all) && all.ValueKind == JsonValueKind.True));
            else if (call.Name is "MultiEdit" && input.TryGetProperty("edits", out var many) && many.ValueKind == JsonValueKind.Array)
            {
                foreach (var edit in many.EnumerateArray())
                {
                    if (Text(edit, "old_string") is not { } o || Text(edit, "new_string") is not { } n)
                        return false;
                    edits.Add((o, n, edit.TryGetProperty("replace_all", out var a) && a.ValueKind == JsonValueKind.True));
                }
            }
            else if (call.Name is "Write" && Text(input, "content") is { } content)
                edits.Add((null, content, false));
            else
                return false;

            Line(nested, new Span("      "), new Span(Relative(path), Theme.Muted));
            for (var i = 0; i < edits.Count; i++)
            {
                var (removed, put, every) = edits[i];
                if (i > 0)
                    Line(nested, new Span("      "), new Span("@@", Theme.Muted));
                if (every)
                    Line(nested, new Span("      "), new Span("(every occurrence)", Theme.Muted));
                if (removed is not null)
                    Marked(nested, "- ", removed, Theme.Fail);
                Marked(nested, "+ ", put, Theme.Ok);
            }

            return true;
        }

        private void Marked(bool nested, string mark, string text, string style)
        {
            if (text.Length == 0)
                return;
            foreach (var line in text.TrimEnd('\n').Split('\n'))
                Hang(nested, "      ", new Span(mark + line.TrimEnd('\r'), style));
        }

        private static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        // Whether the call's one-line summary is the file or folder it acted on, which is cut from the start, not the end.
        private static bool IsPath(ToolCallEntry call) =>
            call.Summary.Length > 0 && (Text(call.Input, "file_path") ?? Text(call.Input, "notebook_path") ?? Text(call.Input, "path")) == call.Summary;

        public void Header(RemoteTranscript t)
        {
            _out.Line(new Span(t.Title ?? "(untitled)", "bold"));
            var facts = new[]
            {
                t.Project, Machine(t), t.Harness,
                t.StartedAt is { } started ? $"{When(started)} to {When(t.LastActivityAt)}" : null,
                t.Kind == "subagent" ? $"subagent of {t.ParentKey}" : null,
            };
            _out.Line(new Span(string.Join(" · ", facts.OfType<string>()), Theme.Muted));
            // One id: the key, which list, search and every next command give (council wave 4 read two ids as two sessions).
            // The registry's id is in --json, and `sessions show` takes either.
            _out.Line(new Span(t.Key + Size(t), Theme.Muted));
        }

        // The transcript's size and what the registry's store keeps of it, from a registry that says (transcript-stored-bytes);
        // nothing from one that does not, so its header reads as before.
        private static string Size(RemoteTranscript t) =>
            t.StoredBytes is { } stored ? $" · {SessionsPresenter.Bytes(t.Length)}, stored as {SessionsPresenter.Bytes(stored)}" : "";

        // Says where the project the session ran in is, so its paths, shown from here on relative to the project, can be
        // found on this machine. Display only: the paths stored, searched and given by --json are the session's own.
        public void Paths(SessionPaths paths)
        {
            _paths = paths;
            _out.Line(new Span($"Paths are relative to {paths.Project}, which this session ran in at {paths.Root}.", Theme.Muted));
            _out.Line(paths.Here is { } here
                ? new Span($"On this machine {paths.Project} is at {CliTable.FromHome(here)}.", Theme.Muted)
                : new Span($"No checkout of {paths.Project} was found in this folder or under it.", Theme.Muted));
        }

        private string Relative(string path) => _paths?.Relative(path) ?? path;

        // The machine by its name now, so a rename shows here too (cli#309), with the system it ran when the session was
        // registered (registry ADR 0012).
        private static string? Machine(RemoteTranscript t) => RegistryProvenance.Compact(t.Provenance, t.MachineName) ?? t.MachineName;

        // The skills the session used, aligned in columns, with what each mark means.
        public void Skills(IReadOnlyList<UsedSkill> used)
        {
            if (used.Count == 0)
            {
                _out.Line(new Span("Skills used: none", Theme.Muted));
                return;
            }

            _out.Line(new Span("Skills used", "bold"));
            var nameWidth = Math.Min(MaxSkillName, used.Max(u => Label(u.Skill.Name, u.Skill.CurrentName).Length));
            var usesWidth = used.Max(u => Uses(u.Skill).Length);
            var versionWidth = used.Max(u => Version(u.Skill).Length);
            foreach (var u in used)
            {
                var notes = new List<Span>();
                if (u.Skill.Deleted)
                    notes.Add(new Span("deleted from the registry", Theme.Warn));
                else if (u.FromPlugin)
                    notes.Add(new Span("plugin", Theme.Muted));
                else if (u.Skill.SkillId is null)
                    notes.Add(new Span("not in the registry", Theme.Muted));
                if (u.InstalledHere == false)
                    notes.Add(new Span("not installed here", Theme.Warn));
                else if (u.InstalledHere == true)
                    notes.Add(new Span("installed here", Theme.Ok));

                Span[] line =
                [
                    new("  " + Truncate(Label(u.Skill.Name, u.Skill.CurrentName), MaxSkillName).PadRight(nameWidth) + "  "),
                    new(Uses(u.Skill).PadLeft(usesWidth), Theme.Muted),
                    new("  " + Version(u.Skill).PadRight(versionWidth)),
                ];
                for (var i = 0; i < notes.Count; i++)
                    line = [.. line, new Span(i == 0 ? "  " : ", "), notes[i]];
                _out.Line(line);
            }

            if (used.Any(u => u.Skill.VersionInferred))
                _out.Line(new Span("  ? the version in use then, inferred from when the skill's versions were pushed", Theme.Muted));

            // The registry's skills this machine lacks, with the one command that brings them here.
            var missing = used.Where(u => u is { InstalledHere: false, FromPlugin: false, Skill: { SkillId: not null, Deleted: false } })
                .Select(u => u.Skill.LookupName).Distinct().ToList();
            if (missing.Count > 0)
            {
                var pull = ShellWord.Line($"protostar skills pull {missing}") ?? "protostar skills pull NAME";
                _out.Line(new Span("  "), new Span(pull, Theme.Accent), new Span(missing.Count == 1 ? " installs it here." : $" installs the {missing.Count} here.", Theme.Muted));
            }
        }

        // The user's custom agents the session delegated to, aligned as the skills are. Built-in and plugin agent types
        // never reach here: the registry lists only the user's own agents.
        public void Agents(IReadOnlyList<SessionAgent> used)
        {
            if (used.Count == 0)
            {
                _out.Line(new Span("Agents used: none of yours", Theme.Muted));
                return;
            }

            _out.Line(new Span("Agents used", "bold"));
            var nameWidth = Math.Min(MaxSkillName, used.Max(a => Label(a.Name, a.CurrentName).Length));
            var usesWidth = used.Max(a => Uses(a.Uses).Length);
            var versionWidth = used.Max(a => Version(a.Version, a.VersionInferred).Length);
            foreach (var a in used)
            {
                var note = a.Deleted ? new Span("deleted from the registry", Theme.Warn)
                    : a.ProjectId is null ? new Span("personal", Theme.Muted)
                    : new Span("project", Theme.Muted);
                _out.Line(
                    new Span("  " + Truncate(Label(a.Name, a.CurrentName), MaxSkillName).PadRight(nameWidth) + "  "),
                    new Span(Uses(a.Uses).PadLeft(usesWidth), Theme.Muted),
                    new Span("  " + Version(a.Version, a.VersionInferred).PadRight(versionWidth) + "  "),
                    note);
            }

            if (used.Any(a => a.VersionInferred))
                _out.Line(new Span("  ? the version in use then, inferred from when the agent's versions were pushed", Theme.Muted));
        }

        // The name a skill or agent goes by now, with the one the session used when it was renamed since
        // ("ef-migrator (was migrator)"), so the name shown is one `agents pull` and get_agent find.
        private static string Label(string name, string? currentName) =>
            currentName is { } current && current != name ? $"{current} (was {name})" : name;

        private static string Uses(SessionSkill skill) => Uses(skill.Uses);

        private static string Uses(int uses) => uses == 1 ? "1 use" : $"{uses} uses";

        private static string Version(SessionSkill skill) => Version(skill.Version, skill.VersionInferred);

        private static string Version(int? version, bool inferred) => version is { } v ? $"v{v}{(inferred ? "?" : "")}" : "";

        public void Write(ShownEntry shown, bool full)
        {
            var nested = shown.Depth > 0;
            switch (shown.Entry)
            {
                case PromptEntry prompt:
                    // Inside a subagent the prompt is the task its caller gave it, not something the user typed.
                    Speak(nested, new Span(nested ? "Task" : "You", $"bold {Theme.Accent}"), "you", prompt.At);
                    Lines(nested, "  ", prompt.Text, null);
                    break;
                case ReplyEntry reply:
                    Speak(nested, new Span("Assistant", $"bold {Theme.Ok}"), "assistant", reply.At);
                    Lines(nested, "  ", reply.Text, null);
                    break;
                case ToolCallEntry call:
                    Speak(nested, new Span("Assistant", $"bold {Theme.Ok}"), "assistant", call.At);
                    var what = call.Subagent is { } subagent
                        ? $"subagent{(subagent.AgentType is { } type ? " " + type : "")}: {subagent.Description ?? call.Summary}"
                        : call.Summary;
                    var room = SummaryWidth - call.Name.Length;
                    var summary = call.Subagent is null && IsPath(call) ? ShortenPath(Relative(what), room) : Truncate(what, room);
                    Line(nested, new Span("  "), new Span("▸", Theme.Muted), Space, new Span(call.Name, "bold"), new Span(" " + summary));
                    _calls++;
                    if (full && call.Input.ValueKind != JsonValueKind.Undefined && !Edits(nested, call))
                        Lines(nested, "      ", JsonSerializer.Serialize(call.Input, Indented), Theme.Muted);
                    break;
                case ToolResultEntry result:
                    if (result.IsError)
                        Line(nested, new Span("    "), new Span("◂ ", Theme.Muted), new Span("error", Theme.Fail));
                    else
                        Line(nested, new Span("    "), new Span("◂ result", Theme.Muted));
                    Lines(nested, "      ", result.Text, result.IsError ? Theme.Fail : Theme.Muted);
                    break;
                case SubagentStartEntry start:
                    var kind = start.AgentType is { } t ? $" {t}" : "";
                    var about = start.Description is { } d ? $": {d}" : "";
                    if (start.Linked)
                        _out.Line(new Span("┌", Theme.Muted), Space, new Span($"Subagent{kind}", "bold"), new Span(about + " "), new Span(start.SubagentId, Theme.Muted));
                    else
                        _out.Line(new Span("┌", Theme.Muted), Space, new Span($"Subagent{kind}", "bold"), new Span(about + " "), new Span("(not linked to a call)", Theme.Muted), Space, new Span(start.SubagentId, Theme.Muted));
                    _speaker = null;
                    break;
                case SubagentEndEntry:
                    _out.Line(new Span("└", Theme.Muted));
                    _speaker = null;
                    break;
            }
        }

        private void Speak(bool nested, Span heading, string speaker, DateTimeOffset? at)
        {
            if (_speaker == speaker)
                return;
            _speaker = speaker;
            if (nested)
                _out.Line(Bar);
            else
                _out.Line();
            if (at is { } when)
                Line(nested, heading, Space, new Span(when.ToLocalTime().ToString("HH:mm"), Theme.Muted));
            else
                Line(nested, heading);
        }

        // A line, after the subagent bar when it is nested.
        private void Line(bool nested, params ReadOnlySpan<Span> spans)
        {
            if (!nested)
            {
                _out.Line(spans);
                return;
            }

            Span[] barred = [Bar, Space, .. spans];
            _out.Line(barred);
        }

        private void Lines(bool nested, string indent, string text, string? style)
        {
            foreach (var line in text.TrimEnd().Split('\n'))
                Hang(nested, indent, new Span(line.TrimEnd('\r'), style));
        }

        // A line of text under its heading or call: a line that wraps keeps the indent (and the subagent bar).
        private void Hang(bool nested, string indent, Span content)
        {
            if (nested)
                _out.Indented([Bar, Space, new Span(indent)], [content]);
            else
                _out.Indented([new Span(indent)], [content]);
        }
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string When(DateTimeOffset? at) => at?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "-";

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..(Math.Max(1, max - 3))] + "...";

    /// <summary>A path cut from the start to fit <paramref name="max"/>, at a separator where it can be: <c>.../src/cart/total.ts</c>.</summary>
    /// <remarks>The end of a path names the file; its start is the same home folder on every line (cli#259).</remarks>
    internal static string ShortenPath(string path, int max)
    {
        if (path.Length <= max)
            return path;
        var keep = Math.Max(1, max - 3);
        var tail = path[^keep..];
        var separator = tail.IndexOfAny(['/', '\\']);
        return "..." + (separator > 0 ? tail[separator..] : tail);
    }
}
