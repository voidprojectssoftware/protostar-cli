using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Protostar.Cli;
using Protostar.Cli.Administration;
using Protostar.Cli.Agents;
using Protostar.Cli.Auth;
using Protostar.Cli.Capture;
using Protostar.Cli.Clusters;
using Protostar.Cli.Configurations;
using Protostar.Cli.Commands;
using Protostar.Cli.Commands.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Hooks;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Machines;
using Protostar.Cli.Mcp;
using Protostar.Cli.Memory;
using Protostar.Cli.Projects;
using Protostar.Cli.Registry;
using Protostar.Cli.Search;
using Protostar.Cli.Sessions;
using Protostar.Cli.Setup;
using Protostar.Cli.Skills;
using Protostar.Cli.Versions;
using Protostar.Cli.Status;
using Protostar.Cli.Sync;
using Protostar.Cli.Telemetry;
using Protostar.Cli.Update;
using Spectre.Console;
using Spectre.Console.Cli;

// Before anything touches the console: no stray `ESC[?1h ESC=` in a terminal's output (cli#348).
Terminal.QuietKeypad();

// --no-input, CI=true or PROTOSTAR_NO_INPUT=1: no command asks anything (cli#337). The option is global, so it is taken off
// the command line before anything else reads it.
args = Terminal.Configure(args);

// A bare group that lists (`protostar agents`) runs its list; one with nothing to list shows its help, both with exit 0 (cli#348).
args = BareGroups.Expand(args);

// `--help --all` adds the environment variables and exit codes to the root help; Spectre has no such option (council wave 6).
(var wholeHelp, args) = GroupedHelp.TakeAll(args);

// Business-logic services are registered in the DI container and constructor-injected into commands.
// This keeps commands thin and lets unit tests substitute fakes for the file- and network-touching
// services instead of reaching for real disk or registries.
var services = new ServiceCollection();

// Each hidden top-level alias and the command it stands for, filled in as the commands are registered below.
var commandAliases = new Dictionary<string, string>();

// Telemetry is on only when an OTLP endpoint is configured (ADR 0006). Off, this is all it costs: no OpenTelemetry
// assembly is loaded, no span is made, loggers are NullLogger and requests carry no traceparent. On, the providers are
// built on other threads while the command is set up, Begin (below) starts the root span, which is then the current
// activity for the whole command, and disposing it sends what is left within one deadline.
using var telemetry = CliTelemetry.Start(args);
if (telemetry is null)
{
    services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
}
else
{
    services.AddSingleton(_ => telemetry.Loggers);
    services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
    services.AddSingleton<ICommandInterceptor>(new TelemetryInterceptor(telemetry, commandAliases));
}

