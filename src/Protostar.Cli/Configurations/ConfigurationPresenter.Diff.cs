using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Registry;
using Spectre.Console;

namespace Protostar.Cli.Configurations;

/// <summary>The console face of <c>configs diff</c>: each entry that differs, setting by setting, rather than as JSON.</summary>
/// <remarks>
/// <para>
/// A value is shown as its parts (council wave 5: the permissions read as a wall of JSON). An object is read key by key, a
/// part's path joined with <c>.</c>; a list of plain values (<c>permissions.allow</c>) as a set, so one rule added shows as
/// that rule; any other list by position, <c>hooks[0].command</c>. Only the parts that differ are listed, with the unified
/// diff's marks: <c>-</c> for the left side's value, <c>+</c> for the right's, and after each, in words, which side has it
/// ("only on laptop" when the other side lacks it). The words say it all without colour; on a terminal the marks are red and
/// green, as in a file's line diff, and the sides muted.
/// </para>
/// <para>The registry decides which entries differ (ADR 0007); this only shows how. <c>--json</c> prints the registry's answer as it came.</para>
/// </remarks>
internal static partial class ConfigurationPresenter
{
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Values longer than this are not padded to line up the side after them, so one long command does not push every line out.
    private const int AlignUpTo = 40;

    /// <summary>The lines of <c>configs diff</c> as markup, a blank string for a blank line.</summary>
    internal static List<string> DiffLines(ConfigDiff diff)
    {
        var left = SideName(diff.Left);
        var right = SideName(diff.Right);
        var lines = new List<string> { $"Comparing {SideTitle(diff.Left)} with {SideTitle(diff.Right)}." };

        foreach (var (change, heading) in new[] { ("only-left", $"Only on {left}:"), ("only-right", $"Only on {right}:"), ("changed", "Different:") })
        {
            var entries = diff.Entries.Where(e => e.Change == change).ToList();
            if (entries.Count == 0)
                continue;

            lines.Add("");
            lines.Add(Markup.Escape(heading));
            foreach (var entry in entries)
            {
                if (change == "changed")
                    lines.AddRange(Changed(entry, left, right));
                else
                    lines.AddRange(OneSide((entry.Left ?? entry.Right)!, entry.Key));

                lines.AddRange(entry.MachineSpecific.Select(mark =>
                    $"    [{Theme.Warn}]machine-specific on {Markup.Escape(mark.Side == "left" ? left : right)}: {Markup.Escape(mark.Reason)}[/]"));
            }
        }

        var counts = new[]
        {
            (diff.Entries.Count(e => e.Change == "only-left"), $"only on {left}"),
            (diff.Entries.Count(e => e.Change == "only-right"), $"only on {right}"),
            (diff.Entries.Count(e => e.Change == "changed"), "different"),
            (diff.Equal, "the same"),
        }.Where(c => c.Item1 > 0).Select(c => $"{c.Item1} {c.Item2}");
        var marked = diff.Entries.Count(e => e.MachineSpecific.Count > 0);
        lines.Add("");
        lines.Add(diff.Entries.Count == 0
            ? $"{Theme.Done}No differences: {diff.Equal} {(diff.Equal == 1 ? "entry is" : "entries are")} the same."
            : $"{Theme.Done}{Markup.Escape(string.Join(", ", counts))}." + (marked > 0 ? $" {marked} tied to {(marked == 1 ? "its" : "their")} machine." : ""));
        return lines;

        static string SideName(ConfigDiffSide side) => side.Configuration ?? (side.Version is null ? "this machine" : side.MachineName!);

        static string SideTitle(ConfigDiffSide side) => side switch
        {
            { Configuration: { } named } => $"the configuration [{Theme.Accent}]{Markup.Escape(named)}[/] (version {side.Version})",
            { Version: { } version } => $"[{Theme.Accent}]{Markup.Escape(side.MachineName!)}[/] ({Markup.Escape(side.OperatingSystem)}, version {version})",
            _ => Now(side),
        };

        static string Now(ConfigDiffSide side) => side.MachineName is null or "this machine"
            ? $"this machine as it is now ({Markup.Escape(side.OperatingSystem)}, not stored)"
            : $"this machine as it is now ([{Theme.Accent}]{Markup.Escape(side.MachineName)}[/], {Markup.Escape(side.OperatingSystem)}, not stored)";
    }

    // An entry on one side only: a plain value on the key's line, anything else as its parts under it.
    private static IEnumerable<string> OneSide(JsonObject entry, string key)
    {
        var parts = Parts(entry);
        if (parts is [{ Path: "" } only])
            return [$"  {Markup.Escape(key)}  {Shown(only)}"];

        var width = parts.Max(p => p.Path.Length);
        string? previous = null;
        var lines = new List<string> { $"  {Markup.Escape(key)}" };
        foreach (var part in parts)
        {
            // A list's later items under its first, so the path is read once.
            var path = part.InList && part.Path == previous ? "" : part.Path;
            previous = part.Path;
            lines.Add($"    {Markup.Escape(path.PadRight(width))}  {Shown(part)}");
        }

        return lines;
    }

