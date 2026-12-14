using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using Protostar.Cli.Capture;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The telemetry rules a reviewer could miss, read from the CLI's IL (ADR 0006, "Codification").</summary>
public sealed class TelemetryArchitectureTests
{
    private static readonly Assembly Cli = typeof(CliTelemetry).Assembly;

    [Fact]
    public void Every_attribute_key_is_declared_in_CliAttributes()
    {
        var declared = typeof(CliAttributes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet();

        // A method that sets a tag or makes a span event names its keys as string literals (a const compiles to one).
        var tagging = Il.Methods(Cli).Where(m => Il.Calls(m).Any(IsTagging)).ToList();
        Assert.NotEmpty(tagging);

        var undeclared = tagging
            .SelectMany(m => Il.Strings(m).Where(LooksLikeAKey).Where(k => !declared.Contains(k)).Select(k => $"{Il.Name(m)}: {k}"))
            .ToList();
        Assert.True(undeclared.Count == 0, "Attribute keys not declared in CliAttributes:\n" + string.Join("\n", undeclared));
    }

    [Fact]
    public void Only_RegistryApi_makes_an_HttpClient_that_carries_trace_context()
    {
        var offenders = Il.Methods(Cli)
            .Where(m => m.DeclaringType != typeof(RegistryApi))
            .Where(m => Il.Calls(m).Any(c => c is ConstructorInfo && c.DeclaringType == typeof(HttpClient)))
            .Where(m => !Il.Calls(m).Any(c => c.DeclaringType == typeof(UntracedHttp) && c.Name == nameof(UntracedHttp.Handler)))
            .Select(Il.Name)
            .ToList();

        Assert.True(offenders.Count == 0, "Make these HttpClients over UntracedHttp.Handler(), or send the request through RegistryApi:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void No_log_call_bypasses_the_source_generator()
    {
        var offenders = Il.Methods(Cli)
            .Where(m => Il.Calls(m).Any(c => c.DeclaringType?.FullName == "Microsoft.Extensions.Logging.LoggerExtensions"))
            .Select(Il.Name)
            .ToList();

        Assert.True(offenders.Count == 0, "Log through a [LoggerMessage] method in CliLog, not LoggerExtensions.Log*:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Only_the_pipeline_names_an_OpenTelemetry_type()
    {
        // The off path must not load the SDK (ADR 0006, "Off costs nothing"): the JIT loads an assembly when it compiles
        // a method that uses one of its types, so any such method outside TelemetryPipeline could load it for every command.
        var offenders = Il.Methods(Cli)
            .Where(m => !IsInside(m.DeclaringType, typeof(TelemetryPipeline)))
            .Where(m => Il.Calls(m).Any(c => c.DeclaringType?.Assembly.GetName().Name?.StartsWith("OpenTelemetry", StringComparison.Ordinal) == true))
            .Select(Il.Name)
            .ToList();

        Assert.True(offenders.Count == 0, "Only TelemetryPipeline may use OpenTelemetry types:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Only_BackgroundPush_starts_this_executable_and_always_with_the_trace_context()
    {
        // ADR 0006: a protostar child joins its parent's trace through TRACEPARENT, which only BackgroundPush hands over.
        static bool StartsAProcess(MethodBase c) =>
            (c.DeclaringType == typeof(Process) && c.Name == nameof(Process.Start))
            || (c is ConstructorInfo && c.DeclaringType == typeof(ProcessStartInfo));
        static bool ReadsProcessPath(MethodBase c) =>
            c.DeclaringType == typeof(Environment) && c.Name == "get_" + nameof(Environment.ProcessPath);

        var elsewhere = Il.Methods(Cli)
            .Where(m => !IsInside(m.DeclaringType, typeof(BackgroundPush)))
            .Where(m => Il.Calls(m).Any(ReadsProcessPath) && Il.Calls(m).Any(StartsAProcess))
            .Select(Il.Name)
            .ToList();
        Assert.True(elsewhere.Count == 0, "Start a protostar child through BackgroundPush, which hands it TRACEPARENT:\n" + string.Join("\n", elsewhere));

        var starts = Il.Methods(Cli)
            .Where(m => IsInside(m.DeclaringType, typeof(BackgroundPush)))
            .Where(m => Il.Calls(m).Any(c => c.DeclaringType == typeof(Process) && c.Name == nameof(Process.Start)))
            .Select(m => m.Name)
            .Distinct()
            .ToList();
        Assert.Equal([nameof(BackgroundPush.StartJoiningTrace)], starts);
    }

    private static bool IsTagging(MethodBase method) =>
        (method.DeclaringType == typeof(Activity) && method.Name is nameof(Activity.SetTag) or nameof(Activity.AddTag) or nameof(Activity.AddEvent))
        || method.DeclaringType == typeof(ActivityTagsCollection)
        || method.DeclaringType == typeof(ActivityEvent);

    // Attribute keys are dotted lower-case names (process.exit.code); file names such as config.json are not in tagging methods.
    private static bool LooksLikeAKey(string value) =>
        System.Text.RegularExpressions.Regex.IsMatch(value, @"^[a-z][a-z0-9_]*(\.[a-z0-9_]+)+$") || value == CliAttributes.ExceptionEvent;

    private static bool IsInside(Type? type, Type outer)
    {
        for (; type is not null; type = type.DeclaringType)
            if (type == outer)
                return true;
        return false;
    }

    /// <summary>A small IL reader: the methods of an assembly, and the methods and strings each one's body refers to.</summary>
    private static class Il
    {
        private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => (OpCode)f.GetValue(null)!)
            .ToDictionary(o => o.Value);

        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        /// <summary>Every method and constructor with a body, compiler-generated ones (lambdas, async state machines) included.</summary>
        public static IEnumerable<MethodBase> Methods(Assembly assembly) =>
            assembly.GetTypes().SelectMany(t => t.GetMethods(All).Cast<MethodBase>().Concat(t.GetConstructors(All)))
                .Where(m => m.GetMethodBody() is not null);

        public static string Name(MethodBase method) => $"{method.DeclaringType?.FullName}.{method.Name}";

        public static IEnumerable<MethodBase> Calls(MethodBase method) =>
            Operands(method, OperandType.InlineMethod).Select(t => Resolve(method, t, method.Module.ResolveMethod)).OfType<MethodBase>();

        public static IEnumerable<string> Strings(MethodBase method) =>
            Operands(method, OperandType.InlineString).Select(t => Resolve(method, t, (token, _, _) => method.Module.ResolveString(token))).OfType<string>();

        private static T? Resolve<T>(MethodBase method, int token, Func<int, Type[]?, Type[]?, T?> resolve)
            where T : class
        {
            try
            {
                return resolve(token,
                    method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null,
                    method.IsGenericMethod ? method.GetGenericArguments() : null);
            }
            catch (Exception ex) when (ex is ArgumentException or TypeLoadException or FileNotFoundException or BadImageFormatException)
            {
                return null;
            }
        }

        private static IEnumerable<int> Operands(MethodBase method, OperandType wanted)
        {
            var il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
            for (var i = 0; i < il.Length;)
            {
                short value = il[i] == 0xFE ? (short)(0xFE00 | il[i + 1]) : il[i];
                i += il[i] == 0xFE ? 2 : 1;
                var code = OpCodesByValue[value];
                if (code.OperandType == wanted)
                    yield return BitConverter.ToInt32(il, i);
                i += code.OperandType switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, i)),
                    _ => 4,
                };
            }
        }
    }
}
