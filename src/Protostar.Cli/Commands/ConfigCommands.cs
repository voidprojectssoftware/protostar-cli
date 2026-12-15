using System.ComponentModel;
using Protostar.Cli.Capture;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Install;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>The option every <c>protostar config</c> command takes.</summary>
internal class ConfigSettings : CommandSettings
{
    [CommandOption("--registry <URL>")]
    [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
    public string? Registry { get; init; }
}

/// <summary>Settings of a command about one named configuration or one machine's snapshot.</summary>
/// <remarks>A bare name is a configuration and a machine is always <c>--machine</c> (ADR 0004), so neither reserves names from the other.</remarks>
internal class ConfigTargetSettings : ConfigSettings
{
    [CommandArgument(0, "[NAME]")]
    [Description("A named configuration, as `protostar configs list` shows them.")]
    public string? Name { get; init; }

    [CommandOption("--machine <MACHINE>")]
    [Description("A machine's snapshot instead, by the machine's name or id, as `protostar configs list` shows them.")]
    public string? Machine { get; init; }

    [CommandOption("--id <ID>")]
    [Description("A machine's snapshot instead, by the snapshot's own id, as `protostar configs list --json` gives it.")]
    public string? Id { get; init; }

    /// <summary>What names a machine's snapshot: <c>--id</c>, or the machine's name or id.</summary>
    public string? Snapshot => Id ?? Machine;

    /// <summary>The configuration or snapshot named.</summary>
    public ConfigSide Side => Name is { } name ? ConfigSide.Named(name) : ConfigSide.OfMachine(Snapshot!);

    /// <summary>The refusal when none of a configuration, <c>--machine</c> or <c>--id</c> was given.</summary>
    internal const string NoneGiven = "Name a configuration, or a machine with --machine NAME (or its snapshot with --id ID). `protostar configs list` shows them.";

    /// <summary>The refusal when more than one of a configuration, <c>--machine</c> or <c>--id</c> was given.</summary>
    internal const string MoreThanOneGiven = "Name a configuration, or a machine with --machine NAME (or its snapshot with --id ID), not both.";

    public override ValidationResult Validate() =>
        new[] { Name, Machine, Id }.Count(v => !string.IsNullOrWhiteSpace(v)) switch
        {
            0 => ValidationResult.Error(NoneGiven),
            > 1 => ValidationResult.Error(MoreThanOneGiven),
            _ => Id is not null && !Guid.TryParse(Id, out _)
                ? ValidationResult.Error($"--id needs a snapshot's full id, such as {Guid.Empty}; `protostar configs list --json` gives them.")
                : ValidationResult.Success(),
        };
}

/// <summary><c>protostar configs push</c>: backs up this machine's Claude Code setup as its snapshot.</summary>
/// <remarks>
/// With the hidden <c>--from-hook</c> it is the background push the capture hook starts at <c>SessionEnd</c> when the setup
/// changed (see <see cref="BackgroundPush"/>): detached, and writing to <c>capture.log</c> instead of the console.
/// </remarks>
internal sealed class ConfigPushCommand : AsyncCommand<ConfigPushCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigPushCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : ConfigSettings
    {
        [CommandOption("--harness-home <DIR>")]
        [Description("Read Claude Code's setup from this folder instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--from-hook", IsHidden = true)]
        [Description("Run as the capture hook's background push: detached, output to capture.log.")]
        public bool FromHook { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        if (settings.FromHook)
            return await PushFromHookAsync(settings, cancellation);

        var pushed = await Waiting.ForAsync($"Backing up this machine's setup to {Waiting.Registry(settings.Registry)}", () => _config.PushAsync(settings.Registry, settings.HarnessHome, cancellation));
        CapturePresenter.RecordSettled(pushed, CaptureRecords.Append);
        return ConfigurationPresenter.RenderPushed(pushed, _catalog);
    }

    // The background push a capture hook starts when this machine's setup changed: silent, exit 0.
    [HookMode("--from-hook")]
    private async Task<int> PushFromHookAsync(Settings settings, CancellationToken cancellation)
    {
        BackgroundPush.DetachFromTerminal();
        LoadedProgram.LoadAll();
        return CapturePresenter.RenderBackgroundConfigPush(
            await _config.PushAsync(settings.Registry, settings.HarnessHome, cancellation), _catalog, TextWriter.Null, CaptureLog.Append, CaptureRecords.AppendFromHook);
    }
}

/// <summary><c>protostar configs list</c>: every machine's snapshot, and the named configurations.</summary>
internal sealed class ConfigListCommand : AsyncCommand<ConfigListCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IMachineIdentity _machine;
    private readonly IHarnessCatalog _catalog;

