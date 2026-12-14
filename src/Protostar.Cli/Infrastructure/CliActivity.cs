using System.Diagnostics;

namespace Protostar.Cli.Infrastructure;

/// <summary>The CLI's one <see cref="ActivitySource"/>, and how a failure is recorded on a span.</summary>
/// <remarks>
/// With no listener, which is the case whenever telemetry is off, <see cref="ActivitySource.StartActivity(string, ActivityKind)"/>
/// returns <c>null</c> and costs nothing. Kept apart from <see cref="CliTelemetry"/> so deciding whether telemetry is on
/// does not create the source.
/// </remarks>
internal static class CliActivity
{
    /// <summary>The source's name, <c>Protostar.Cli</c>, as registry ADR 0011 names a program's source.</summary>
    public const string SourceName = "Protostar.Cli";

    /// <summary>The source every span of the CLI's own comes from.</summary>
    public static readonly ActivitySource Source = new(SourceName, CliInfo.Version);

    /// <summary>The process's root span, <c>protostar {command path}</c>; <c>null</c> when telemetry is off and for <c>mcp</c>.</summary>
    /// <remarks>Set once by the telemetry pipeline when the root starts, before the command runs.</remarks>
    public static Activity? Root { get; internal set; }

    /// <summary>Records on the root span what a hook (<c>protostar capture</c>) did.</summary>
    /// <param name="hookEvent">The harness event, recorded only when it looks like an event name (PascalCase letters), else <c>unknown</c>.</param>
    /// <param name="action">What the hook did, one of <see cref="CliAttributes.CaptureAction"/>'s values.</param>
    /// <param name="skill">The skill it backed up or failed to, or <c>null</c>.</param>
    /// <remarks>ADR 0006, "Hooks and detached pushes": never the payload or the transcript path.</remarks>
    public static void HookHandled(string hookEvent, string action, string? skill)
    {
        if (Root is not { } root)
            return;
        root.SetTag(CliAttributes.HookEvent, IsEventName(hookEvent) ? hookEvent : "unknown");
        root.SetTag(CliAttributes.CaptureAction, action);
        if (skill is not null)
        {
            root.SetTag(CliAttributes.ResourceKind, "skill");
            root.SetTag(CliAttributes.ResourceName, skill);
        }
    }

    /// <summary>Records on the root span that the command did nothing on purpose (a hook's push its throttle skipped).</summary>
    public static void Skipped() => Root?.SetTag(CliAttributes.Outcome, "skipped");

    /// <summary>Marks the root span failed although the process exits 0: a hook, or the push it started, could not back something up.</summary>
    /// <param name="errorType">What went wrong, low in cardinality: a <see cref="Capture.CaptureFailure"/> name such as <c>RegistryUnreachable</c>.</param>
    /// <remarks>
    /// cli#296. A hook and its detached pushes exit 0 whatever happened, so a harness session is never failed over a
    /// backup, which left the root Unset and the failure findable only in <c>capture.log</c>. The root is Error with
    /// <c>error.type</c> and <c>protostar.outcome=failed</c>, which the exit code 0 does not overwrite, and the line written
    /// to <c>capture.log</c> is the warning log record that carries the trace id (<c>CaptureLog</c>).
    /// </remarks>
    public static void BackupFailed(string errorType)
    {
        if (Root is not { } root)
            return;
        root.SetStatus(ActivityStatusCode.Error);
        root.SetTag(CliAttributes.ErrorType, errorType);
        root.SetTag(CliAttributes.Outcome, "failed");
    }

    // Claude Code's events are short PascalCase words; anything else on --hook is not recorded as given.
    private static bool IsEventName(string value) =>
        value.Length is > 0 and <= 40 && char.IsAsciiLetterUpper(value[0]) && value.All(char.IsAsciiLetter);

    /// <summary>Marks <paramref name="activity"/> failed by <paramref name="exception"/> and adds an <c>exception</c> event.</summary>
    /// <remarks>
    /// Registry ADR 0011, "Status and errors": the type and stack trace always, the message only when the exception is
    /// one of ours (a <c>Protostar.*</c> type), because a library's message can quote the input it choked on. The stack
    /// trace is <see cref="Exception.StackTrace"/>, not <see cref="Exception.ToString"/>, which would carry the message.
    /// </remarks>
    public static void RecordFailure(Activity? activity, Exception exception)
    {
        if (activity is null)
            return;

        var type = exception.GetType().FullName ?? exception.GetType().Name;
        var ours = IsOurs(exception);
        activity.SetStatus(ActivityStatusCode.Error, ours ? exception.Message : null);
        activity.SetTag(CliAttributes.ErrorType, type);

        var tags = new ActivityTagsCollection
        {
            { CliAttributes.ExceptionType, type },
            { CliAttributes.ExceptionStacktrace, exception.StackTrace },
        };
        if (ours)
            tags.Add(CliAttributes.ExceptionMessage, exception.Message);
        activity.AddEvent(new ActivityEvent(CliAttributes.ExceptionEvent, tags: tags));
    }

    /// <summary>Whether <paramref name="exception"/> is a type of ours, whose message we wrote.</summary>
    public static bool IsOurs(Exception exception) =>
        exception.GetType().Namespace?.StartsWith("Protostar.", StringComparison.Ordinal) == true;
}
