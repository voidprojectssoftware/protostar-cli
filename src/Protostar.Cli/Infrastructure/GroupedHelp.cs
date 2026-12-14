using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;

namespace Protostar.Cli.Infrastructure;

/// <summary>A heading in the root help and the top-level commands listed under it, in order.</summary>
internal sealed record HelpGroup(string Heading, IReadOnlyList<string> Commands);

/// <summary>A section at the end of one top-level command's help: a heading, a sentence, and lines to copy, never wrapped.</summary>
internal sealed record HelpSection(string Heading, string Text, IReadOnlyList<string> Lines);

/// <summary>An environment variable the root help lists, and what it does.</summary>
internal sealed record HelpVariable(string Name, string Description);

/// <summary>An exit code the root help lists, and what it means.</summary>
internal sealed record HelpExitCode(string Code, string Meaning);

/// <summary>Spectre's help, with the root's commands listed under headings instead of in one block.</summary>
/// <remarks>
/// Spectre.Console.Cli has no command groups, so only the commands section of the root help is drawn here; every other
/// section, and the help of every subcommand, is Spectre's own. A visible command no group names is listed under
/// "Other" rather than left out, so a new command is never missing from help. Hidden commands and aliases stay out.
/// The root help ends with the environment variables protostar reads, since nothing else on the command line names them,
/// then the exit codes, so a script's author finds them where they look first (council wave 4).
/// The root help opens with <see cref="Tagline"/> and the command to start with, above the usage.
/// </remarks>
internal sealed class GroupedHelp : HelpProvider
{
    private readonly IReadOnlyList<HelpGroup> _groups;
    private readonly IReadOnlyList<HelpVariable> _environment;
    private readonly CommandStyle? _style;
    private readonly bool _trimTrailingPeriod;

    public GroupedHelp(ICommandAppSettings settings, IReadOnlyList<HelpGroup> groups, IReadOnlyList<HelpVariable> environment)
        : base(settings)
    {
        _groups = groups;
        _environment = environment;
        _style = settings.HelpProviderStyles?.Commands;
        _trimTrailingPeriod = settings.TrimTrailingPeriod;
    }

    /// <summary>What the tool does, in one sentence, at the top of the root help; none when empty.</summary>
    public string Tagline { get; init; } = "";

    /// <summary>The command a new user starts with, named under <see cref="Tagline"/> as "Start here"; none when empty.</summary>
    public string StartHere { get; init; } = "";

    /// <summary>A section to end a top-level command's help with, by the command's name.</summary>
    /// <remarks>
    /// For lines a person copies from help, such as <c>update</c>'s install lines (cli#326): Spectre wraps option
    /// descriptions at the terminal's width, which breaks a URL in two, and these are drawn whole however wide.
    /// </remarks>
    public IReadOnlyDictionary<string, HelpSection> Sections { get; init; } = new Dictionary<string, HelpSection>();

    /// <summary>The exit codes the root help ends with; none when empty.</summary>
    public IReadOnlyList<HelpExitCode> ExitCodes { get; init; } = [];

    public override IEnumerable<IRenderable> GetHeader(ICommandModel model, ICommandInfo? command)
    {
        if (!IsRoot(command) || (Tagline.Length == 0 && StartHere.Length == 0))
            return base.GetHeader(model, command);

        var intro = new List<IRenderable>();
        if (Tagline.Length > 0)
            intro.AddRange([new Text(Tagline), Text.NewLine]);
        if (StartHere.Length > 0)
            intro.AddRange([new Paragraph().Append("Start here: ").Append(StartHere, _style?.ChildCommand), Text.NewLine]);
        return [.. base.GetHeader(model, command), .. intro, Text.NewLine];
    }

