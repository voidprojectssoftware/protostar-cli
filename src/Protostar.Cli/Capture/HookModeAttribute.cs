namespace Protostar.Cli.Capture;

/// <summary>
/// Marks the method that runs a command as a harness hook runs it: <c>capture --hook</c>, or a push that
/// <see cref="BackgroundPush"/> starts (<c>sessions push --session</c>, <c>agents push --from-hook</c>,
/// <c>configs push --from-hook</c>).
/// </summary>
/// <remarks>
/// <para>
/// A hook mode exits 0 whatever happened, so it records its outcome only through
/// <see cref="CaptureRecords.AppendFromHook(CaptureRecord)"/>, which marks the trace failed when a backup failed, and it
/// writes nothing to standard output, except <c>capture</c>'s one line for the transcript (cli#296).
/// </para>
/// <para>
/// <c>HookModeArchitectureTests</c> reads both rules from the IL of every method a marked one can reach, and fails when a
/// command takes a hook option (<c>--hook</c>, <c>--from-hook</c>, a hidden <c>--session</c>) with no method marked for
/// it, so a new hook mode is declared here or the build is red (cli#304).
/// </para>
/// </remarks>
/// <param name="option">The option that selects the mode, such as <c>--from-hook</c>.</param>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
internal sealed class HookModeAttribute(string option) : Attribute
{
    /// <summary>The option that selects the mode, such as <c>--from-hook</c>.</summary>
    public string Option { get; } = option;
}
