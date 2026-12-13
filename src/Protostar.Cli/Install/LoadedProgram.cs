using System.Reflection;

namespace Protostar.Cli.Install;

/// <summary>Loads every assembly of the program now, so that it keeps working after its executable is replaced.</summary>
/// <remarks>
/// A single-file program opens its own executable again, by path, for each assembly it has not loaded yet. After
/// <c>protostar update</c> that path holds another version, whose contents are at other offsets, and the load fails. Processes
/// that outlive an update call this at their start, and an uninstall before it deletes its own file. It takes about 0.1 seconds and 40 MB, so short commands do not.
/// </remarks>
internal static class LoadedProgram
{
    public static void LoadAll()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<Assembly>([typeof(LoadedProgram).Assembly]);
        while (queue.TryDequeue(out var assembly))
        {
            foreach (var name in assembly.GetReferencedAssemblies().Where(name => seen.Add(name.FullName)))
            {
                try
                {
                    queue.Enqueue(Assembly.Load(name));
                }
                catch (Exception ex) when (ex is IOException or BadImageFormatException)
                {
                    // A reference that is not shipped is one the program never uses.
                }
            }
        }
    }
}
