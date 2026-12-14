namespace Protostar.Cli.Infrastructure;

/// <summary>The names of every attribute the CLI puts on a span or a span event.</summary>
/// <remarks>
/// The conventions are registry ADR 0011's, adopted by CLI ADR 0006. A key that is not declared here is refused by
/// <c>TelemetryArchitectureTests</c>. Each value is a name, id, count, code or outcome, never content, a token, a
/// command-line argument or an absolute local path, and each constant says why its value is safe.
/// </remarks>
internal static class CliAttributes
{
    /// <summary><c>protostar</c>, always: the program's name, from the CLI semantic conventions.</summary>
    public const string ProcessExecutableName = "process.executable.name";

    /// <summary>The process id, a number that names nobody.</summary>
    public const string ProcessPid = "process.pid";

    /// <summary>The exit code the command returned.</summary>
    public const string ProcessExitCode = "process.exit.code";

    /// <summary>The exit code as a string when it is not 0, or an exception's full type name: a low-cardinality code.</summary>
    public const string ErrorType = "error.type";

    /// <summary>The command path as registered, such as <c>skills push</c>: never an argument or an option's value.</summary>
    public const string Command = "protostar.command";

    /// <summary>
    /// The command's low-cardinality result: <c>ok</c> or <c>failed</c>, or <c>skipped</c> for a hook's push that its
    /// throttle skipped. On a service span, registry ADR 0011's set: <c>created</c>, <c>unchanged</c>, <c>refused</c>,
    /// <c>skipped</c> or <c>failed</c>.
    /// </summary>
    public const string Outcome = "protostar.outcome";

    /// <summary>The harness event a hook ran for (<c>PostToolUse</c>, <c>Stop</c>, <c>SessionEnd</c>): a PascalCase event name, never the payload.</summary>
    public const string HookEvent = "protostar.hook.event";

    /// <summary>
    /// What a hook did, from a fixed set: <c>skill-backed-up</c>, <c>session-handed-off</c>, <c>changes-handed-off</c>,
    /// <c>ignored</c> or <c>failed</c>.
    /// </summary>
    public const string CaptureAction = "protostar.capture.action";

    /// <summary>The kind of resource acted on, from registry ADR 0011's fixed set (<c>skill</c>, <c>session</c>, ...).</summary>
    public const string ResourceKind = "protostar.resource.kind";

    /// <summary>The name of the one resource acted on, as the user named it (a skill's name): a name, never a path or its content.</summary>
    public const string ResourceName = "protostar.resource.name";

    /// <summary>The version of the one resource acted on, such as the snapshot version a backup left in the registry: a number.</summary>
    public const string ResourceVersion = "protostar.resource.version";

    /// <summary>The name of the <c>exception</c> event, from the semantic conventions for recording errors.</summary>
    public const string ExceptionEvent = "exception";

    /// <summary>The exception's full type name.</summary>
    public const string ExceptionType = "exception.type";

    /// <summary>The exception's message, recorded only for an exception of ours (a <c>Protostar.*</c> type), whose messages we write.</summary>
    public const string ExceptionMessage = "exception.message";

    /// <summary>The exception's stack trace without its message: method names and the build machine's source lines.</summary>
    public const string ExceptionStacktrace = "exception.stacktrace";
}
