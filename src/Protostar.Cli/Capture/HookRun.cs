namespace Protostar.Cli.Capture;

/// <summary>Whether the code running is a hook mode's (<see cref="HookModeAttribute"/>), which must never refresh a sign-in.</summary>
/// <remarks>
/// <para>
/// A refresh rotates the refresh token: the registry marks the old one used the moment it starts, and a waking registry may take
/// 30 s or more to answer (registry ADR 0015). A hook has a deadline far shorter (15 s for <c>capture</c>, ADR 0006), so one that
/// refreshed could give up while the registry went on, keep the token it had burned, and have the next refresh taken for replay,
/// which ends the sign-in (cli#415). So with an expired access token a hook skips, as it does when the registry cannot be
/// reached, and the next command a person runs refreshes.
/// </para>
/// <para>
/// Every <c>[HookMode]</c> method calls <see cref="Enter"/> first; <c>HookModeArchitectureTests</c> holds them to it, and every
/// method that sends a refresh to <see cref="Active"/>. Kept on the caller's flow only, so tests in parallel never see each other's.
/// </para>
/// </remarks>
internal static class HookRun
{
    private static readonly AsyncLocal<bool> Running = new();

    /// <summary>Whether a hook mode is running on this flow.</summary>
    public static bool Active => Running.Value;

    /// <summary>Marks this flow, and everything it calls, as a hook mode's until the result is disposed.</summary>
    public static IDisposable Enter()
    {
        var previous = Running.Value;
        Running.Value = true;
        return new Leave(previous);
    }

    private sealed class Leave(bool previous) : IDisposable
    {
        public void Dispose() => Running.Value = previous;
    }
}