services.AddSingleton<ISkillService, SkillService>();
services.AddSingleton<IHookInstallService, HookInstallService>();
services.AddSingleton<ITokenStore, TokenStore>();
services.AddSingleton<IDefaultRegistryStore, DefaultRegistryStore>();
services.AddSingleton<IAccessTokenCheck, AccessTokenCheck>();
services.AddSingleton<IEnvironmentToken, EnvironmentToken>();
services.AddSingleton<IAccessTokenProvider, AccessTokenProvider>();
services.AddSingleton<IAccessTokenManager, AccessTokenManager>();
services.AddSingleton<IAdministratorSession, AdministratorSession>();
services.AddSingleton<IAdministrationService, AdministrationService>();
services.AddSingleton(RunningBuild.Current());
services.AddSingleton<IReleaseFeed, ReleaseFeed>();
services.AddSingleton<IUpdateService, UpdateService>();
services.AddSingleton<UpdateNotice>();
services.AddSingleton<ICommandInterceptor>(sp => sp.GetRequiredService<UpdateNotice>());
services.AddSingleton(_ => ReleaseNotes.Embedded());
services.AddSingleton<WhatsNewNotice>();
services.AddSingleton<ICommandInterceptor>(sp => sp.GetRequiredService<WhatsNewNotice>());
// A registry that is waking up (registry ADR 0015) is asked again once, with the rest of the timeout; one that throttles
// (429) or whose front door fails (502 to 504) is asked again a few times, with backoff (cli#412).
services.AddSingleton(sp => new RegistryApi(new RegistryRetry(new RegistryWakeUp(new RegistryTraffic(sp.GetRequiredService<UpdateNotice>())))));
services.AddSingleton<IRegistryApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<IAccessTokenApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<IAdministrationApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<ITranscriptApi>(sp => sp.GetRequiredService<RegistryApi>());
// Every check refuses a registry older than MinimumRegistry (cli#372), reading the /v1/meta the check already keeps.
services.AddSingleton<IRegistryCapabilities>(sp => new CurrentRegistryCapabilities(new RegistryCapabilities(sp.GetRequiredService<IRegistryApi>())));
services.AddSingleton<ISyncStateApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<ISyncStateAnswers, SyncStateAnswers>();
services.AddSingleton<ISessionLedger, SessionLedger>();
services.AddSingleton<IMachineIdentity, MachineIdentity>();
services.AddSingleton<IMachineRegistration, MachineRegistration>();
services.AddSingleton(TimeProvider.System);
services.AddSingleton<IProjectFactsResolver, ProjectFactsResolver>();
services.AddSingleton<ICheckoutBranches, CheckoutBranches>();
services.AddSingleton<ISessionSyncService, SessionSyncService>();
services.AddSingleton<ISessionReader, SessionReader>();
services.AddSingleton<ISessionDeleteService, SessionDeleteService>();
services.AddSingleton<ISessionSkills, SessionSkills>();
services.AddSingleton<ISessionAgents, SessionAgents>();
services.AddSingleton<IProjectApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<IProjectService, ProjectService>();
services.AddSingleton<IMemoryApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<IMemoryLedger, MemoryLedger>();
services.AddSingleton<IEncodedDirectorySearch>(_ => new EncodedDirectorySearch());
services.AddSingleton<IMemorySyncService, MemorySyncService>();
services.AddSingleton<IMemoryReader, MemoryReader>();
services.AddSingleton<ISkillLedger, SkillLedger>();
services.AddSingleton<ISkillPushService, SkillPushService>();
services.AddSingleton<ISkillPullService, SkillPullService>();
services.AddSingleton<ISkillChangeService, SkillChangeService>();
services.AddSingleton<ISkillEditService, SkillEditService>();
services.AddSingleton<IAgentApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<ISkillReadApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<IVersionHistoryApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<IVersionHistoryService, VersionHistoryService>();
services.AddSingleton<IAgentService, AgentService>();
services.AddSingleton<IAgentLedger, AgentLedger>();
services.AddSingleton<IAgentPushService, AgentPushService>();
services.AddSingleton<IAgentPullService, AgentPullService>();
services.AddSingleton<IAgentChangeService, AgentChangeService>();
services.AddSingleton<IAgentEditService, AgentEditService>();
services.AddSingleton<ITextEditor, TextEditor>();
services.AddSingleton<IClusterApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<IClusterService, ClusterService>();
services.AddSingleton<IClusterStore, ClusterStore>();
services.AddSingleton<IClusterChoice, ClusterChoice>();
services.AddSingleton<IConfigurationApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<ISecretPatternApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<ISecretPatternSource, RegistrySecretPatterns>();
services.AddSingleton<IConfigLedger, ConfigLedger>();
services.AddSingleton<IConfigurationService, ConfigurationService>();
services.AddSingleton<IMachineService, MachineService>();
services.AddSingleton<IAccountMachines, AccountMachines>();
services.AddSingleton<IBackgroundPush, BackgroundPush>();
services.AddSingleton<ICaptureService, CaptureService>();
services.AddSingleton<ISignInService, SignInService>();
services.AddSingleton<IRegistryTrust, RegistryTrust>();
services.AddSingleton<ISyncSteps, SyncSteps>();
services.AddSingleton<IDeclineLedger, DeclineLedger>();
services.AddSingleton<INewItemFinder, NewItemFinder>();
services.AddSingleton<ISetupPlanner, SetupPlanner>();
services.AddSingleton<IClaudeCommand, ClaudeCommand>();
services.AddSingleton<IMcpRegistrar, McpRegistrar>();
services.AddSingleton<IMcpTokenProvider, McpTokenProvider>();
services.AddSingleton<IRegistryProbe, RegistryProbe>();
services.AddSingleton<IRegistryForwarding, RegistryForwarding>();
services.AddSingleton<ICheckoutFinder, CheckoutFinder>();
services.AddSingleton<ISessionPaths, SessionPathFinder>();
services.AddSingleton<ISetupService, SetupService>();
services.AddSingleton<ISyncService, SyncService>();
services.AddSingleton<IRegistryStanding, RegistryStanding>();
services.AddSingleton<ISyncStatusService, SyncStatusService>();
services.AddSingleton<ISearchApi>(sp => sp.GetRequiredService<RegistryApi>());
services.AddSingleton<ISearchService, SearchService>();
services.AddSingleton<IAgentHistoryService, AgentHistoryService>();
services.AddSingleton<ITelemetryService, TelemetryService>();

// Harnesses and their collaborators live in the container too: register one IHarness per harness
// (the extension point) plus the catalog that exposes them and the ClaudeCode skill parser/mapper.
services.AddSingleton<IClaudeCodeSkillParser, ClaudeCodeSkillParser>();
services.AddSingleton<IClaudeCodeSkillMapper, ClaudeCodeSkillMapper>();
services.AddSingleton<IHarness, ClaudeCodeHarness>();
services.AddSingleton<IHarnessCatalog, HarnessCatalog>();

// Spectre.Console.Cli command app. `protostar` runs DefaultCommand; `--version`/`-v` and `--help`
// are provided by the framework. The registrar resolves commands (and their dependencies) from the
// container above.
var app = new CommandApp<DefaultCommand>(new TypeRegistrar(services));

// The top-level command and branch names, and their aliases, collected as they are registered below, for
// OptionGuard.CheckRoot. Every resource is plural (skills, memories, projects), as in the registry's API. The singular
// names are hidden aliases: cluster, config, memory and project were the names before, and skill, agent and session are
// what people type. Never remove them; scripts and copied commands call them.
var commandNames = new List<string>();
string Named(string name)
{
    commandNames.Add(name);
    return name;
}