    public override IEnumerable<IRenderable> GetCommands(ICommandModel model, ICommandInfo? command)
    {
        if (!IsRoot(command))
            return base.GetCommands(model, command);

        var visible = model.Commands.Where(c => !c.IsHidden).ToList();
        var grouped = _groups
            .Select(g => (g.Heading, Commands: g.Commands
                .Select(name => visible.Find(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
                .OfType<ICommandInfo>()
                .ToList()))
            .ToList();
        var other = visible.Where(c => !grouped.Any(g => g.Commands.Contains(c))).ToList();
        if (other.Count > 0)
            grouped.Add(("Other", other));

        // One width for every group's names, so the descriptions line up down the whole list.
        var width = visible.Count == 0 ? 0 : visible.Max(c => Name(c).Length);
        var result = new List<IRenderable>();
        foreach (var (heading, commands) in grouped.Where(g => g.Commands.Count > 0))
        {
            result.Add(Text.NewLine);
            result.Add(new Text($"{heading.ToUpperInvariant()}:", _style?.Header));
            result.Add(Text.NewLine);
            var grid = new Grid();
            grid.AddColumn(new GridColumn { Padding = new Padding(4, 0, 4, 0), NoWrap = true, Width = width });
            grid.AddColumn(new GridColumn { Padding = new Padding(0) });
            foreach (var child in commands)
                grid.AddRow(NameText(child), new Text(Description(child)));
            result.Add(grid);
        }

        return result;
    }

    public override IEnumerable<IRenderable> GetFooter(ICommandModel model, ICommandInfo? command)
    {
        if (command is { Parent: null } && !IsRoot(command) && Sections.TryGetValue(command.Name, out var section))
        {
            return
            [
                Text.NewLine, new Text($"{section.Heading.ToUpperInvariant()}:", _style?.Header), Text.NewLine,
                new Padder(new Text(section.Text), new Padding(4, 0, 0, 0)),
                .. section.Lines.Select(line => new Whole("    " + line, _style?.ChildCommand)),
                .. base.GetFooter(model, command),
            ];
        }

        if (!IsRoot(command))
            return base.GetFooter(model, command);

        return
        [
            .. List("Environment", [.. _environment.Select(v => (v.Name, v.Description))]),
            .. List("Exit codes", [.. ExitCodes.Select(c => (c.Code, c.Meaning))]),
            .. base.GetFooter(model, command),
        ];
    }

    // A heading, then names and what each is, one per row, the names in the command colour; nothing when there are none.
    private IEnumerable<IRenderable> List(string heading, IReadOnlyList<(string Name, string Description)> rows)
    {
        if (rows.Count == 0)
            return [];
        var grid = new Grid();
        grid.AddColumn(new GridColumn { Padding = new Padding(4, 0, 4, 0), NoWrap = true, Width = rows.Max(r => r.Name.Length) });
        grid.AddColumn(new GridColumn { Padding = new Padding(0) });
        foreach (var (name, description) in rows)
            grid.AddRow(new Text(name, _style?.ChildCommand), new Text(description));
        return [Text.NewLine, new Text($"{heading.ToUpperInvariant()}:", _style?.Header), Text.NewLine, grid];
    }

    // One line drawn as it is, however narrow the terminal, so it can be copied whole (the terminal may fold it, never Spectre).
    private sealed class Whole(string text, Style? style) : Renderable
    {
        protected override Measurement Measure(RenderOptions options, int maxWidth) => new(text.Length, text.Length);

        protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth) =>
            [new Segment(text, style ?? Style.Plain), Segment.LineBreak];
    }

    // The root help comes with no command, or with the root's default command when the app has one.
    private static bool IsRoot(ICommandInfo? command) => command is null || (command.Parent is null && command.IsDefaultCommand);

    // What Spectre's own list shows for a command: its name and the placeholders of its required arguments.
    private static string Name(ICommandInfo command) =>
        string.Join(' ', RequiredArguments(command).Select(a => $"<{a}>").Prepend(command.Name));

    private Paragraph NameText(ICommandInfo command)
    {
        var text = new Paragraph().Append(command.Name, _style?.ChildCommand);
        foreach (var argument in RequiredArguments(command))
            text.Append(" ").Append($"<{argument}>", _style?.RequiredArgument);
        return text;
    }

    private static IEnumerable<string> RequiredArguments(ICommandInfo command) =>
        command.Parameters.OfType<ICommandArgument>().Where(a => a.IsRequired && !a.IsHidden).OrderBy(a => a.Position).Select(a => a.Value);

    private string Description(ICommandInfo command)
    {
        var description = command.Description?.TrimEnd() ?? " ";
        return _trimTrailingPeriod ? description.TrimEnd('.') : description;
    }
}
