using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Machines;

/// <summary>How a machine is named in a table or a line: its name, with the start of its id only when another machine shares the name.</summary>
/// <remarks>
/// Machine names are not unique in the registry, so two machines called <c>laptop</c> read as <c>laptop (1a2b3c4d)</c> and
/// <c>laptop (9f8e7d6c)</c>. A machine with no name known, one no longer registered, is named by the start of its id.
/// </remarks>
internal static class MachineLabels
{
    private const string UnregisteredWords = "unregistered machine ";

    /// <summary>What "unregistered machine" means, said once under the output that first shows one.</summary>
    /// <remarks>Testers read the label as a machine they did not know about (council wave 3); it is one of the account's own.</remarks>
    public const string UnregisteredNote =
        "An unregistered machine is one of yours that backed something up before it gave the registry a name. It is named by the start of its id.";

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
        return (id, name) => name is null ? Unregistered(id)
            : shared.Contains(name) ? $"{name} ({Short(id)})"
            : name;
    }

    /// <summary>The label of a machine the registry knows only by its id: <c>unregistered machine 6f1c2a8e</c>.</summary>
    public static string Unregistered(Guid id) => UnregisteredWords + Short(id);

    /// <summary>The machine that pushed a version, by name, or by <see cref="Unregistered"/> when only its id is known; <c>null</c> when neither is.</summary>
    public static string? PushedBy(RegistryProvenance? provenance) =>
        provenance?.MachineName ?? (provenance?.MachineId is { } id ? Unregistered(id) : null);

    /// <summary>Whether <paramref name="text"/> names an unregistered machine, so <see cref="UnregisteredNote"/> belongs under it.</summary>
    public static bool NamesUnregistered(string? text) => text?.Contains(UnregisteredWords, StringComparison.Ordinal) == true;

    /// <summary>A table cell for the machine that pushed a version: its name, with <see cref="UnregisteredNote"/> under the table for an unregistered one.</summary>
    public static string Cell(RegistryProvenance? provenance, CliTable table) => Cell(PushedBy(provenance), table);

    /// <summary>A table cell for a machine <paramref name="label"/> names, with <see cref="UnregisteredNote"/> under the table when it is unregistered; a muted dash for none.</summary>
    public static string Cell(string? label, CliTable table) =>
        label is null ? $"[{Theme.Muted}]-[/]"
        : Spectre.Console.Markup.Escape(label) + (NamesUnregistered(label) ? table.Note(UnregisteredNote) : "");

    private static string Short(Guid id) => SessionsPresenter.Short(id.ToString());
}