// The hidden aliases and the command each stands for, so a trace names `protostar skill push` as `protostar skills push`.
string Alias(string alias, string of)
{
    commandAliases[alias] = of;
    return Named(alias);
}

app.Configure(config =>
{
    config.SetApplicationName("protostar");
    config.SetApplicationVersion(CliInfo.Version);

    // Help in the CLI's theme, and descriptions keep their full stops, since most have more than one sentence.
    config.Settings.HelpProviderStyles = Theme.Help;
    config.Settings.TrimTrailingPeriod = false;

    // The root help lists commands under headings: first steps, the things you keep in the registry, finding what
    // was backed up, and looking after this copy of protostar. Subcommand help stays Spectre's flat list.
    config.SetHelpProvider(new GroupedHelp(config.Settings,
    [
        new("Get started",
        [
            new("setup", "Set up this machine in one step. Safe to run again."),
            new("status", "Show whether this machine is syncing, and what to fix."),
            new("sync", "Bring this machine level with your others."),
            new("auth", "Sign in, sign out, and manage access tokens."),
            new("registry", "Administer the registry: invites, accounts, administrators."),
        ]),
        new("Your resources",
        [
            new("skills", "List, create, edit, back up and pull skills."),
            new("agents", "List, create, edit, back up and pull custom agents."),
            new("memories", "Back up, browse and pull your agents' memory."),
            new("sessions", "Back up session transcripts and read them back."),
            new("configs", "Back up, compare and apply Claude Code settings."),
            new("projects", "See or link the project this folder belongs to."),
            new("clusters", "Sync only some skills, agents and projects."),
            new("machines", "List your machines and what each backed up."),
        ]),
        new("Find",
        [
            new("search", "Search backed-up sessions and memory."),
            new("mcp", "Give coding agents the registry's tools over MCP."),
        ]),
        new("This install",
        [
            new("install", "Install protostar and add it to PATH."),
            new("update", "Replace this protostar with the newest release."),
            new("changelog", "Print this version's release notes."),
            new("install-hooks", "Install the hooks that back up as you work."),
            new("telemetry", "Show or set where telemetry goes."),
            new("uninstall", "Remove an installed protostar."),
        ]),
    ],
    [
        new(AuthConstants.TokenEnvVar, "An access token to use instead of any stored sign-in, for a container or CI. `protostar auth token create` makes one. Nothing is asked while it is set."),
        new(AuthConstants.RegistryEnvVar, "The registry, when --registry is not given. Before the one setup or auth login saved."),
        new(ProtostarPaths.ConfigDirEnvVar, "The folder for the sign-in, ledgers and logs, as a full path. Defaults to ~/.protostar."),
        new(UpdateNotice.OptOutVariable, "Set to any value to stop the notice of a newer version and the what's-new notes."),
        new("CLAUDE_CONFIG_DIR", "Claude Code's config folder, when not ~/.claude. --harness-home overrides it."),
        new("PROTOSTAR_HARNESS_ROOT", "Any harness's config folder, before CLAUDE_CONFIG_DIR."),
        new("PROTOSTAR_CLAUDE", "The claude command to run, when not the first on PATH."),
        new(CliTelemetry.EndpointVariable, "Where to send telemetry (OTLP), before the endpoint `protostar telemetry endpoint` saved and the registry's relay. Nothing is sent without one of them."),
        new(CliTelemetry.DisabledVariable, "Set to true to send no telemetry, whatever endpoint or relay is configured."),
        new("NO_COLOR", "Set to any value for output without colour."),
        new(Terminal.NoInputVariable, $"Set to 1 to never ask, like {Terminal.NoInputOption} on any command, CI=true or {AuthConstants.TokenEnvVar}. Each question takes its safe default and says which."),
    ])
    {
        Tagline = CliInfo.Tagline,
        ExitCodes =
        [
            new("0", "Success."),
            new("1", "Failed, or something is pending or needs a decision. With --json, see .error.code."),
            new("2", "The command line was refused."),
            new("3", "update cannot update this protostar where it is."),
            new("100", "update --check: a newer version is out."),
        ],
        StartHere = "protostar setup",
        Sections = HelpSections.All,
        All = wholeHelp,
    });

    // Every option belongs to a subcommand; one typed before it (`skills --global-only push`) is refused with the
    // command line that puts it after, and one the command does not declare (`skills pull --forse`) is refused with
    // the closest real one, instead of either being silently dropped. See OptionGuard.
    config.SetInterceptor(new OptionGuard());

    // A refused command line goes to standard error, or with --json to standard output as the error object, and exits 2. See UsageErrors. With telemetry on,
    // the exception is first recorded on the root span and logged; what is printed is the same either way.
    config.SetExceptionHandler((exception, _) =>
    {
        telemetry?.Failed(exception);
        return UsageErrors.Handle(exception, args);
    });

    config.AddCommand<SetupCommand>(Named("setup"))
        .WithDescription("Set up this machine in one step: sign in, install hooks, sync skills, agents and memory, register the MCP server and back up sessions. Safe to run again.");
    config.AddCommand<SyncCommand>(Named("sync"))
        .WithDescription("Bring this machine level with your others: push, then pull, skills, agents and memory (personal, and this folder's project's), with one summary. Exits 1 when anything failed or needs a decision.");
    config.AddCommand<SyncStatusCommand>(Named("status"))
        .WithDescription("Show whether this machine is syncing: sign-in, hooks, how background backups have gone, and how its skills, agents, memory and settings compare with the registry, with the command that levels each. Exits 1 when something needs attention.");
    config.AddCommand<InstallCommand>(Named("install"))
        .WithDescription("Install protostar to a per-user directory and add it to PATH.");
    config.AddCommand<UpdateCommand>(Named("update"))
        .WithDescription("Replace this protostar with the newest release. --check only looks; --version X installs exactly that release, older or newer.");
    config.AddCommand<ChangelogCommand>(Named("changelog"))
        .WithDescription("Print this version's release notes, from the changelog built into it. --since VERSION prints every release after VERSION.")
        .WithExample("changelog", "--since", "0.9.0");
    config.AddBranch(Named("telemetry"), telemetry =>
    {
        telemetry.SetDescription("Show whether protostar sends telemetry, where to and why; save or clear the endpoint for every command and hook; turn it off or on; send a test span. Signed in to a registry that relays telemetry, with no endpoint of your own, it goes through the registry.");
        telemetry.SetDefaultCommand<TelemetryShowCommand>();
        telemetry.AddCommand<TelemetryEndpointCommand>("endpoint")
            .WithDescription("Save the OTLP endpoint (and any --header) that every command and hook sends telemetry to, in config.json. OTEL_EXPORTER_OTLP_ENDPOINT still wins where it is set. --clear removes it.")
            .WithExample("telemetry", "endpoint", "http://localhost:4318")
            .WithExample("telemetry", "endpoint", "--clear");
        telemetry.AddCommand<TelemetryOffCommand>("off")
            .WithDescription("Send no telemetry from this machine, whatever endpoint or registry relay is configured, until `protostar telemetry on`. Saved in config.json.");
        telemetry.AddCommand<TelemetryOnCommand>("on")
            .WithDescription("Undo `protostar telemetry off`: send telemetry again wherever it is configured to go.");
        telemetry.AddCommand<TelemetryTestCommand>("test")
            .WithDescription("Send one test span where telemetry goes and say whether the collector accepted it, within 5 seconds. Exits 1 when it did not, or when telemetry is off.");
    });
    config.AddCommand<UninstallCommand>(Named("uninstall"))
        .WithDescription("Remove an installed protostar binary.");
    config.AddCommand<InstallHooksCommand>(Named("install-hooks"))
        .WithDescription("Install the capture hooks that back up your work as you go. Safe to run again.");
    config.AddCommand<CaptureCommand>(Named("capture"))
        .WithDescription("Capture a harness hook event (invoked by installed hooks).")
        .IsHidden();
    config.AddBranch(Named("skills"), skills =>
    {
        skills.SetDescription("List, show, create and edit skills, back them up to the registry, pull them from it, or rename or delete them there.");
        skills.SetDefaultCommand<SkillsCommand>();
        skills.AddCommand<SkillsPushCommand>("push")
            .WithDescription("Back up local skills to the registry (all, or the named ones).");
        skills.AddCommand<SkillsListCommand>("list")
            .WithDescription("List the skills in the registry and on this machine, and how each compares. --local reads only this machine. Exits 1 when the registry cannot be asked, after listing this machine's.");
        skills.AddCommand<SkillsListCommand>("remote")
            .WithDescription("The old name of `skills list`.")
            .IsHidden();
        skills.AddCommand<SkillsShowCommand>("show")
            .WithDescription("Print a skill's SKILL.md from the registry, with secrets redacted, and name its other files. --local prints this machine's copy.");
        skills.AddCommand<SkillsCreateCommand>("create")
            .WithDescription("Write a new skill where push finds it, its SKILL.md in a text editor or --from a file, and back it up. Never overwrites anything.");
        skills.AddCommand<SkillsEditCommand>("edit")
            .WithDescription("Edit the registry skill's SKILL.md in a text editor and push it; its other files are kept. Refused if this machine's copy has unpushed changes; a refused push keeps your file.");
        skills.AddCommand<SkillsPullCommand>("pull")
            .WithDescription("Install or update skills from the registry (all, or the named ones).");
        skills.AddCommand<SkillsHistoryCommand>("history")
            .WithDescription("List a skill's versions, newest first: when, from which machine, and whether it was created, edited, renamed or deleted.");
        skills.AddCommand<SkillsDiffCommand>("diff")
            .WithDescription("Compare two versions of a skill: a unified diff of SKILL.md and the other files that changed. Defaults to the previous version against the current one. --local compares this machine's copy with the current one.");
        skills.AddCommand<SkillsRenameCommand>("rename")
            .WithDescription("Rename a skill in the registry, keeping its history; this machine's copies follow.");
        skills.AddCommand<SkillsDeleteCommand>("delete")
            .WithDescription("Delete a skill and all its versions from the registry. Then a terminal is asked whether this machine's copies go too; --local or --keep-local says so in a script. A copy with changes never pushed is always kept.");
        skills.AddCommand<SkillsDismissCommand>("dismiss")
            .WithDescription("Keep a local copy of a skill deleted or renamed in the registry as it is, unsynced, and stop being asked about it.");
    }).WithAlias(Alias("skill", "skills"));

    config.AddBranch(Named("agents"), agents =>
    {
        agents.SetDescription("List, show, create and edit your custom agents (personal, and this project's), back them up, install them on any machine, or rename or delete them there.");
        agents.AddCommand<AgentsPushCommand>("push")
            .WithDescription("Back up local custom agents to the registry (all, or the named ones).");
        agents.AddCommand<AgentsListCommand>("list")
            .WithDescription("List the agents in the registry and on this machine, and how each compares. --local reads only this machine. Exits 1 when the registry cannot be asked, after listing this machine's. The same as `protostar agents`.");
        agents.AddCommand<AgentsListCommand>("remote")
            .WithDescription("The old name of `agents list`.")
            .IsHidden();
        agents.AddCommand<AgentsShowCommand>("show")
            .WithDescription("Print an agent from the registry, with secrets redacted. --local prints this machine's file.");
        agents.AddCommand<AgentsCreateCommand>("create")
            .WithDescription("Write a new agent where push finds it, in a text editor or --from a file, and back it up. Never overwrites a file.");
        agents.AddCommand<AgentsEditCommand>("edit")
            .WithDescription("Edit the registry's agent in a text editor and push it. Refused if this machine's copy has unpushed changes; a refused push keeps your file.");
        agents.AddCommand<AgentsPullCommand>("pull")
            .WithDescription("Install or update agents from the registry on this machine (all, or the named ones). Never overwrites a local edit without --force.");
        agents.AddCommand<AgentsHistoryCommand>("history")
            .WithDescription("List an agent's versions, newest first: when, from which machine, and whether it was created, edited, renamed or deleted.");
        agents.AddCommand<AgentsDiffCommand>("diff")
            .WithDescription("Compare two versions of an agent: a unified diff of its file. Defaults to the previous version against the current one. --local compares this machine's copy with the current one.");
        agents.AddCommand<AgentsRenameCommand>("rename")
            .WithDescription("Rename an agent in the registry, keeping its history. This machine's copies get the new `name:` line, and a file named after the agent is renamed to match.");
        agents.AddCommand<AgentsDeleteCommand>("delete")
            .WithDescription("Delete an agent and all its versions from the registry. Then a terminal is asked whether this machine's files go too; --local or --keep-local says so in a script. A file with changes never pushed is always kept.");
        agents.AddCommand<AgentsDismissCommand>("dismiss")
            .WithDescription("Keep a local copy of an agent deleted or renamed in the registry as it is, unsynced, and stop being asked about it.");
    }).WithAlias(Alias("agent", "agents"));

    config.AddBranch(Named("clusters"), cluster =>
    {
        cluster.SetDescription("Group some of your skills, agents and projects under a name, so a machine syncs only those: `protostar sync NAME` makes this machine keep to the cluster from then on, and `protostar sync --all` goes back to everything.");
        cluster.SetDefaultCommand<ClusterListCommand>();
        cluster.AddCommand<ClusterListCommand>("list")
            .WithDescription("List your clusters and how much each holds. The same as `protostar clusters`.");
        cluster.AddCommand<ClusterShowCommand>("show")
            .WithDescription("Show what is in a cluster.");
        cluster.AddCommand<ClusterCreateCommand>("create")
            .WithDescription("Create an empty cluster.");
        cluster.AddCommand<ClusterRenameCommand>("rename")
            .WithDescription("Rename a cluster. What is in it stays.");
        cluster.AddCommand<ClusterDeleteCommand>("delete")
            .WithDescription("Delete a cluster. What is in it is never deleted.");
        cluster.AddCommand<ClusterAddCommand>("add")
            .WithDescription("Add skills, agents and projects to a cluster, by name or as skill:NAME, agent:NAME or project:NAME. Creates the cluster when you have none of that name.")
            .WithExample("clusters", "add", "laptop", "code-review", "agent:planner", "project:.");
        cluster.AddCommand<ClusterRemoveCommand>("remove")
            .WithDescription("Take items out of a cluster. They are not deleted.");
    }).WithAlias(Alias("cluster", "clusters"));

    config.AddBranch(Named("machines"), machines =>
    {
        machines.SetDescription("List every machine that backed something up: when it was last seen, and the sessions, setup snapshot and memory the registry holds from it. Connected apps (MCP clients) are listed apart.");
        machines.SetDefaultCommand<MachinesListCommand>();
        machines.AddCommand<MachinesListCommand>("list")
            .WithDescription("List your machines and what the registry holds from each. The same as `protostar machines`.");
        machines.AddCommand<MachinesRenameCommand>("rename")
            .WithDescription("Rename this machine in the registry, or another with --machine. History, sessions, search and every table show the new name.")
            .WithExample("machines", "rename", "work-laptop");
    }).WithAlias(Named("machine"));

    config.AddBranch(Named("configs"), configuration =>
    {
        configuration.SetDescription("Back up this machine's Claude Code setup (settings, hooks, MCP servers, instruction files), keep named configurations made from one, compare them, and apply one to a machine. Secret values stay on each machine.");
        configuration.AddCommand<ConfigPushCommand>("push")
            .WithDescription("Back up this machine's setup as its snapshot. Nothing is sent when it has not changed.");
        configuration.AddCommand<ConfigListCommand>("list")
            .WithDescription("List every machine's snapshot and the named configurations. The same as `protostar configs`.");
        configuration.AddCommand<ConfigShowCommand>("show")
            .WithDescription("Show a named configuration, or a machine's snapshot with --machine, secrets redacted.")
            .WithExample("configs", "show", "global")
            .WithExample("configs", "show", "--machine", "laptop");
        configuration.AddCommand<ConfigCreateCommand>("create")
            .WithDescription("Make a named configuration, belonging to no machine, as a copy of a machine's snapshot or from a document.")
            .WithExample("configs", "create", "global", "--from-machine", "laptop")
            .WithExample("configs", "create", "global", "--from=-");
        configuration.AddCommand<ConfigEditCommand>("edit")
            .WithDescription("Edit a named configuration's document and store it as the next version. Refused when someone saved a newer one meanwhile.")
            .WithExample("configs", "edit", "global");
        configuration.AddCommand<ConfigRenameCommand>("rename")
            .WithDescription("Rename a named configuration. Its versions stay.")
            .WithExample("configs", "rename", "global", "base");
        configuration.AddCommand<ConfigDiffCommand>("diff")
            .WithDescription("Compare two setups, each a named configuration or a machine's with --machine, or one with this machine as it is now. Nothing is stored.")
            .WithExample("configs", "diff", "--machine", "desktop", "global")
            .WithExample("configs", "diff", "--machine", "laptop", "--machine", "desktop")
            .WithExample("configs", "diff", "global");
        configuration.AddCommand<ConfigPullCommand>("pull")
            .WithDescription("Apply a named configuration, or another machine's setup with --machine, to this one, after showing every change and asking. Secret values and protostar's own hooks stay as they are here.")
            .WithExample("configs", "pull", "global")
            .WithExample("configs", "pull", "--machine", "laptop");
        configuration.AddCommand<ConfigSecretsCommand>("secrets")
            .WithDescription("Type in, at a hidden prompt, each secret value a pulled setup held back and this machine lacks. Values are written here only, never sent.");
        configuration.AddCommand<ConfigDeleteCommand>("delete")
            .WithDescription("Delete a named configuration, or a machine's snapshot and its history with --machine. No machine's own files are touched.")
            .WithExample("configs", "delete", "global")
            .WithExample("configs", "delete", "--machine", "laptop");
    }).WithAlias(Alias("config", "configs"));

    config.AddBranch(Named("sessions"), sessions =>
    {
        sessions.SetDescription("Back up session transcripts, see what is backed up, and read them back.");
        sessions.AddCommand<SessionsPushCommand>("push")
            .WithDescription("Back up every session transcript on this machine to the registry.");
        sessions.AddCommand<SessionsStatusCommand>("status")
            .WithDescription("Show what is and is not backed up on this machine. Works offline; exits 1 while anything is pending.");
        sessions.AddCommand<SessionsListCommand>("list")
            .WithDescription("List sessions backed up from every machine. The same as `protostar sessions`.");
        sessions.AddCommand<SessionsShowCommand>("show")
            .WithDescription("Read a backed-up session as a conversation: prompts and replies, with tool calls and subagents on one line each.");
        sessions.AddCommand<SessionsDeleteCommand>("delete")
            .WithDescription("Delete one backed-up session from the registry for good, with its subagents. Asks first; the transcript on this machine stays.");
    }).WithAlias(Alias("session", "sessions"));

    config.AddCommand<SearchCommand>(Named("search"))
        .WithDescription("Search your backed-up sessions and memory, from every machine. Secrets are redacted by the registry.")
        .WithExample("search", "\"parentUuid ordering\"")
        .WithExample("search", "DNS", "--kind", "memory", "--project", ".");

    config.AddCommand<McpCommand>(Named("mcp"))
        .WithDescription("Give coding agents the registry's MCP tools on stdio, signed in as this machine: reads, writes and deletes, with project \".\" meaning this folder's project. While the registry is waking up or cannot be reached, or when this machine's sign-in cannot open its MCP endpoint, your backed-up sessions and memory as read-only tools instead. `protostar setup` registers it with Claude Code; by hand: `claude mcp add --scope user protostar -- protostar mcp`.");

    config.AddBranch(Named("memories"), memory =>
    {
        memory.SetDescription("Back up the memory your agents keep about each project, browse it across projects and machines, and bring it to this machine.");
        memory.AddCommand<MemoryPushCommand>("push")
            .WithDescription("Back up the agent memory on this machine to the registry: only what changed, and deletions as markers.");
        memory.AddCommand<MemoryStatusCommand>("status")
            .WithDescription("Show which memory files are not backed up. Works offline; exits 1 while anything is pending.");
        memory.AddCommand<MemoryListCommand>("list")
            .WithDescription("List the memory files of every project, and which machines hold each at which version. The same as `protostar memories`.");
        memory.AddCommand<MemoryShowCommand>("show")
            .WithDescription("Print a memory file from the registry, with secrets redacted. The project need not be checked out here.");
        memory.AddCommand<MemoryCreateCommand>("create")
            .WithDescription("Create a memory file in the registry from a new note in your editor ($VISUAL, then $EDITOR), or from --from. This machine's checkouts of the project get it too.")
            .WithExample("memories", "create", "notes/deploy.md", "--project", "protostar-cli");
        memory.AddCommand<MemoryEditCommand>("edit")
            .WithDescription("Edit the registry's version of a memory file in your editor, or replace it with --from. Refused if it changed elsewhere meanwhile; nothing is sent when nothing changed.")
            .WithExample("memories", "edit", "MEMORY.md");
        memory.AddCommand<MemoryDeleteCommand>("delete")
            .WithDescription("Delete a memory file from the registry for every machine. Its versions are kept and can still be read, unless --all-versions erases them for good. Asks first; never deletes a local file.")
            .WithExample("memories", "delete", "notes/old.md")
            .WithExample("memories", "delete", "notes/token.md", "--all-versions");
        memory.AddCommand<MemoryMoveCommand>("move")
            .WithDescription("Move one memory file, by id, to the project it is about, keeping its id and versions. Refused when that project has a file at the path, unless --merge.")
            .WithExample("memories", "move", "3b0ea196-0c4e-4f7b-9a51-2d1c8e7f6a10", "--to", "protostar-cli")
            .WithExample("memories", "move", "3b0ea196-0c4e-4f7b-9a51-2d1c8e7f6a10", "--to", "protostar-cli", "--path", "ports.md");
        memory.AddCommand<MemoryPullCommand>("pull")
            .WithDescription("Bring the registry's memory to the checkouts of each project on this machine, never over a local file.");
    }).WithAlias(Alias("memory", "memories"));

    // Not AddBranch<ProjectSettings>: branch settings bind only before the subcommand, so `projects link x --dir y`
    // silently acted on the current folder. Like the other branches, each command's settings carry the options.
    config.AddBranch(Named("projects"), project =>
    {
        project.SetDescription("See which project this folder belongs to, the same on every machine, and link or unlink it.");
        project.SetDefaultCommand<ProjectShowCommand>();
        project.AddCommand<ProjectShowCommand>("show")
            .WithDescription("Show this folder's project and how it was recognised (the default).");
        project.AddCommand<ProjectListCommand>("list")
            .WithDescription("List your projects: each one's short name, then the remote or folder it was seen from.");
        project.AddCommand<ProjectLinkCommand>("link")
            .WithDescription("Link this folder to a project, by name or id. Its sessions move with it.")
            .WithExample("projects", "link", "protostar-cli");
        project.AddCommand<ProjectRenameCommand>("rename")
            .WithDescription("Give a project another short name, unique among yours. Pushes never change it.")
            .WithExample("projects", "rename", "protostar-cli-2", "cli-fork");
        project.AddCommand<ProjectUnlinkCommand>("unlink")
            .WithDescription("Unlink this folder; a fork's folder with no link gets a project of its own.");
    }).WithAlias(Alias("project", "projects"));

    config.AddBranch(Named("auth"), auth =>
    {
        auth.SetDescription("Sign in to the registry, sign out, and manage access tokens.");
        auth.AddCommand<LoginCommand>("login")
            .WithDescription("Sign in to the registry via your browser, or with an access token on a machine without one, and store the session.");
        auth.AddCommand<LogoutCommand>("logout")
            .WithDescription("Remove the stored session for the registry.");
        auth.AddCommand<StatusCommand>("status")
            .WithDescription("Show whether you are signed in to the registry, or which access token is in use.");
        auth.AddCommand<ForgetCertificateCommand>("forget-certificate")
            .WithDescription("Forget the key this machine trusts for a registry whose certificate no authority signed. Setup then asks about it again.");
        auth.AddBranch("token", token =>
        {
            token.SetDescription("Create, list and revoke access tokens, which sign in a machine without a browser, such as a remote machine or a container.");
            token.AddCommand<TokenCreateCommand>("create")
                .WithDescription("Create an access token and show its value once, with the command that signs another machine in with it.");
            token.AddCommand<TokenListCommand>("list")
                .WithDescription("List your access tokens, expired ones included. Never their values. The same as `protostar auth token`.");
            token.AddCommand<TokenRevokeCommand>("revoke")
                .WithDescription("Revoke an access token by name. Whatever still uses it is refused from then on.");
        });
    });
    // Registry ADR 0021. Who am I asks with the everyday sign-in; the rest use the administrator's sign-in, made in the browser the first
    // time and kept apart from the everyday one (AdministratorSession).
    config.AddBranch(Named("registry"), registry =>
    {
        registry.SetDescription("Administer the registry you are signed in to: who you are on it, invites, accounts (closing one when somebody leaves), administrators and recovery links. The first account on a new registry is its administrator.");
        registry.SetDefaultCommand<RegistryStatusCommand>();
        registry.AddCommand<RegistryStatusCommand>("status")
            .WithDescription("Show who you are signed in as and whether you administer the registry. The same as `protostar registry`.");
        registry.AddCommand<RegistryStatusCommand>("whoami")
            .WithDescription("The same as `protostar registry status`.")
            .IsHidden();
        registry.AddBranch("invites", invites =>
        {
            invites.SetDescription("Make, list and revoke invites, each a link that lets one person make an account. Needs an administrator.");
            invites.SetDefaultCommand<InvitesListCommand>();
            invites.AddCommand<InvitesListCommand>("list")
                .WithDescription("List the invites that can still be used and those of the last 30 days that cannot. Never their links. The same as `protostar registry invites`.");
            invites.AddCommand<InvitesCreateCommand>("create")
                .WithDescription("Make an invite for one account, an administrator's with --admin, and show its link once. The link is a secret: send it only to the person it is for.");
            invites.AddCommand<InvitesRevokeCommand>("revoke")
                .WithDescription("Revoke an open invite by its id, or the start of it. Its link stops working.");
        }).WithAlias("invite");
        registry.AddBranch("accounts", accounts =>
        {
            accounts.SetDescription("List the registry's accounts, close one when somebody leaves, or open it again. Needs an administrator.");
            accounts.SetDefaultCommand<AccountsListCommand>();
            accounts.AddCommand<AccountsListCommand>("list")
                .WithDescription("List every account, oldest first, which administer the registry, and which are closed. The same as `protostar registry accounts`.");
            accounts.AddCommand<AccountsCloseCommand>("close")
                .WithDescription("Close an account, by its name, GitHub login or id: every sign-in and token it has stops at once, and nothing signs in to it. Its data stays. Refused for the last administrator.")
                .WithExample("registry", "accounts", "close", "priya");
            accounts.AddCommand<AccountsReopenCommand>("reopen")
                .WithDescription("Open a closed account again. Its person signs in as before.");
        }).WithAlias("account");
        registry.AddBranch("admins", admins =>
        {
            admins.SetDescription("List the registry's administrators, make an account one, or take that away. A registry always keeps one. Needs an administrator.");
            admins.SetDefaultCommand<AdminsListCommand>();
            admins.AddCommand<AdminsListCommand>("list")
                .WithDescription("List the accounts that administer the registry. The same as `protostar registry admins`.");
            admins.AddCommand<AdminsAddCommand>("add")
                .WithDescription("Make an account an administrator, by its name, GitHub login or id.")
                .WithExample("registry", "admins", "add", "priya");
            admins.AddCommand<AdminsRemoveCommand>("remove")
                .WithDescription("Take administering away from an account, yours included, from its next request on. Refused for the last administrator.");
        }).WithAlias("admin");
        registry.AddCommand<RecoveryLinkCommand>("recovery-link")
            .WithDescription("Make a link that signs in to someone's account once, so they can set up a new passkey or password, and show it once. The link is a secret: give it only to them. Needs an administrator.")
            .WithExample("registry", "recovery-link", "priya", "--sign-out-everywhere");
    });
});

