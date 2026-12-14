using System.Diagnostics;
using Protostar.Cli.Capture;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>How a detached push is handed the hook's trace context (ADR 0006, "Hooks and detached pushes").</summary>
public sealed class BackgroundPushTraceTests : IDisposable
{
    private const string Parent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "protostar-trace-tests", Guid.NewGuid().ToString("n"));

    public BackgroundPushTraceTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void The_context_is_the_current_spans_traceparent_and_tracestate()
    {
        using var activity = new Activity("hook").SetIdFormat(ActivityIdFormat.W3C);
        activity.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        activity.TraceStateString = "vendor=1";
        activity.Start();

        var context = BackgroundPush.TraceContext(activity);

        Assert.Equal(($"00-{activity.TraceId.ToHexString()}-{activity.SpanId.ToHexString()}-01", "vendor=1"), context);
    }

    [Fact]
    public void An_unsampled_span_with_no_tracestate_says_so()
    {
        using var activity = new Activity("hook").SetIdFormat(ActivityIdFormat.W3C).Start();

        var context = BackgroundPush.TraceContext(activity);

        Assert.NotNull(context);
        Assert.EndsWith("-00", context.Value.Traceparent, StringComparison.Ordinal);
        Assert.Null(context.Value.Tracestate);
    }

    [Fact]
    public void With_telemetry_off_there_is_no_context_and_nothing_is_set()
    {
        Assert.Null(BackgroundPush.TraceContext(null));

        var environment = new FakeEnvironment();
        var startInfo = Unstartable();

        Assert.Throws<InvalidOperationException>(() => BackgroundPush.StartJoiningTrace(startInfo, null, environment));
        Assert.Empty(environment.Writes);
        Assert.False(EnvironmentWasTouched(startInfo));
    }

    // The Windows path, checked on every OS. On Windows .NET throws InvalidOperationException for a shell start whose
    // environment was touched, and even reading ProcessStartInfo.Environment fills it in, so it must stay untouched.
    [Fact]
    public void Through_the_shell_the_hooks_own_variables_carry_it_and_are_restored_even_when_the_start_throws()
    {
        var environment = new FakeEnvironment { ["TRACEPARENT"] = "00-11111111111111111111111111111111-2222222222222222-01" };
        var startInfo = Unstartable();

        Assert.Throws<InvalidOperationException>(() => BackgroundPush.StartJoiningTrace(startInfo, (Parent, "vendor=1"), environment));
        Assert.False(EnvironmentWasTouched(startInfo));

        Assert.Equal(
            [
                ("TRACEPARENT", Parent), ("TRACESTATE", "vendor=1"),
                ("TRACEPARENT", "00-11111111111111111111111111111111-2222222222222222-01"), ("TRACESTATE", null),
            ],
            environment.Writes);
        Assert.Equal("00-11111111111111111111111111111111-2222222222222222-01", environment["TRACEPARENT"]);
        Assert.Null(environment["TRACESTATE"]);
    }

    [Fact]
    public void Reading_the_childs_environment_is_seen_by_the_check_above()
    {
        var startInfo = Unstartable();
        _ = startInfo.Environment;

        Assert.True(EnvironmentWasTouched(startInfo));
    }

    [Fact]
    public void Without_the_shell_the_child_gets_them_in_its_own_environment_and_an_inherited_tracestate_is_dropped()
    {
        if (OperatingSystem.IsWindows())
            return;

        var startInfo = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("printf '%s|%s' \"$TRACEPARENT\" \"${TRACESTATE-unset}\"");
        startInfo.Environment["TRACESTATE"] = "stale=1";
        var environment = new FakeEnvironment();

        using var child = BackgroundPush.StartJoiningTrace(startInfo, (Parent, null), environment)!;
        var output = child.StandardOutput.ReadToEnd();
        child.WaitForExit();

        Assert.Equal($"{Parent}|unset", output);
        Assert.Empty(environment.Writes);
    }

    [Fact]
    public void Through_the_shell_a_real_child_sees_them_and_this_process_gets_its_own_back()
    {
        if (OperatingSystem.IsWindows())
            return;

        // On Unix a shell start of an executable file runs it directly, so the Windows code path can run here for real.
        var script = Path.Combine(_root, "child.sh");
        var seen = Path.Combine(_root, "seen.txt");
        File.WriteAllText(script, $"#!/bin/sh\nprintf '%s|%s' \"$TRACEPARENT\" \"$TRACESTATE\" > '{seen}'\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var startInfo = new ProcessStartInfo(script) { UseShellExecute = true };
        var before = Environment.GetEnvironmentVariable("TRACEPARENT");

        using (var child = BackgroundPush.StartJoiningTrace(startInfo, (Parent, "vendor=1"), EnvironmentVariables.Instance)!)
            child.WaitForExit();

        Assert.Equal($"{Parent}|vendor=1", File.ReadAllText(seen));
        Assert.Equal(before, Environment.GetEnvironmentVariable("TRACEPARENT"));
    }

    // As the Windows child is started, but with no file name, so Process.Start throws on every OS before starting anything.
    private static ProcessStartInfo Unstartable()
    {
        var startInfo = BackgroundPush.StartInfo("protostar", "s.jsonl", null, windows: true);
        startInfo.FileName = "";
        return startInfo;
    }

    // Whether ProcessStartInfo.Environment was read or written: .NET fills its private dictionary in on first use.
    private static bool EnvironmentWasTouched(ProcessStartInfo startInfo)
    {
        var field = typeof(ProcessStartInfo).GetField("_environmentVariables", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(field);
        return field.GetValue(startInfo) is not null;
    }

    private sealed class FakeEnvironment : IEnvironmentVariables
    {
        private readonly Dictionary<string, string> _values = [];

        public List<(string Name, string? Value)> Writes { get; } = [];

        public string? this[string name]
        {
            get => _values.GetValueOrDefault(name);
            init => _values[name] = value!;
        }

        public string? Get(string name) => _values.GetValueOrDefault(name);

        public void Set(string name, string? value)
        {
            Writes.Add((name, value));
            if (value is null)
                _values.Remove(name);
            else
                _values[name] = value;
        }
    }
}
