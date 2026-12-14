using System.ComponentModel;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>The option every <c>protostar configs</c> command takes.</summary>
internal class ConfigSettings : CommandSettings
{
    [CommandOption("--registry <URL>")]
    [Description("Registry base URL. Defaults to $PROTOSTAR_REGISTRY_URL, then the registry saved by setup or auth login, then the built-in dev default.")]
    public string? Registry { get; init; }
}

/// <summary>Settings of a command about one machine's snapshot.</summary>
internal class MachineConfigSettings : ConfigSettings
{
    [CommandOption("--machine <MACHINE>")]
    [Description("The machine, by name or id, as `protostar configs list` shows them.")]
    public string? Machine { get; init; }

    public override ValidationResult Validate() =>
        string.IsNullOrWhiteSpace(Machine) ? ValidationResult.Error("Name the machine with --machine NAME.") : ValidationResult.Success();
}

/// <summary><c>protostar configs push</c>: backs up this machine's Claude Code setup as its snapshot.</summary>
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
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ConfigurationPresenter.RenderPushed(
            await Waiting.ForAsync($"Backing up this machine's setup to {Waiting.Registry(settings.Registry)}", () => _config.PushAsync(settings.Registry, settings.HarnessHome, cancellation)), _catalog);
}

/// <summary><c>protostar configs list</c>: every machine's snapshot.</summary>
internal sealed class ConfigListCommand : AsyncCommand<ConfigListCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IMachineIdentity _machine;
    private readonly IHarnessCatalog _catalog;

    public ConfigListCommand(IConfigurationService config, IMachineIdentity machine, IHarnessCatalog catalog) => (_config, _machine, _catalog) = (config, machine, catalog);

    public sealed class Settings : ConfigSettings
    {
        [CommandOption("--json")]
        [Description("Print a JSON object with one record per snapshot instead of a table.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var listed = await Waiting.ForAsync($"Looking for snapshots on {Waiting.Registry(settings.Registry)}", () => _config.ListAsync(settings.Registry, cancellation));
        return ConfigurationPresenter.RenderList(listed, settings.Json, _machine.Get().Id, _catalog);
    }
}

/// <summary><c>protostar configs show --machine M</c>: one machine's snapshot, with secrets redacted.</summary>
internal sealed class ConfigShowCommand : AsyncCommand<ConfigShowCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigShowCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : MachineConfigSettings
    {
        [CommandOption("--version <N>")]
        [Description("Show this version instead of the current one.")]
        public int? Version { get; init; }

        [CommandOption("--json")]
        [Description("Print the snapshot as JSON: the machine, the version and the document with every entry.")]
        public bool Json { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ConfigurationPresenter.RenderShow(
            await Waiting.ForAsync($"Looking for the snapshot on {Waiting.Registry(settings.Registry)}", () => _config.ShowAsync(settings.Registry, settings.Machine!, settings.Version, cancellation)),
            settings.Json, _catalog);
}

/// <summary><c>protostar configs diff --machine A [--machine B]</c>: the registry's comparison of two machines, or of one with this machine as it is now.</summary>
internal sealed class ConfigDiffCommand : AsyncCommand<ConfigDiffCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigDiffCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : ConfigSettings
    {
        [CommandOption("--machine <MACHINE>")]
        [Description("A machine, by name or id, as `protostar configs list` shows them. Give it twice to compare two machines; once to compare one with this machine as it is now.")]
        public string[] Machines { get; init; } = [];

        [CommandOption("--harness-home <DIR>")]
        [Description("Read this machine's Claude Code setup from this folder instead of ~/.claude, when it is a side.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--json")]
        [Description("Print the registry's comparison as JSON.")]
        public bool Json { get; init; }

        public override ValidationResult Validate() => Machines.Length is 1 or 2
            ? ValidationResult.Success()
            : ValidationResult.Error("Name one machine with --machine to compare it with this one, or two to compare them.");
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation) =>
        ConfigurationPresenter.RenderDiff(
            await Waiting.ForAsync($"Comparing setups on {Waiting.Registry(settings.Registry)}", () => _config.DiffAsync(settings.Registry, settings.HarnessHome, settings.Machines, cancellation)),
            settings.Json, _catalog);
}

/// <summary><c>protostar configs pull --machine M</c>: applies another machine's setup to this one, after a preview and a question.</summary>
internal sealed class ConfigPullCommand : AsyncCommand<ConfigPullCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigPullCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : MachineConfigSettings
    {
        [CommandOption("--harness-home <DIR>")]
        [Description("Apply to the Claude Code setup in this folder instead of ~/.claude.")]
        public string? HarnessHome { get; init; }

        [CommandOption("-y|--yes")]
        [Description("Write without asking, entries tied to the other machine included. Needed when input is not a terminal.")]
        public bool Yes { get; init; }

        [CommandOption("--force")]
        [Description("In a conflict, an entry changed both here and on the other machine since the last pull, write the other machine's side.")]
        public bool Force { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var planned = await Waiting.ForAsync(
            $"Comparing this machine with {settings.Machine} on {Waiting.Registry(settings.Registry)}",
            () => _config.PlanPullAsync(settings.Registry, settings.HarnessHome, settings.Machine!, cancellation));
        if (ConfigurationPresenter.RenderPullPlan(planned, settings.Force, _catalog) is { } stopped)
            return stopped;

        var (exit, flagged) = ConfigurationPresenter.ConfirmPull(planned.Value!, settings.Yes, Console.IsInputRedirected, settings.Force);
        if (exit is { } code)
            return code;
        return ConfigurationPresenter.RenderPulled(_config.ApplyPull(planned.Value!, settings.Force, flagged));
    }
}

/// <summary><c>protostar configs delete --machine M</c>: drops a machine's snapshot and its history, after asking.</summary>
internal sealed class ConfigDeleteCommand : AsyncCommand<ConfigDeleteCommand.Settings>
{
    private readonly IConfigurationService _config;
    private readonly IHarnessCatalog _catalog;

    public ConfigDeleteCommand(IConfigurationService config, IHarnessCatalog catalog) => (_config, _catalog) = (config, catalog);

    public sealed class Settings : MachineConfigSettings
    {
        [CommandOption("-y|--yes")]
        [Description("Delete without asking. Needed when input is not a terminal.")]
        public bool Yes { get; init; }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var found = await Waiting.ForAsync($"Looking for the snapshot on {Waiting.Registry(settings.Registry)}", () => _config.FindAsync(settings.Registry, settings.Machine!, cancellation));
        if (ConfigurationPresenter.ConfirmDelete(found, settings.Yes, Console.IsInputRedirected, _catalog) is { } stopped)
            return stopped;
        return ConfigurationPresenter.RenderDeleted(
            found.Value!,
            await Waiting.ForAsync($"Deleting the snapshot from {Waiting.Registry(settings.Registry)}", () => _config.DeleteAsync(settings.Registry, found.Value!.MachineId, cancellation)),
            _catalog);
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
        if (ConfigurationPresenter.RenderSecrets(found, settings.Json, Console.IsInputRedirected) is { } stopped)
            return stopped;
        return ConfigurationPresenter.RenderSecretsWritten(_config.WriteSecrets(found!, ConfigurationPresenter.AskSecrets(found!)));
    }
}
