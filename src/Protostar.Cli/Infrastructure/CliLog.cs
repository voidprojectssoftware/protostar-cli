using Microsoft.Extensions.Logging;

namespace Protostar.Cli.Infrastructure;

/// <summary>The CLI's log records, each a source-generated <see cref="LoggerMessageAttribute"/> method.</summary>
/// <remarks>
/// Registry ADR 0009, "Logs": PascalCase named properties that are ids, names, codes or outcomes, and the exception
/// in its own parameter. Records go only to the OTLP endpoint, never to the console, and only when telemetry is on;
/// each carries the trace and span id of the span it was written in.
/// </remarks>
internal static partial class CliLog
{
    /// <summary>The category the CLI's records are written under.</summary>
    public const string Category = "Protostar.Cli";

    /// <summary>A command ended with a non-zero exit code.</summary>
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "protostar {Command} exited with {ExitCode}")]
    public static partial void CommandExited(ILogger logger, string command, int exitCode);

    /// <summary>A command ended with an exception; <paramref name="exception"/> is <c>null</c> when it is not ours, so its message stays home.</summary>
    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "protostar {Command} failed with {ErrorType}")]
    public static partial void CommandThrew(ILogger logger, string command, string errorType, Exception? exception);

    /// <summary>A line written to <c>capture.log</c>, with the home folder replaced by <c>~</c>.</summary>
    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "{CaptureEvent}")]
    public static partial void CaptureEvent(ILogger logger, string captureEvent);
}
