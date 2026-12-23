using Protostar.Cli.Registry;

namespace Protostar.Cli.Auth;

/// <summary>How long a refresh of a stored sign-in waits: for the registry's answer, and for another protostar's refresh.</summary>
/// <remarks>
/// <para>
/// A refresh token is good for one use: the registry marks it used when it takes the request and sends a new one back. A refresh
/// abandoned while the registry is still doing it keeps the token it burned, and the next refresh with that token is taken for
/// replay, which ends the sign-in (cli#415). A registry waking from a pause took 32 s to answer one, so the token request
/// waits <see cref="Wait"/>, longer than <see cref="RegistryWakeUp.Patience"/>. It is still never sent again after a timeout
/// (<see cref="RegistryWakeUp"/>).
/// </para>
/// <para>
/// Every protostar on the machine shares one stored sign-in, so a refresh holds <see cref="ITokenStore.LockAsync"/> from
/// reading the token to saving the new one, and reads it again once it holds the lock: another may have refreshed already.
/// </para>
/// </remarks>
internal static class TokenRefresh
{
    /// <summary>How long a token request may wait for the registry's answer.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(90);

    /// <summary>How long a refresh waits for another protostar's refresh of the same store to finish.</summary>
    /// <remarks>Long enough for one that loads the discovery document and then waits <see cref="Wait"/> for its token.</remarks>
    public static readonly TimeSpan LockWait = TimeSpan.FromSeconds(150);

    // A test's own wait, on its flow only; null outside a test.
    private static readonly AsyncLocal<TimeSpan?> TestWait = new();

    /// <summary>The wait for this flow's token requests: <see cref="Wait"/>, or a test's.</summary>
    public static TimeSpan Current => TestWait.Value ?? Wait;

    /// <summary>For tests: token requests on the calling flow wait <paramref name="wait"/> until the result is disposed.</summary>
    internal static IDisposable Waiting(TimeSpan wait)
    {
        var previous = TestWait.Value;
        TestWait.Value = wait;
        return new Restore(() => TestWait.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