    // An entry on both sides: a file's line diff when the registry made one, otherwise each part that differs, left then right.
    private static IEnumerable<string> Changed(ConfigDiffEntry entry, string left, string right)
    {
        var lines = new List<string> { $"  {Markup.Escape(entry.Key)}" };
        if (entry.TextDiff is { Length: > 0 } text)
        {
            lines.AddRange(text.TrimEnd('\n').Split('\n').Select(line => $"    {DiffLine(line)}"));
            return lines;
        }

        var ours = Parts(entry.Left!);
        var theirs = Parts(entry.Right!);
        var rows = new List<(char Mark, Part Part, string Where)>();
        foreach (var path in ours.Concat(theirs).Select(p => p.Path).Distinct(StringComparer.Ordinal))
        {
            var mine = ours.Where(p => p.Path == path).ToList();
            var other = theirs.Where(p => p.Path == path).ToList();
            var onlyMine = Without(mine, other);
            var onlyOther = Without(other, mine);

            // "only on" when the other side has nothing there: no such key, or a list without that item.
            rows.AddRange(onlyMine.Select(p => ('-', p, other.Count == 0 || p.InList ? $"only on {left}" : $"on {left}")));
            rows.AddRange(onlyOther.Select(p => ('+', p, mine.Count == 0 || p.InList ? $"only on {right}" : $"on {right}")));
        }

        // A file the registry could not diff line by line differs in bytes the parts do not show: its hash says which.
        if (rows.Count == 0 || entry.Kind == "file")
        {
            rows.Clear();
            rows.Add(('-', new Part("", FileOrValue(entry.Left!), Muted: true, InList: false), $"on {left}"));
            rows.Add(('+', new Part("", FileOrValue(entry.Right!), Muted: true, InList: false), $"on {right}"));
        }

        var pathWidth = rows.Max(r => r.Part.Path.Length);
        var valueWidth = rows.Max(r => r.Part.Text.Length) is var widest and <= AlignUpTo ? widest : 0;
        foreach (var (mark, part, where) in rows)
        {
            var colour = mark == '-' ? Theme.Fail : Theme.Ok;
            var path = pathWidth == 0 ? "" : $"{Markup.Escape(part.Path.PadRight(pathWidth))}  ";
            var pad = new string(' ', Math.Max(0, valueWidth - part.Text.Length));
            lines.Add($"    [{colour}]{mark}[/] {path}{Shown(part)}{pad}  [{Theme.Muted}]{Markup.Escape(where)}[/]");
        }

        return lines;

        static string FileOrValue(JsonObject side) => side["kind"]?.GetValue<string>() == "file" && side["sha256"]?.GetValue<string>() is { Length: >= 12 } sha
            ? $"{FileText(side)}, sha256 {sha[..12]}"
            : string.Join(", ", Parts(side).Select(p => p.Text));
    }

    // The parts of one side that the other lacks, counting repeats.
    private static List<Part> Without(List<Part> these, List<Part> those)
    {
        var left = those.Select(p => p.Text).ToList();
        var rest = new List<Part>();
        foreach (var part in these)
        {
            if (!left.Remove(part.Text))
                rest.Add(part);
        }

        return rest;
    }

    /// <summary>One plain value inside an entry: where it is, and how it reads.</summary>
    /// <param name="Path">Keys joined with <c>.</c>, a position as <c>[0]</c>; empty for the entry's whole value.</param>
    /// <param name="Text">The value as it reads: a string as it is, anything else as JSON.</param>
    /// <param name="Muted">Not a value but what stands for one: held back, a file's size.</param>
    /// <param name="InList">An item of a list of plain values, compared as one of a set.</param>
    private sealed record Part(string Path, string Text, bool Muted, bool InList);

    private static string Shown(Part part) => part.Muted ? $"[{Theme.Muted}]{Markup.Escape(part.Text)}[/]" : Markup.Escape(part.Text);

    // An entry's value as its parts, in the order written.
    private static List<Part> Parts(JsonObject entry)
    {
        if (IsHeld(entry))
            return [new Part("", HeldText(entry), Muted: true, InList: false)];
        if (entry["kind"]?.GetValue<string>() == "file")
            return [new Part("", FileText(entry), Muted: true, InList: false)];

        var parts = new List<Part>();
        Walk(entry["value"], "", inList: false);
        return parts;

        void Walk(JsonNode? node, string path, bool inList)
        {
            switch (node)
            {
                case JsonObject held when IsHeld(held):
                    parts.Add(new Part(path, HeldText(held), Muted: true, inList));
                    break;
                case JsonObject { Count: > 0 } obj:
                    foreach (var (name, child) in obj)
                        Walk(child, path.Length == 0 ? name : $"{path}.{name}", inList: false);
                    break;
                case JsonArray { Count: > 0 } list when list.All(n => n is null or JsonValue):
                    foreach (var item in list)
                        Walk(item, path, inList: true);
                    break;
                case JsonArray { Count: > 0 } list:
                    for (var i = 0; i < list.Count; i++)
                        Walk(list[i], $"{path}[{i}]", inList: false);
                    break;
                default:
                    parts.Add(new Part(path, Literal(node), Muted: false, inList));
                    break;
            }
        }
    }

    private static bool IsHeld(JsonObject node) => node["heldBack"] is JsonValue held && held.TryGetValue<bool>(out var isHeld) && isHeld;

    private static string HeldText(JsonObject node) => node["secretType"] is { } type ? $"held back ({type})" : "held back";

    private static string FileText(JsonObject entry) =>
        $"a file, {Convert.ToInt64(entry["size"]?.ToString() ?? "0", CultureInfo.InvariantCulture)} bytes{(entry["executable"] is JsonValue x && x.TryGetValue<bool>(out var on) && on ? ", executable" : "")}";

    // A string as it is, unless it would read as another value (empty, a number, true, false, null): then quoted, as is anything else's JSON.
    private static string Literal(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            var plain = text.Length > 0 && text.Trim() == text && text is not ("true" or "false" or "null")
                && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) && text[0] is not ('{' or '[' or '"');
            return plain ? text : JsonSerializer.Serialize(text, Compact);
        }

        return node?.ToJsonString(Compact) ?? "null";
    }
}
