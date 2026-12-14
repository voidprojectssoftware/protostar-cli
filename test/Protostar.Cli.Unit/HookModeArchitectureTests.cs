using System.Reflection;
using Protostar.Cli.Capture;
using Protostar.Cli.Commands;
using Spectre.Console.Cli;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>
/// The hidden modes a harness hook runs, read from the CLI's IL (cli#304): each is declared with
/// <see cref="HookModeAttribute"/>, records its outcome only through <see cref="CaptureRecords.AppendFromHook(CaptureRecord)"/>,
/// and writes nothing to standard output except <c>capture</c>'s one line for the transcript.
/// </summary>
/// <remarks>
/// A hook mode exits 0 whatever happened, so its record is the only place its trace learns a backup failed (cli#296),
/// and anything it prints lands in the harness's transcript or nowhere at all.
/// </remarks>
public sealed class HookModeArchitectureTests
{
    private static readonly Assembly Cli = typeof(CaptureRecords).Assembly;

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    [Fact]
    public void Every_hook_option_selects_a_declared_hook_mode()
    {
        var undeclared = Commands()
            .SelectMany(c => HookOptions(c.Settings).Select(o => (c.Command, Option: o)))
            .Where(x => !Modes().Any(m => m.Method.DeclaringType == x.Command && m.Option == x.Option))
            .Select(x => $"{x.Command.FullName}: {x.Option}")
            .ToList();
        Assert.True(undeclared.Count == 0,
            "These commands take a hook option but declare no hook mode for it. Move the hook's path into a method marked "
            + "[HookMode(\"<option>\")], which this test holds to CaptureRecords.AppendFromHook and silent standard output:\n"
            + string.Join("\n", undeclared));

        var stale = Modes()
            .Where(m => Commands().Where(c => c.Command == m.Method.DeclaringType).All(c => !Options(c.Settings).Contains(m.Option)))
            .Select(m => $"{Il.Name(m.Method)}: {m.Option}")
            .ToList();
        Assert.True(stale.Count == 0, "These [HookMode] methods name an option their command does not take:\n" + string.Join("\n", stale));

        // The four modes a hook reaches today, so a scanner that silently finds nothing cannot pass.
        var declared = Modes().Select(m => $"{m.Method.DeclaringType!.Name} {m.Option}").ToHashSet();
        Assert.Superset(new HashSet<string>
        {
            $"{nameof(CaptureCommand)} --hook",
            $"{nameof(SessionsPushCommand)} --session",
            $"{nameof(AgentsPushCommand)} --from-hook",
            $"{nameof(ConfigPushCommand)} --from-hook",
        }, declared);
    }

    [Fact]
    public void Hook_modes_record_their_outcome_only_through_AppendFromHook()
    {
        // AppendFromHook appends and marks the trace, the one way in, so the walk enters neither it nor Append.
        static bool IsAppendFromHook(MethodBase m) => m.DeclaringType == typeof(CaptureRecords) && m.Name == nameof(CaptureRecords.AppendFromHook);
        static bool IsAppend(MethodBase m) => m.DeclaringType == typeof(CaptureRecords) && m.Name == nameof(CaptureRecords.Append);

        var offenders = Modes()
            .SelectMany(mode =>
            {
                var reachable = Il.Reachable(mode.Method, m => IsAppendFromHook(m) || IsAppend(m));
                return reachable.Keys
                    .Where(m => Il.Calls(m).Any(IsAppend))
                    .Select(m => $"{mode.Option}: {Il.Path(reachable, m)} -> CaptureRecords.Append");
            })
            .Distinct()
            .ToList();

        Assert.True(offenders.Count == 0,
            "A hook mode records its outcome only through CaptureRecords.AppendFromHook, which marks the trace failed when "
            + "the backup failed (its exit code never does). Pass CaptureRecords.AppendFromHook instead:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Hook_modes_write_nothing_to_standard_output_but_captures_one_line()
    {
        var captureLine = new List<string>();
        var offenders = new List<string>();
        foreach (var mode in Modes())
        {
            var reachable = Il.Reachable(mode.Method, _ => false);
            foreach (var method in reachable.Keys)
            {
                foreach (var write in Il.Calls(method).Where(WritesStandardOutput))
                {
                    var where = $"{mode.Option}: {Il.Path(reachable, method)} -> {Il.Name(write)}";
                    if (IsCapturesLine(mode, method, write))
                        captureLine.Add(where);
                    else
                        offenders.Add(where);
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "A hook mode writes nothing to standard output: the harness shows it in the transcript, or a detached push has "
            + "nowhere to show it. Hand presenters TextWriter.Null and log to capture.log:\n" + string.Join("\n", offenders.Distinct()));

        // The one exception: capture reads Console.Out in its own body and hands it to CapturePresenter, which writes one line.
        Assert.True(captureLine.Count > 0,
            "capture no longer writes its transcript line to Console.Out; remove the exception in IsCapturesLine.");
    }

    // capture --hook's line for the transcript: Console.Out, read in CaptureCommand's hook mode itself (or its async body).
    private static bool IsCapturesLine((MethodInfo Method, string Option) mode, MethodBase method, MethodBase write) =>
        mode.Method.DeclaringType == typeof(CaptureCommand)
        && (method == mode.Method || (Il.IsInside(method.DeclaringType, typeof(CaptureCommand)) && method.Name == "MoveNext" && method.DeclaringType!.Name.Contains($"<{mode.Method.Name}>", StringComparison.Ordinal)))
        && write.DeclaringType == typeof(Console) && write.Name == "get_" + nameof(Console.Out);

    private static bool WritesStandardOutput(MethodBase method) =>
        (method.DeclaringType == typeof(Console)
            && method.Name is "get_" + nameof(Console.Out) or nameof(Console.Write) or nameof(Console.WriteLine) or nameof(Console.OpenStandardOutput))
        || method.DeclaringType?.FullName == "Spectre.Console.AnsiConsole";

    // An option a hook, or BackgroundPush for one, picks a mode with: --hook, --from-hook, and a hidden --session or *hook* option.
    private static IEnumerable<string> HookOptions(Type settings) =>
        OptionAttributes(settings)
            .Where(o => o.LongNames.Any(n => n is "hook" or "from-hook" || (o.IsHidden && (n == "session" || n.Contains("hook", StringComparison.Ordinal)))))
            .Select(o => "--" + o.LongNames[0]);

    private static HashSet<string> Options(Type settings) =>
        OptionAttributes(settings).SelectMany(o => o.LongNames).Select(n => "--" + n).ToHashSet();

    private static IEnumerable<CommandOptionAttribute> OptionAttributes(Type settings) =>
        settings.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(p => p.GetCustomAttribute<CommandOptionAttribute>())
            .OfType<CommandOptionAttribute>();

    private static IEnumerable<(Type Command, Type Settings)> Commands() =>
        Cli.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false })
            .Select(t => (Command: t, Face: t.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICommand<>))))
            .Where(x => x.Face is not null)
            .Select(x => (x.Command, x.Face!.GetGenericArguments()[0]));

    private static IEnumerable<(MethodInfo Method, string Option)> Modes() =>
        Cli.GetTypes()
            .SelectMany(t => t.GetMethods(All))
            .Select(m => (Method: m, Mode: m.GetCustomAttribute<HookModeAttribute>()))
            .Where(x => x.Mode is not null)
            .Select(x => (x.Method, x.Mode!.Option));
}
