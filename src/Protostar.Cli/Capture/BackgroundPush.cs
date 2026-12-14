using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Protostar.Cli.Capture;

/// <summary>Hands a session transcript to a detached <c>protostar sessions push</c> so a hook can return at once.</summary>
/// <remarks>
/// The child is the same executable as the hook (<see cref="Environment.ProcessPath"/>), so it is the installed
/// binary, never a <c>dotnet</c> host. It must not hold on to the harness's stdin, stdout or stderr: the harness
/// waits for the hook's output to close, so a child that inherited it would hold the harness up until the upload
/// finished.
/// </remarks>
internal interface IBackgroundPush
{
    /// <summary>Starts the detached push of <paramref name="transcriptPath"/> and returns without waiting for it.</summary>
    /// <param name="transcriptPath">The session transcript the hook named.</param>
    /// <param name="throttle">Passed to the child as <c>--throttle</c>; <c>null</c> to push whatever is new.</param>
    /// <param name="sessionEnded">
    /// Passes <c>--session-ended</c>: the session ended, so the push's last chunk tells the registry to compact it now. The
    /// child asks the registry whether it can hear that; the hook never waits on the network to find out.
    /// </param>
    /// <exception cref="InvalidOperationException">The executable could not be located or started.</exception>
    void Start(string transcriptPath, TimeSpan? throttle, bool sessionEnded);

    /// <summary>Starts a detached <c>protostar agents push --from-hook</c> for the agents changed in a session, and returns without waiting.</summary>
    /// <param name="projectStart">The session's working directory, where its project's agents are found; <c>null</c> for personal agents only.</param>
    /// <exception cref="InvalidOperationException">The executable could not be located or started.</exception>
    void StartAgents(string? projectStart);

    /// <summary>Starts a detached <c>protostar configs push --from-hook</c>, which backs up this machine's setup, and returns without waiting.</summary>
    /// <exception cref="InvalidOperationException">The executable could not be located or started.</exception>
    void StartConfiguration();
}

/// <summary>Production <see cref="IBackgroundPush"/>.</summary>
/// <remarks>
/// <para>
/// Windows: started through the shell (<c>ShellExecuteEx</c>) with a hidden window. <c>CreateProcess</c>, which
/// .NET uses otherwise, passes every inheritable handle to the child, the hook's stdout pipe included, so the
/// harness would wait for the child. The shell gives the child its own hidden console and no inherited handles,
/// and it does not receive the harness console's Ctrl+C or close events.
/// </para>
/// <para>
/// Unix: .NET opens its own descriptors close-on-exec, so only the three standard streams reach a child. All three
/// are redirected to pipes and the parent closes its ends at once: the child reads end of input, and its writes
/// are dropped (.NET ignores a broken pipe on the console streams). The child then calls <c>setsid</c>
/// (<see cref="DetachFromTerminal"/>) so closing the terminal does not send it <c>SIGHUP</c>.
/// </para>
/// <para>
/// The child runs <c>sessions push</c>, <c>agents push</c> or <c>configs push</c>, none of which starts a process of its own, so a push never
/// starts another.
/// </para>
/// </remarks>
internal sealed class BackgroundPush : IBackgroundPush
{
    /// <inheritdoc />
    public void Start(string transcriptPath, TimeSpan? throttle, bool sessionEnded) =>
        Launch(StartInfo(Executable(), Path.GetFullPath(transcriptPath), throttle, OperatingSystem.IsWindows(), sessionEnded));

    /// <inheritdoc />
    public void StartAgents(string? projectStart) =>
        Launch(AgentsStartInfo(Executable(), projectStart is null ? null : Path.GetFullPath(projectStart), OperatingSystem.IsWindows()));

    /// <inheritdoc />
    public void StartConfiguration() => Launch(ConfigurationStartInfo(Executable(), OperatingSystem.IsWindows()));

    private static string Executable() => Environment.ProcessPath ?? throw new InvalidOperationException("Could not locate the protostar executable.");

