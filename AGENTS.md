# AGENTS.md

Guidance for AI coding agents working in protostar-cli. This is the canonical, tool-agnostic source of
conventions, read by Codex, Cursor, Copilot, Gemini CLI, and others. Claude Code reads it through a
one-line `CLAUDE.md` that imports this file. Human-facing onboarding lives in `README.md`.

## Project

`protostar` is a .NET 10 command-line tool built on Spectre.Console.Cli. It discovers (and will sync)
agent "skills" across coding harnesses and installs capture hooks into them.

- `src/Protostar.Cli/` — the CLI (`AssemblyName` is `protostar`).
- `test/Protostar.Cli.Unit/` — xUnit unit tests over library types.
- `test/Protostar.Cli.Acceptance/` — Reqnroll BDD tests that drive the built binary as a child process.
- `test/Protostar.Cli.EndToEnd/`: Reqnroll scenarios that trace the built binary through the real registry image to its
  database (Docker, Linux only, not in `protostar.sln`): `dotnet test test/Protostar.Cli.EndToEnd`.

## Build and test

```bash
dotnet build protostar.sln                                       # build everything
dotnet test test/Protostar.Cli.Unit/Protostar.Cli.Unit.csproj    # fast unit tests
dotnet test protostar.sln                                        # unit + acceptance (acceptance builds and drives the real binary)
```

## Conventions

Mechanically enforceable rules live in `.editorconfig` (Roslyn analyzers) so every editor, agent, and CI
run applies them identically. The conventions below are the ones analyzers can't express.

### Dependency injection

Commands are thin and receive business-logic services by constructor injection; they do not `new` services
up. Register a service once in `Program.cs` (`services.AddSingleton<IFoo, Foo>()`), expose it behind an
interface, and inject the interface into the command. Spectre resolves commands through the
`TypeRegistrar`/`TypeResolver` bridge in `src/Protostar.Cli/Infrastructure/`. This keeps commands
unit-testable with fakes instead of real disk or network.

### Commands and presentation

A command's `Execute` maps its `Settings` to a service call and returns `SomePresenter.Render(result, ...)`.
Commands never build tables, call `AnsiConsole`, or emit markup; the presenter owns all Spectre.Console
output and the exit code, which keeps the service a console-free, testable data source. A presenter lives
next to the service it renders in that concern's folder, not under `Commands/` (`Skills/SkillsPresenter.cs`,
`Hooks/HookInstallPresenter.cs`), and output-shaping helpers (truncation, formatting) live on it too.

Before changing anything a person sees, read `docs/process/cli-style.md`: the palette and symbols (`Theme`), how
steps and summaries are laid out, and the three places the mark may appear.

### Constructors

Primary constructors are reserved for records (positional) and small lightweight types (simple wrappers,
adapters, DTOs). Logic-bearing classes use an explicit `private readonly` field plus a constructor:

```csharp
internal sealed class SkillsCommand : Command<SkillsCommand.Settings>
{
    private readonly ISkillService _skills;

    public SkillsCommand(ISkillService skills) => _skills = skills;
}
```

Use the explicit form whenever you want `readonly` enforcement on injected dependencies (a
primary-constructor captured field is not readonly), a place for guard clauses, or clarity about where
fields come from. Primary constructors offer no performance benefit (equivalent IL). `.editorconfig`
disables the Roslyn "use primary constructor" suggestion (`IDE0290`) so tooling never nudges the other way.

### XML doc comments

`<summary>` is one short sentence describing *what* a thing is; rationale and design intent go in
`<remarks>`. Document the non-obvious (units, nullability meaning, side effects, ordering), not the
signature. Inherit in the right direction: the interface or base type owns the canonical docs, and the
implementation or override carries a bare `<inheritdoc />`, which auto-resolves to the member it implements
(no `cref` needed). Reserve `<inheritdoc cref="..."/>` for links the compiler can't infer, such as a
sync/async twin.

### Telemetry

Every action is one trace, from the CLI through the registry (ADR 0006; the shared conventions are registry ADR 0011).
The rules:

