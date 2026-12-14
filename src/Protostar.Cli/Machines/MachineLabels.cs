using Protostar.Cli.Sessions;

namespace Protostar.Cli.Machines;

/// <summary>How a machine is named in a table or a line: its name, with the start of its id only when another machine shares the name.</summary>
/// <remarks>
/// Machine names are not unique in the registry, so two machines called <c>laptop</c> read as <c>laptop (1a2b3c4d)</c> and
/// <c>laptop (9f8e7d6c)</c>. A machine with no name known, one no longer registered, is named by the start of its id.
/// </remarks>
internal static class MachineLabels
{
    /// <summary>A labeller for the machines one output shows, which decides which names are shared among them.</summary>
    public static Func<Guid, string?, string> For(IEnumerable<(Guid Id, string? Name)> machines)
    {
        var shared = machines
            .Where(m => m.Name is not null)
            .DistinctBy(m => m.Id)
            .GroupBy(m => m.Name!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (id, name) => name is null ? $"unregistered machine {Short(id)}"
            : shared.Contains(name) ? $"{name} ({Short(id)})"
            : name;
    }

    private static string Short(Guid id) => SessionsPresenter.Short(id.ToString());
}