    private static void Launch(ProcessStartInfo startInfo)
    {
        using var child = StartJoiningTrace(startInfo, TraceContext(Activity.Current), EnvironmentVariables.Instance)
            ?? throw new InvalidOperationException("The background push did not start.");
        if (startInfo.RedirectStandardInput)
        {
            child.StandardInput.Close();
            child.StandardOutput.Close();
            child.StandardError.Close();
        }
    }

    /// <summary>The variable that carries the W3C <c>traceparent</c> to a child process (the environment carrier specification).</summary>
    internal const string TraceparentVariable = "TRACEPARENT";

    /// <summary>The variable that carries the W3C <c>tracestate</c> to a child process.</summary>
    internal const string TracestateVariable = "TRACESTATE";

    /// <summary>The <c>traceparent</c> and <c>tracestate</c> of <paramref name="activity"/>; <c>null</c> when there is none (telemetry off).</summary>
    internal static (string Traceparent, string? Tracestate)? TraceContext(Activity? activity)
    {
        if (activity is null || activity.TraceId == default || activity.SpanId == default)
            return null;
        var flags = activity.Recorded ? "01" : "00";
        var state = string.IsNullOrEmpty(activity.TraceStateString) ? null : activity.TraceStateString;
        return ($"00-{activity.TraceId.ToHexString()}-{activity.SpanId.ToHexString()}-{flags}", state);
    }

    /// <summary>Starts the child so that its root span is a child of <paramref name="context"/>, the hook's span (ADR 0006).</summary>
    /// <param name="startInfo">How the child starts; on the shell path (<see cref="ProcessStartInfo.UseShellExecute"/>) its environment is never touched.</param>
    /// <param name="context">The hook's trace context, or <c>null</c> when telemetry is off, which starts the child as before.</param>
    /// <param name="ownEnvironment">This process's environment, which the shell path sets and restores.</param>
    /// <remarks>
    /// <para>
    /// Unix (<c>UseShellExecute=false</c>): <c>TRACEPARENT</c> and <c>TRACESTATE</c> go into
    /// <see cref="ProcessStartInfo.Environment"/>, the child's own copy, as the environment carrier specification asks.
    /// A <c>TRACESTATE</c> the hook inherited and the hook's span does not carry is removed from the child's copy.
    /// </para>
    /// <para>
    /// Windows (<c>UseShellExecute=true</c>): .NET throws <see cref="InvalidOperationException"/> when a shell start has
    /// environment variables, and even reading <see cref="ProcessStartInfo.Environment"/> fills it in, so it is not
    /// touched. The shell gives the child a copy of this process's environment instead, so the two variables are set in
    /// this process immediately before the start and put back as they were right after, in a <c>finally</c> so a start
    /// that throws restores them too. The specification advises against changing the parent's own environment; this
    /// parent is a hook about to exit and nothing else reads the variables in between, which is why the deviation is
    /// acceptable (ADR 0006, "Hooks and detached pushes").
    /// </para>
    /// </remarks>
    internal static Process? StartJoiningTrace(ProcessStartInfo startInfo, (string Traceparent, string? Tracestate)? context, IEnvironmentVariables ownEnvironment)
    {
        if (context is not { } trace)
            return Process.Start(startInfo);

        if (!startInfo.UseShellExecute)
        {
            startInfo.Environment[TraceparentVariable] = trace.Traceparent;
            if (trace.Tracestate is null)
                startInfo.Environment.Remove(TracestateVariable);
            else
                startInfo.Environment[TracestateVariable] = trace.Tracestate;
            return Process.Start(startInfo);
        }

        var previousParent = ownEnvironment.Get(TraceparentVariable);
        var previousState = ownEnvironment.Get(TracestateVariable);
        try
        {
            ownEnvironment.Set(TraceparentVariable, trace.Traceparent);
            ownEnvironment.Set(TracestateVariable, trace.Tracestate);
            return Process.Start(startInfo);
        }
        finally
        {
            ownEnvironment.Set(TraceparentVariable, previousParent);
            ownEnvironment.Set(TracestateVariable, previousState);
        }
    }