- **Off costs nothing.** Telemetry is on only when an OTLP endpoint is configured (`OTEL_EXPORTER_OTLP_ENDPOINT`, or
  `telemetry.endpoint` in protostar's config) or, with neither, the signed-in registry is known to relay
  (`otlp-relay`, kept in `telemetry-relay.json`; cli#267), and neither `OTEL_SDK_DISABLED=true` nor `telemetry.off`
  says otherwise. Never touch an OpenTelemetry type outside `CliTelemetry`'s on path, and never add work that runs for
  telemetry when it is off. Starting telemetry never asks the network whether the registry relays (`TelemetryRelay`); the
  relay's token goes only into the exporters' headers in code, never into a log, a span, output or a child's environment.
- **One root span per process,** `protostar {command path}`, made in `Program`; commands do not make their own. `mcp`
  has none: each MCP request is its own trace. Add a span of your own only for a unit of work a person would recognise
  (one resource pushed), named `{Service}.{Operation}`, and record counts instead of a span per item in long loops.
- **Attributes come from `CliAttributes` or a semantic convention.** Names, ids, versions, counts, sizes, durations,
  outcomes. Never file contents, transcript, memory or search text, tokens, secrets, command-line arguments, payloads,
  or absolute local paths (they carry the user's name).
- **Registry calls go through `RegistryApi`'s one `HttpClient`,** which carries `traceparent`. Any other `HttpClient` (GitHub,
  sign-in) is built over `UntracedHttp.Handler()`, which sends no trace context and makes no span, so trace ids stay home.
  The OTLP exporters and a hook's start-up probe share one pool of connections (`OtlpConnections`, cli#302), each with
  a client of its own over it: an exporter cancels its client's pending requests at shutdown, so never hand two of them
  one client, and only the session closes the pool, once.
- **A protostar child process is started only by `BackgroundPush`,** which hands it `TRACEPARENT` so it joins the
  hook's trace.
- **Logs go through `[LoggerMessage]` methods** with PascalCase named properties, the exception in its own parameter,
  and never a console provider: standard output belongs to the command or the MCP protocol.
- **Hooks stay fast.** One flush deadline per process (300 ms for `capture`), and a collector that has not answered
  a hook's start-up probe is waited for only until that deadline from start-up (or half of it from exit, if later); a
  failed export is dropped, never retried and never printed. `scripts/check-hook-cost.mjs` holds the budget in ADR 0006
  (CI job `hook cost (ubuntu-latest)`).
- **A hook's failure is in its trace, not its exit code.** `capture` and the pushes it starts exit 0 whatever happened.
  Each hook mode runs in a method marked `[HookMode("--option")]`, records its outcome only with
  `CaptureRecords.AppendFromHook` (which marks the root span Error with `error.type` when a backup failed), and writes
  nothing to standard output but `capture`'s one transcript line (cli#296). `HookModeArchitectureTests` checks every
  method a hook mode can reach, and fails on a `--hook`, `--from-hook` or hidden `--session` option with no `[HookMode]`
  method, so a new hook mode is declared or the build is red (cli#304).
- **Checks** (they land with stories 11.6 to 11.12): `TelemetryArchitectureTests`, `HookModeArchitectureTests`, the hook cost check, and the
  end-to-end test (`test/Protostar.Cli.EndToEnd`, CI job `e2e (ubuntu-latest)`), whose canary scenario fails when any
  exported attribute or log holds content or a token. Run it after any change to telemetry, `RegistryApi` or
  `BackgroundPush`.

## Process

Work arrives as GitHub issues (board: voidprojectssoftware project #1, "Protostar"). Before working one,
read `docs/process/working-an-issue.md` (branches, commits, PRs, and who merges) and
`docs/process/review.md` (what "done" means: three lenses).

Agents never merge. PRs land only through `node scripts/merge-pr.mjs <n>`, which refuses unless the
required checks are green on an up-to-date branch.

Enforcement layers (`node scripts/check-setup.mjs` reports them):

- `scripts/merge-pr.mjs`: the sanctioned merge, refuses red or stale checks.
- `scripts/guard-merge.mjs`: PreToolUse hook in `.claude/settings.json`, denies raw merges and pushes to
  `main` in sessions that loaded it.
- `scripts/check-main-provenance.mjs`: run by `.github/workflows/provenance.yml` on every push to `main`,
  fails when something landed outside the above.
