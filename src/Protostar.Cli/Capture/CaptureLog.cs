using Microsoft.Extensions.Logging;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Capture;

/// <summary>Appends lines to <c>~/.protostar/capture.log</c>, where hook and background problems are kept.</summary>
/// <remarks>
/// Hooks and the pushes they start run out of sight, so anything a person should act on is written here. With
/// telemetry on, each line is also a log record in the trace (ADR 0006, "Logs"), with the home folder replaced by
/// <c>~</c> so the person's user name does not leave the machine.
/// </remarks>
internal static class CaptureLog
{
    /// <summary>Where each line also goes as a log record; <c>null</c> when telemetry is off. Set once by <c>Program</c>.</summary>
    public static ILogger? Logger { get; set; }

    /// <summary>Appends <paramref name="line"/>. Never throws: logging is best effort.</summary>
    public static void Append(string line)
    {
        if (Logger is { } logger)
            CliLog.CaptureEvent(logger, WithoutHome(line, HomeFolder.Find()));

        try
        {
            Directory.CreateDirectory(ProtostarPaths.ConfigDir());
            File.AppendAllText(Path.Combine(ProtostarPaths.ConfigDir(), "capture.log"), line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NoConfigDirException)
        {
            // Logging is best effort; the hook or push must still succeed.
        }
    }

    /// <summary><paramref name="line"/> with every mention of <paramref name="home"/> replaced by <c>~</c>.</summary>
    internal static string WithoutHome(string line, string? home) =>
        string.IsNullOrEmpty(home) || home == "/" ? line : line.Replace(home.TrimEnd('/', '\\'), "~", StringComparison.Ordinal);
}