    /// <summary>How the session push child is started; separate so the options can be checked on any OS.</summary>
    internal static ProcessStartInfo StartInfo(string exe, string transcriptPath, TimeSpan? throttle, bool windows, bool sessionEnded = false)
    {
        var startInfo = Detached(exe, windows);
        startInfo.ArgumentList.Add("sessions");
        startInfo.ArgumentList.Add("push");
        startInfo.ArgumentList.Add("--session");
        startInfo.ArgumentList.Add(transcriptPath);
        if (throttle is { } window)
        {
            startInfo.ArgumentList.Add("--throttle");
            startInfo.ArgumentList.Add(((int)window.TotalSeconds).ToString(CultureInfo.InvariantCulture));
        }

        if (sessionEnded)
            startInfo.ArgumentList.Add("--session-ended");

        return startInfo;
    }

    /// <summary>How the agent push child is started: <c>agents push --from-hook</c>, with <c>--project</c> or <c>--personal-only</c>.</summary>
    internal static ProcessStartInfo AgentsStartInfo(string exe, string? projectStart, bool windows)
    {
        var startInfo = Detached(exe, windows);
        startInfo.ArgumentList.Add("agents");
        startInfo.ArgumentList.Add("push");
        startInfo.ArgumentList.Add("--from-hook");
        if (projectStart is null)
        {
            startInfo.ArgumentList.Add("--personal-only");
        }
        else
        {
            startInfo.ArgumentList.Add("--project");
            startInfo.ArgumentList.Add(projectStart);
        }

        return startInfo;
    }

    /// <summary>How the setup push child is started: <c>configs push --from-hook</c>.</summary>
    internal static ProcessStartInfo ConfigurationStartInfo(string exe, bool windows)
    {
        var startInfo = Detached(exe, windows);
        startInfo.ArgumentList.Add("configs");
        startInfo.ArgumentList.Add("push");
        startInfo.ArgumentList.Add("--from-hook");
        return startInfo;
    }

    private static ProcessStartInfo Detached(string exe, bool windows) =>
        new(exe)
        {
            // Not the harness's working directory: a child holding a project folder open stops it being deleted on Windows.
            WorkingDirectory = Path.GetTempPath(),
            UseShellExecute = windows,
            WindowStyle = windows ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
            RedirectStandardInput = !windows,
            RedirectStandardOutput = !windows,
            RedirectStandardError = !windows,
        };

    /// <summary>Called by the child: leaves the terminal's session so closing the terminal does not end the push.</summary>
    /// <remarks>A no-op on Windows, where the shell already gave the child its own console.</remarks>
    internal static void DetachFromTerminal()
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            // Fails harmlessly (EPERM) when the process already leads a process group, for example when run by hand.
            _ = SetSid();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // A libc without setsid: the push still runs, it just shares the terminal's fate.
        }
    }

    // DllImport rather than LibraryImport: the generated form needs unsafe code enabled for the whole project.
#pragma warning disable SYSLIB1054
    [DllImport("libc", EntryPoint = "setsid")]
    private static extern int SetSid();
#pragma warning restore SYSLIB1054
}

/// <summary>A process's own environment variables, read and written.</summary>
/// <remarks>Separate so the set-and-restore of <see cref="BackgroundPush.StartJoiningTrace"/> can be checked with a fake.</remarks>
internal interface IEnvironmentVariables
{
    /// <summary>The variable's value, or <c>null</c> when it is not set.</summary>
    string? Get(string name);

    /// <summary>Sets the variable, or removes it when <paramref name="value"/> is <c>null</c>.</summary>
    void Set(string name, string? value);
}

/// <summary>This process's environment.</summary>
internal sealed class EnvironmentVariables : IEnvironmentVariables
{
    /// <summary>The one instance.</summary>
    public static readonly EnvironmentVariables Instance = new();

    private EnvironmentVariables()
    {
    }

    /// <inheritdoc />
    public string? Get(string name) => Environment.GetEnvironmentVariable(name);

    /// <inheritdoc />
    public void Set(string name, string? value) => Environment.SetEnvironmentVariable(name, value);
}