    public ConfigListCommand(IConfigurationService config, IMachineIdentity machine, IHarnessCatalog catalog) => (_config, _machine, _catalog) = (config, machine, catalog);

    public sealed class Settings : ConfigSettings
    {
        [CommandOption("--json")]
        [Description("Print a JSON object with one record per snapshot and per configuration instead of tables.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var listed = await Waiting.ForAsync($"Looking for setups on {Waiting.Registry(settings.Registry)}", () => _config.ListAllAsync(settings.Registry, cancellation));
        return ConfigurationPresenter.RenderList(listed, settings.Json, _machine.Get().Id, _catalog);
    }
}

/// <summary><c>protostar configs show NAME | --machine M</c>: one configuration or machine's snapshot, with secrets redacted.</summary>
internal sealed class ConfigShowCommand : AsyncCommand<ConfigShowCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigShowCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : ConfigTargetSettings
    {
        [CommandOption("--version <N>")]
        [Description("Show this version instead of the current one.")]
        public int? Version { get; init; }

        [CommandOption("--json")]
        [Description("Print it as JSON: the configuration or machine, the version and the document with every entry.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var looking = $"Looking for {(settings.Name is null ? "the snapshot" : "the configuration")} on {Waiting.Registry(settings.Registry)}";
        if (settings.Name is { } name)
            return ConfigurationPresenter.RenderShowConfiguration(await Waiting.ForAsync(looking, () => _config.ShowConfigurationAsync(settings.Registry, name, settings.Version, cancellation)), settings.Json, _catalog);
        return ConfigurationPresenter.RenderShow(await Waiting.ForAsync(looking, () => _config.ShowAsync(settings.Registry, settings.Snapshot!, settings.Version, cancellation)), settings.Json, _catalog);
    }
}

/// <summary><c>protostar configs diff A [B]</c>: the registry's comparison of two sides, each a configuration or <c>--machine M</c>, or of one with this machine as it is now.</summary>
internal sealed class ConfigDiffCommand : AsyncCommand<ConfigDiffCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigDiffCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : ConfigSettings
    {
        [CommandArgument(0, "[NAME]")]
        [Description("A named configuration, as `protostar configs list` shows them. Sides are compared in the order given, names and --machine alike.")]
        public string[] Names { get; init; } = [];

        [CommandOption("--machine <MACHINE>")]
        [Description("A machine, by name or id, as `protostar configs list` shows them. Give two sides to compare them; one to compare it with this machine as it is now.")]
        public string[] Machines { get; init; } = [];