// Spectre lays out for 80 columns when output is not a terminal and ignores COLUMNS, so a captured table wrapped every
// cell (#255). Every line and table is laid out for this width instead.
AnsiConsole.Profile.Width = CliTable.OutputWidth(
    Environment.GetEnvironmentVariable("COLUMNS"), Console.IsOutputRedirected, AnsiConsole.Profile.Width);

// Lines wrap at spaces, but a word wider than the line (a path, a URL) is never split across two (cli#348). Error and warning
// lines go to standard error, so standard output is only what was asked for (council wave 6); --json writes its own.
AnsiConsole.Console = UsageErrors.WantsJson(args)
    ? new WholeWordsConsole(AnsiConsole.Console)
    : new ErrorLines(new WholeWordsConsole(AnsiConsole.Console), new WholeWordsConsole(ErrorLines.StandardError(AnsiConsole.Console)));

// The telemetry providers were built while the command was set up; from here the root span is the current activity.
if (telemetry is not null)
{
    telemetry.Begin();
    CaptureLog.Logger = telemetry.Loggers.CreateLogger(CliLog.Category);
}

// Spectre fails on an option before the first command, and on a lone `-` value, while parsing, before the interceptor could run.
// An unknown first word that means a command (`backup`) is refused here too, with the command it means (CommandSynonyms).
if ((OptionGuard.CheckRoot(args, commandNames) ?? OptionGuard.CheckLoneDash(args) ?? CommandSynonyms.Check(args, commandNames)) is { } misplaced)
{
    var refused = UsageErrors.Refuse(args, misplaced);
    UsageErrors.EndJsonOutput(args);
    telemetry?.Ended(refused);
    return refused;
}

// On a terminal the version comes with the mark. Anywhere else the framework prints the bare version, which scripts read.
if (Theme.Decorated && args is ["--version" or "-v"])
{
    Mark.Print($"[{Theme.Accent}]protostar[/] {CliInfo.Version}");
    telemetry?.Ended(0);
    return 0;
}

// An update on Windows leaves the previous version beside the new one until nothing runs from it.
if (OperatingSystem.IsWindows() && RunningBuild.Current() is { IsRelease: true } build)
    new InstalledBinary(build.ExecutablePath).DeleteOldVersions();

var exit = app.Run(args);
UsageErrors.EndJsonOutput(args);
Waiting.PrintNextStep();
telemetry?.Ended(exit);
return exit;
