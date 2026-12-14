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
    /// <summary>The source's name, <c>Protostar.Cli</c>, as registry ADR 0009 names a program's source.</summary>
    public const string SourceName = "Protostar.Cli";

    /// <summary>The source every span of the CLI's own comes from.</summary>
    public static readonly ActivitySource Source = new(SourceName, CliInfo.Version);

    /// <summary>Marks <paramref name="activity"/> failed by <paramref name="exception"/> and adds an <c>exception</c> event.</summary>
    /// <remarks>
    /// Registry ADR 0009, "Status and errors": the type and stack trace always, the message only when the exception is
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