        [CommandOption("--harness-home <DIR>")]
        [Description("Read this machine's Claude Code setup from this folder instead of ~/.claude, when it is a side.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--json")]
        [Description("Print the registry's comparison as JSON.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() => Names.Length + Machines.Length is 1 or 2
            ? ValidationResult.Success()
            : ValidationResult.Error("Name one side (a configuration, or --machine NAME) to compare it with this machine, or two to compare them.");

        /// <summary>The sides in the order they were typed, read from the command line, since names and options are parsed apart.</summary>
        public IReadOnlyList<ConfigSide> Sides(IReadOnlyList<string> args)
        {
            var names = new List<string>(Names);
            var machines = new List<string>(Machines);
            var sides = new List<ConfigSide>();
            var start = args.ToList().FindIndex(a => a == "diff") + 1;
            for (var i = start; i < args.Count; i++)
            {
                var arg = args[i];
                if (arg == "--machine" && i + 1 < args.Count && machines.Remove(args[i + 1]))
                    sides.Add(ConfigSide.OfMachine(args[++i]));
                else if (arg.StartsWith("--machine=", StringComparison.Ordinal) && machines.Remove(arg["--machine=".Length..]))
                    sides.Add(ConfigSide.OfMachine(arg["--machine=".Length..]));
                else if (arg is "--registry" or "--harness-home")
                    i++;
                else if (!arg.StartsWith('-') && names.Remove(arg))
                    sides.Add(ConfigSide.Named(arg));
            }

            // Anything the walk could not place keeps the order Spectre gave it.
            return [.. sides, .. names.Select(ConfigSide.Named), .. machines.Select(ConfigSide.OfMachine)];
        }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ConfigurationPresenter.RenderDiff(
            await Waiting.ForAsync($"Comparing setups on {Waiting.Registry(settings.Registry)}", () => _config.DiffAsync(settings.Registry, settings.HarnessHome, settings.Sides(context.Arguments), cancellation)),
            settings.Json, _catalog);
}

/// <summary><c>protostar configs pull NAME | --machine M</c>: applies a configuration or another machine's setup to this one, after a preview and a question.</summary>
internal sealed class ConfigPullCommand : AsyncCommand<ConfigPullCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigPullCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : ConfigTargetSettings
    {
        [CommandOption("--harness-home <DIR>")]
        [Description("Apply to the Claude Code setup in this folder instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("-y|--yes")]
        [Description("Write without asking, entries tied to another machine included. Needed when input is not a terminal.")]
        public bool Yes { get; init; }

        [CommandOption("--force")]
        [Description("In a conflict, an entry changed both here and in the source since the last pull, write the source's side.")]
        public bool Force { get; init; }

        [CommandOption("--verbose")]
        [Description("Show each entry by its key with its value in full, instead of in words.")]
        public bool Verbose { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var planned = await Waiting.ForAsync(
            $"Comparing this machine with {settings.Name ?? settings.Snapshot} on {Waiting.Registry(settings.Registry)}",
            () => _config.PlanPullAsync(settings.Registry, settings.HarnessHome, settings.Side, cancellation));
        if (ConfigurationPresenter.RenderPullPlan(planned, _catalog) is { } stopped)
            return stopped;

        var (exit, flagged) = ConfigurationPresenter.ConfirmPull(planned.Value!, settings.Yes, !Terminal.CanAsk, settings.Force, settings.Verbose);
        if (exit is { } code)
            return code;
        var pulled = _config.ApplyPull(planned.Value!, settings.Force, flagged);

        // What was written is backed up in the same run, so `status` reads it as in step and `sync` has nothing to send.
        var backup = pulled.Outcomes.Any(o => o.Done)
            ? await Waiting.ForAsync($"Backing up this machine's setup to {Waiting.Registry(settings.Registry)}", () => _config.BackUpAsync(settings.Registry, settings.HarnessHome, cancellation))
            : null;
        if (backup is not null)
            CapturePresenter.RecordSettled(backup, CaptureRecords.Append);
        return ConfigurationPresenter.RenderPulled(pulled, backup, _catalog);
    }
}

/// <summary><c>protostar configs create NAME</c>: a new named configuration, copied from a machine's snapshot or from a document.</summary>
internal sealed class ConfigCreateCommand : AsyncCommand<ConfigCreateCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigCreateCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : ConfigSettings
    {
        [CommandArgument(0, "<NAME>")]
        [Description("The new configuration's name, such as global.")]
        public string Name { get; init; } = "";

        [CommandOption("--from-machine <MACHINE>")]
        [Description("Copy this machine's current snapshot, by the machine's name or id. Later changes on that machine do not change the copy.")]
        public string? FromMachine { get; init; }

        [CommandOption("--from <FILE>")]
        [Description($"Take the document from FILE, or from standard input with `{Draft.FromStandardInput}`: JSON as `configs show --json` prints a document. Env and header values are refused; write each as {{\"heldBack\": true}}.")]
        public string? From { get; init; }

        public override ValidationResult Validate() => (FromMachine is null) == (From is null)
            ? ValidationResult.Error("Say where it starts: --from-machine MACHINE, or --from FILE (--from=- for standard input).")
            : ValidationResult.Success();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        byte[]? document = null;
        if (settings.From is { } from)
        {
            var (read, problem) = Draft.ReadFrom(from);
            if (read is null)
                return ConfigurationPresenter.RenderEditorProblem(problem!, null);
            document = read;
        }

        return ConfigurationPresenter.RenderSaved(
            await Waiting.ForAsync($"Creating the configuration on {Waiting.Registry(settings.Registry)}", () => _config.CreateAsync(settings.Registry, settings.Name, settings.FromMachine, document, cancellation)),
            null, _catalog);
    }
}

/// <summary><c>protostar configs edit NAME</c>: edits a named configuration's document in a text editor, or from <c>--from</c>, and stores it based on the version downloaded.</summary>
internal sealed class ConfigEditCommand : AsyncCommand<ConfigEditCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly ITextEditor _editor;
    private readonly IHarnessCatalog _catalog;

    public ConfigEditCommand(IConfigurationService config, ITextEditor editor, IHarnessCatalog catalog) => (_config, _editor, _catalog) = (config, editor, catalog);

    public sealed class Settings : ConfigSettings
    {
        [CommandArgument(0, "<NAME>")]
        [Description("The configuration's name.")]
        public string Name { get; init; } = "";

        [CommandOption("--from <FILE>")]
        [Description($"Take the new document from FILE, or from standard input with `{Draft.FromStandardInput}`, instead of opening an editor. It is based on the current version.")]
        public string? From { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var start = await Waiting.ForAsync($"Downloading the configuration from {Waiting.Registry(settings.Registry)}", () => _config.StartEditAsync(settings.Registry, settings.Name, cancellation));
        if (ConfigurationPresenter.RenderEditStart(start, _catalog) is { } stopped)
            return stopped;

        var draft = start.Value!;
        if (settings.From is { } from)
        {
            var (read, problem) = Draft.ReadFrom(from);
            if (read is null)
            {
                Draft.Discard(draft.Path);
                return ConfigurationPresenter.RenderEditorProblem(problem!, null);
            }

            File.WriteAllBytes(draft.Path, read);
        }
        else if (_editor.Edit(draft.Path) is { } problem)
        {
            return ConfigurationPresenter.RenderEditorProblem(problem, Draft.KeepIfChanged(draft.Path, draft.Original));
        }

        return ConfigurationPresenter.RenderSaved(
            await Waiting.ForAsync($"Saving the configuration to {Waiting.Registry(settings.Registry)}", () => _config.FinishEditAsync(settings.Registry, draft, cancellation)),
            draft, _catalog);
    }
}

/// <summary><c>protostar configs rename OLD NEW</c>: renames a named configuration, keeping its versions.</summary>
internal sealed class ConfigRenameCommand : AsyncCommand<ConfigRenameCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigRenameCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : ConfigSettings
    {
        [CommandArgument(0, "<OLD>")]
        [Description("The configuration's name now.")]
        public string Name { get; init; } = "";

        [CommandArgument(1, "<NEW>")]
        [Description("The name it takes.")]
        public string NewName { get; init; } = "";
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ConfigurationPresenter.RenderRenamed(
            settings.Name, settings.NewName,
            await Waiting.ForAsync($"Renaming the configuration on {Waiting.Registry(settings.Registry)}", () => _config.RenameAsync(settings.Registry, settings.Name, settings.NewName, cancellation)),
            _catalog);
}

/// <summary><c>protostar configs delete NAME | --machine M</c>: deletes a named configuration, or drops a machine's snapshot and its history, after asking.</summary>
internal sealed class ConfigDeleteCommand : AsyncCommand<ConfigDeleteCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigDeleteCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : ConfigTargetSettings
    {
        [CommandOption("-y|--yes")]
        [Description("Delete without asking. Needed when input is not a terminal.")]
        public bool Yes { get; init; }

        [CommandOption("--json")]
        [Description("Print what was deleted as JSON, the record `configs list --json` prints for it with its type, for agents and scripts. Needs --yes, as nothing is asked.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() =>
            Json && !Yes ? ValidationResult.Error("--json needs --yes: nothing is asked, and a delete cannot be undone.") : base.Validate();
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        if (settings.Name is { } name)
        {
            var named = await Waiting.ForAsync($"Looking for the configuration on {Waiting.Registry(settings.Registry)}", () => _config.FindConfigurationAsync(settings.Registry, name, cancellation, write: true));
            if (ConfigurationPresenter.ConfirmDeleteConfiguration(named, settings.Yes, !Terminal.CanAsk, _catalog, settings.Json) is { } halted)
                return halted;
            return ConfigurationPresenter.RenderDeletedConfiguration(
                named.Value!,
                await Waiting.ForAsync($"Deleting the configuration from {Waiting.Registry(settings.Registry)}", () => _config.DeleteConfigurationAsync(settings.Registry, name, cancellation)),
                _catalog, settings.Json);
        }

        var found = await Waiting.ForAsync($"Looking for the snapshot on {Waiting.Registry(settings.Registry)}", () => _config.FindAsync(settings.Registry, settings.Snapshot!, cancellation));
        if (ConfigurationPresenter.ConfirmDelete(found, settings.Yes, !Terminal.CanAsk, _catalog, settings.Json) is { } stopped)
            return stopped;
        return ConfigurationPresenter.RenderDeleted(
            found.Value!,
            await Waiting.ForAsync($"Deleting the snapshot from {Waiting.Registry(settings.Registry)}", () => _config.DeleteAsync(settings.Registry, found.Value!.MachineId, cancellation)),
            _catalog, settings.Json);
    }
}

/// <summary><c>protostar configs secrets</c>: fills in, from hidden prompts, the held-back values this machine lacks.</summary>
internal sealed class ConfigSecretsCommand : Command<ConfigSecretsCommand.Settings>
{
    private readonly IConfigurationService _config;

    public ConfigSecretsCommand(IConfigurationService config) => _config = config;

    public sealed class Settings : CommandSettings
    {
        [CommandOption("--harness-home <DIR>")]
        [Description("Fill in the Claude Code setup in this folder instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--json")]
        [Description("Print the missing values' names and places as JSON, and ask nothing. Never prints a value.")]
        public bool Json { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var found = _config.FindSecrets(settings.HarnessHome);
        if (ConfigurationPresenter.RenderSecrets(found, settings.Json, !Terminal.CanType) is { } stopped)
            return stopped;
        return ConfigurationPresenter.RenderSecretsWritten(_config.WriteSecrets(found!, ConfigurationPresenter.AskSecrets(found!)));
    }
}
