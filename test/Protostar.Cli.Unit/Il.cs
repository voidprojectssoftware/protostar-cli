using System.Reflection;
using System.Reflection.Emit;

namespace Protostar.Cli.Unit;

/// <summary>A small IL reader: the methods of an assembly, and the methods and strings each one's body refers to.</summary>
internal static class Il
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

    /// <summary>Whether <paramref name="type"/> is <paramref name="outer"/> or nested in it, as its lambdas and state machines are.</summary>
    public static bool IsInside(Type? type, Type outer)
    {
        for (; type is not null; type = type.DeclaringType)
            if (type == outer)
                return true;
        return false;
    }

    /// <summary>
    /// The methods of <paramref name="root"/>'s assembly that can run when it does, each with the method it is reached
    /// from (<c>null</c> for the root).
    /// </summary>
    /// <remarks>
    /// Follows calls, delegates made from a method (<c>ldftn</c>), the bodies of async and iterator methods, and, for a
    /// call to an interface or virtual method of the assembly, every implementation in it. Methods of other assemblies
    /// are not entered, nor those <paramref name="stop"/> holds (they are still listed by <see cref="Calls"/> of their callers).
    /// </remarks>
    public static IReadOnlyDictionary<MethodBase, MethodBase?> Reachable(MethodBase root, Func<MethodBase, bool> stop)
    {
        var assembly = root.Module.Assembly;
        var types = assembly.GetTypes();
        var from = new Dictionary<MethodBase, MethodBase?> { [Definition(root)] = null };
        var queue = new Queue<MethodBase>([Definition(root)]);
        while (queue.TryDequeue(out var method))
        {
            foreach (var next in Next(method, assembly, types).Select(Definition))
            {
                if (next.Module.Assembly != assembly || stop(next) || from.ContainsKey(next))
                    continue;
                from[next] = method;
                queue.Enqueue(next);
            }
        }

        return from;
    }

    /// <summary>How <paramref name="method"/> is reached from the root of <paramref name="reachable"/>, root first.</summary>
    public static string Path(IReadOnlyDictionary<MethodBase, MethodBase?> reachable, MethodBase method)
    {
        var chain = new List<string>();
        for (MethodBase? at = method; at is not null; at = reachable[at])
            chain.Add(Name(at));
        chain.Reverse();
        return string.Join(" -> ", chain);
    }

    // The definition of a method of a generic type or a generic method, so each method is visited once.
    private static MethodBase Definition(MethodBase method) =>
        method.Module.ResolveMethod(method.MetadataToken) ?? method;

    private static IEnumerable<MethodBase> Next(MethodBase method, Assembly assembly, Type[] types)
    {
        if (method.GetCustomAttribute<System.Runtime.CompilerServices.StateMachineAttribute>() is { } machine
            && machine.StateMachineType.GetMethod("MoveNext", All) is { } moveNext)
            yield return moveNext;

        foreach (var call in Calls(method))
        {
            yield return call;
            if (call.DeclaringType?.Assembly != assembly || call is not MethodInfo { IsVirtual: true } virtualCall)
                continue;
            foreach (var implementation in Implementations(virtualCall, types))
                yield return implementation;
        }
    }

    private static IEnumerable<MethodBase> Implementations(MethodInfo method, Type[] types)
    {
        var declaring = method.DeclaringType!;
        var definition = Definition(method);
        foreach (var type in types.Where(t => !t.IsInterface))
        {
            if (declaring.IsInterface)
            {
                foreach (var face in type.GetInterfaces().Where(i => SameType(i, declaring)))
                {
                    var map = type.GetInterfaceMap(face);
                    for (var i = 0; i < map.InterfaceMethods.Length; i++)
                        if (Definition(map.InterfaceMethods[i]) == definition)
                            yield return map.TargetMethods[i];
                }
            }
            else if (Derives(type, declaring))
            {
                foreach (var candidate in type.GetMethods(All).Where(m => m.Name == method.Name))
                    if (Definition(candidate.GetBaseDefinition()) == Definition(method.GetBaseDefinition()))
                        yield return candidate;
            }
        }
    }

    private static bool SameType(Type a, Type b) =>
        (a.IsGenericType ? a.GetGenericTypeDefinition() : a) == (b.IsGenericType ? b.GetGenericTypeDefinition() : b);

    private static bool Derives(Type type, Type ancestor)
    {
        for (var at = type.BaseType; at is not null; at = at.BaseType)
            if (SameType(at, ancestor))
                return true;
        return false;
    }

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
