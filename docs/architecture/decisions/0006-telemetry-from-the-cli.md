# 0006. Telemetry from the CLI: a root span per command, carried to the registry and to detached pushes

- **Status:** Accepted 2026-12-14. The direction is the owner's (#252); the owner answered the three questions on
  2026-12-14, recorded on #252 and in "Owner decisions" below. Two new questions are under "Open questions".
- **Date:** 2026-12-14
- **Issue:** #252 (epic E11). The registry half, and the conventions both programs follow, are registry ADR 0011.
  Stories: see "Decomposition".

## Context

The owner, 2026-12-14 (the full quote is in #252 and registry ADR 0011): "Any action that is taken on a given resource
should be traceable through the world so we know where latency is at, if there is an error, we can see what trace it
happened in, and logs are organized and structure passed through telemetry as well. Please e2e test the telemetry
system as well ... The patterns set here should be codified."

What exists, checked on `main` (CLI 5e81076, registry f1a4adb):

- **No telemetry and no logging framework.** The CLI references no OpenTelemetry or `Microsoft.Extensions.Logging`
  package. What it writes for later is `~/.protostar/capture.log` (`CaptureLog.Append`, one line per hook or background
  problem) and the capture records. Everything else is console output through presenters.
- **One command pipeline.** `Program.cs` builds a `ServiceCollection`, a Spectre.Console.Cli `CommandApp` with
  `ICommandInterceptor`s (`UpdateNotice`, `WhatsNewNotice`, `OptionGuard`), and returns `app.Run(args)`.
- **One HTTP client for the registry.** `RegistryApi` owns a single `HttpClient` over `RegistryTraffic`, a
  `DelegatingHandler` that tells `UpdateNotice` the registry was contacted. `ReleaseFeed` talks to GitHub separately.
  On .NET 9 and later, `HttpClient` creates its own activities and injects `traceparent` whenever an activity is
  current and someone listens; with no listener it does neither.
- **Hooks are short processes with a bound.** `capture --hook <EVENT>` reads the payload from stdin, acts, and always
  exits 0 within 15 seconds. `PostToolUse` on the Skill tool pushes the skill inline. `Stop` (throttled to 30 s per
  session) and `SessionEnd` hand the session to a detached `protostar sessions push --session <path>`, and `SessionEnd`
  also starts `protostar agents push --from-hook` when agents changed (`BackgroundPush`). On Unix the child is started
  with `UseShellExecute=false`, its three streams piped and closed, then `setsid`; on Windows it is started through
  the shell (`UseShellExecute=true`) so it inherits no handles.
- **The MCP server is long-lived.** `protostar mcp` serves seven read tools on stdio with `ModelContextProtocol.Core`
  2.3.1, whose SDK emits spans from `Experimental.ModelContextProtocol` and reads `traceparent` from `params._meta`.
  Standard output is the protocol.
- **The registry already exports** when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, but has no spans of its own (registry
  ADR 0011).

### What a hook costs today

Measured for this record on the dev VM (8 vCPU QEMU), the CLI published from this worktree as the edge workflow does
(`-r linux-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true`), with a fresh temp
`HOME`, no network at all (`unshare -rn`), one warm-up then 30 runs each, wall time including process start:

| Invocation | p50 | p90 | max |
|---|---|---|---|
| `protostar --version` (process start alone) | 250 ms | 275 ms | 320 ms |
| `capture --hook UserPromptSubmit` (ignored) | 318 ms | 333 ms | 351 ms |
| `capture --hook PostToolUse`, not the Skill tool (ignored) | 330 ms | 347 ms | 382 ms |
| `capture --hook PostToolUse`, Skill tool, not signed in | 551 ms | 598 ms | 1426 ms |
| `capture --hook Stop` (hands off a detached push) | 373 ms | 397 ms | 498 ms |
| `capture --hook SessionEnd` (session and agents) | 449 ms | 516 ms | 658 ms |

A throwaway probe (a single-file app built the same way, with the OpenTelemetry 1.15 SDK, the OTLP exporter over
`http/protobuf`, HttpClient instrumentation and the logging provider; one span and one log record; 15 runs) measured
what turning the SDK on costs a process this short:

| Probe | p50 | Note |
|---|---|---|
| `ActivitySource.StartActivity` with no listener, SDK never touched | 94 ms | the activity is null: no allocation, no `traceparent` |
| SDK on, receiver answering | 367 ms | building both providers 155 to 176 ms, flushing 32 to 57 ms |
| SDK on, connection refused | 354 ms | the exporter fails fast and drops |
| SDK on, black-holed address, 250 ms exporter timeout per signal | 798 ms | each provider waits out its own timeout at shutdown |

So: off must mean the SDK is never built; on costs roughly 250 to 300 ms per short process on this machine; and the
deadline must be one deadline for the whole flush, not one per signal, or an unreachable collector doubles it. (The
Skill hook's 230 ms beyond an ignored hook, with no network, is worth a look once it has spans.)

## Owner decisions (2026-12-14, #252)

1. **The CLI sends telemetry whenever a valid OTLP endpoint is configured,** with no separate opt-in. No endpoint means
   nothing is sent and nothing is spent.
2. **The registry relays OTLP from a signed-in CLI** (stories 11.10 and 11.11), so containers and laptops need no
   direct collector access.
3. **The owner's telemetry goes to the homelab observability VM.** The orchestrator repairs it separately; no test
   depends on it. Tests use a local OTLP receiver.

## Decision

The conventions (span names and kinds, `protostar.*` attributes, what may never be recorded, status and error rules,
log shape) are registry ADR 0011's "Conventions" section, adopted here unchanged. This record adds what is particular
to a CLI.

### When it is on

- **On when an endpoint is configured, from, in order:** `OTEL_EXPORTER_OTLP_ENDPOINT` (the standard variable, with
  `OTEL_EXPORTER_OTLP_PROTOCOL`, `_HEADERS` and `_TIMEOUT` honoured as the OTLP exporter defines them [otel-otlp]), then
  `telemetry.endpoint` in protostar's `config.json`, written by `protostar telemetry endpoint <url>` (story 11.8). The
  setting exists because hooks and the pushes they start run with the harness's environment, not the user's shell.
- **Valid** means an absolute `http` or `https` URL (or, after 11.11, the word `registry`). An invalid value turns
  nothing on, never fails a command, and is reported by `protostar telemetry` and `protostar status`.
- **`OTEL_SDK_DISABLED=true` turns it off** whatever is configured, as the specification defines.
- **Off costs nothing.** `Program` asks one class, `CliTelemetry`, whether telemetry is on before anything else. Only
  when it is does it call a separate method that touches OpenTelemetry types, so the JIT never loads the SDK's
  assemblies on the off path. With no listener, `ActivitySource.StartActivity` returns null everywhere, `HttpClient`
  sends no `traceparent`, and `ILogger` is `NullLogger`. The registry then starts its own trace at its server span.

### The root span

- **One root span per process,** started in `Program` around `app.Run(args)`, named `protostar` until the command is
  known and then renamed by a `TelemetryInterceptor` (an `ICommandInterceptor`, beside `UpdateNotice`) to
  `protostar {command path}`: `protostar skills push`, `protostar capture`. Kind Internal. Attributes from the CLI
  conventions [semconv-cli]: `process.executable.name=protostar`, `process.pid`, `process.exit.code` (set after `Run`
  returns), and `error.type` when the exit code is not 0; plus `protostar.command` (the path), `protostar.outcome`,
  and `protostar.machine.id` when known. `process.command_args` is never recorded: the conventions say not to by
  default, and here arguments carry paths, names and, for `auth login --token`, a token.
- **Starting it in `Program`, not in the interceptor,** keeps it `Activity.Current` for the whole command without
  depending on how Spectre's pipeline flows the execution context, and lets an exception Spectre's handler sees
  (`config.SetExceptionHandler`) be recorded on it with `RecordFailure` before the exit code is set.
- **Status:** Error only when the command exits non-zero. A command that reports a refusal and exits 1 is Error at the
  root, while the registry's spans for that refusal stay Unset (ADR 0011); the root's `protostar.outcome=refused` says
  which. The one exception is a hook and the detached pushes it starts (`capture`, `sessions push --session`,
  `agents push --from-hook`, `configs push --from-hook`): they exit 0 whatever happened, so a harness session is never
  failed over a backup, and the detached pushes print nothing (nobody reads them). When one of them could not
  back something up, its root is Error with `error.type` (the reason `protostar status` reports, such as
  `RegistryUnreachable`) and `protostar.outcome=failed`, and its `capture.log` line is the Warn log record that carries
  the trace id (cli#296).
- **`TRACEPARENT` at start-up.** If the process starts with a valid `TRACEPARENT` (and optionally `TRACESTATE`) in its
  environment, the root span's parent is that context. This is how a detached push joins its hook's trace, and how a
  harness or CI step that sets the variable gets protostar's spans in its own trace, as the environment carrier
  specification describes [env-carriers]. An invalid value is ignored.
- **Not for `protostar mcp`.** A stdio server lives for hours; a process-long root would make one trace of a day's
  tool calls. `Program` starts no root for `mcp`; each MCP request's server span from the SDK (`tools/call search`) is
  the root of its own trace, or the child of the client's `traceparent` in `_meta` when the client sends one
  [semconv-mcp], and the tool's HTTP calls nest under it.

### Steps inside a command

- **HTTP:** `AddHttpClientInstrumentation()` on the CLI's tracer, so every registry request is a Client span carrying
  `traceparent`. `RegistryApi`'s single client is the only path to the registry, so propagation needs no per-call code.
- **Not to GitHub:** `ReleaseFeed`'s handler sets `SocketsHttpHandler.ActivityHeadersPropagator` to the no-output
  propagator, so trace ids are not sent to a third party, and its requests are filtered out of tracing.
- **Our own spans** only where a command does several units of work a person would recognise: one per resource pushed
  or pulled (`SkillPushService.PushOne` with `protostar.resource.name`), one per session in `sessions push`. A loop over
  more than about a hundred items records counts on its parent span instead (`protostar.item.count`), so a full
  `sessions push` does not make thousands of spans.

### Hooks and detached pushes

- **The hook's span** is the root `protostar capture` with `protostar.hook.event` (`PostToolUse`, `Stop`,
  `SessionEnd`), `protostar.capture.action` (`skill-backed-up`, `session-handed-off`, `ignored`, `failed`) and, for a
  skill, `protostar.resource.name`. Never the transcript path or the payload.
- **A detached push is a child of the hook's span, in the same trace.** `BackgroundPush` writes the current activity's
  `traceparent` (and `tracestate`) into the child's environment as `TRACEPARENT` and `TRACESTATE`. The child's root,
  `protostar sessions push`, takes it as its parent at start-up. The child starts after the hook's span has ended,
  which OpenTelemetry allows, and a trace view then shows hook, hand-off, upload, registry service and database as one
  tree, which is what the owner asked for. A span link was considered (below).
- **Unix:** the variables go into `ProcessStartInfo.Environment`, the child's copy, as the environment carrier
  specification asks [env-carriers].
- **Windows:** the child is started through the shell, and `ProcessStartInfo` refuses environment variables when
  `UseShellExecute` is true (`InvalidOperationException`) [dotnet-env]. The shell gives the child a copy of the
  hook's own environment, so `BackgroundPush` sets `TRACEPARENT` and `TRACESTATE` in the hook's environment
  immediately before the shell start and restores the previous values right after, in one method. The specification
  advises against changing the parent's environment; here the parent is a hook about to exit and nothing else reads
  the variables in between, which is why this deviation is acceptable and documented on the method.
- **The child's flush deadline is longer** (5 s), since nobody waits for it.

### Logs

- `Microsoft.Extensions.Logging` with the OpenTelemetry provider only when telemetry is on, and never a console
  provider: standard output is the command's output, or the MCP protocol. `ILogger<T>` is injected like any service;
  when off it is `NullLogger<T>`.
- `CaptureLog.Append` keeps writing `capture.log` (the user's local record) and also writes the same event as a log
  record through a `[LoggerMessage]` method, so a hook failure is in the trace's logs with its trace and span id.
- Same shape as the registry: `[LoggerMessage]`, PascalCase named properties that are ids, names, counts or outcomes,
  the exception in its own parameter, no paths under the home folder, no tokens.

### Exporting and the deadline

- Batch processors for both signals, the OTLP exporter for both, the resource `service.name=protostar`,
  `service.version`, and nothing that names the person: no `host.name`, `process.owner` or command line.
- **One deadline per process** for flushing and shutting down both providers together: **300 ms** for `capture`,
  **2 s** for interactive commands, **5 s** for detached pushes and for `mcp` at shutdown. The exporter's
  `TimeoutMilliseconds` is set to the time left, overriding `OTEL_EXPORTER_OTLP_TIMEOUT`'s 10 s default, which would
  otherwise hold a hook for 10 s against a dead collector. What does not make it is dropped: no retry, no disk queue,
  and the exporter's failures never reach the console (the SDK reports them only on its own `EventSource`).
- **`OTEL_EXPORTER_OTLP_TIMEOUT` sets the deadline of every process but a hook** (cli#282). A positive whole number
  of milliseconds, as the OpenTelemetry specification defines the variable, replaces the 2 s or 5 s of a command, a
  detached push or `mcp`; anything else leaves the default, which is not the SDK's 10 s. A hook keeps its 300 ms
  whatever the variable says, since the hook cost budget below is a promise about the user's session. The variable is
  read by protostar, not by the exporter, whose timeout stays the time left. Why: on a loaded windows-latest runner a
  command sometimes missed its 2 s and dropped its whole export, so the acceptance scenarios that prove a command's
  export joins its trace failed now and then. Those scenarios now set 15000, so they prove the trace and not the
  runner's speed, and one Linux scenario keeps proving that a command with no variable gives up on a collector that
  never answers at its default 2 s. (The detached pushes' missing spans in the same scenarios had another cause: the
  test's receiver stopped accepting after one failed accept, cli#282.)
- **A collector that is not answering is not waited for** (added with 11.12, cli#268). Building the providers plus the
  whole deadline at exit put a hook 430 to 480 ms over off at the median against a never-answering collector (cli#263),
  over the budget below. So with `http/protobuf` a hook (`capture` only: commands and detached pushes keep their whole
  deadline) sends the collector an empty trace export as it starts (a valid OTLP request that records nothing; any HTTP
  answer counts, over `UntracedHttp`). At exit, a collector that has not answered it yet is waited for until the
  deadline counted from start-up or half the deadline from exit, whichever is later (a first request on a slow Windows
  runner took 130 to 220 ms by itself), and one that could not be reached not at all. A collector that answered gets the
  whole deadline from exit, as before. With `grpc` nothing is asked and the whole deadline applies. Two corrections
  after it merged (cli#268's follow-up), when a busy CI runner dropped every hook's span: a hook that itself ran for
  more than twice its deadline is on a busy machine, where the probe's silence says nothing, so it waits the whole
  deadline from exit as with no probe; and the probe runs on a thread of its own with no timeout of its own, since on
  the thread pool it waited behind the providers being built and shut down, and timing out made a slow answer look
  like a refusal. On two cores with eight hooks at once, 24 of 24 spans arrived with these, 0 of 24 without.
- **The probe warms the exporters' connection** (cli#302). With `http/protobuf` the probe and both exporters share one
  pool of connections (`OtlpConnections`), so the trace export at exit reuses the connection the probe opened, and the
  HTTP code the first request runs is already compiled. Each exporter has a client of its own over the pool, because an
  OTLP exporter cancels its client's pending requests at shutdown and the two providers shut down at once; the session
  closes the pool once, after both are done. On the Windows runner (4 CPUs) it took the flush, from the root span's end
  to its arrival at the collector, from 31 to 34 ms to 26 to 27 ms at the median with nothing else running, and from 56
  to 87 ms to 40 to 47 ms with eight hooks at once; every span arrived with and without it.
- **A hook on a slow machine may export nothing.** Building the exporter and the first request to the collector come out
  of the same 300 ms, so where start-up is slow (Windows runners, framework-dependent builds under load) the hook's span
  can be dropped, as this section allows; the pushes a hook starts have 5 s and are unaffected. The acceptance scenario
  for a hook's span therefore runs on Linux only: with cli#302 it passed 9 of 11 Windows CI runs, and in the other two
  the receiver got nothing, or only the probe, before the hook ended.

### The hook cost budget

Measured by `scripts/check-hook-cost.mjs` (story 11.12) on the CI's ubuntu runner, against a binary published as the
edge workflow publishes it, 30 runs each, no network but a local receiver where one is needed:

| Budget | Today | Limit |
|---|---|---|
| Off: ignored hook p50 minus `--version` p50, same binary | 56 ms (CI runner, 11.12) | at most 100 ms |
| On, receiver answering: ignored hook p50 minus the off p50 | 27 ms (CI runner, 11.12) | at most 300 ms |
| On, receiver black-holed: any hook's max minus the off p50 | 238 ms (CI runner, 11.12; 374 ms before its fix) | at most 450 ms |
| Off, against the base branch: `--version` p50 and ignored hook p50, each minus the base's, same rounds (added with 11.12) | 3 ms and -1 ms (CI runner, 11.12) | at most 50 ms each |
| A hook's own 15 s bound | unchanged | unchanged |

Comparing against `--version` from the same run makes the off budget mostly independent of the runner's speed. It
cannot see a change that slows every command alike, such as building the providers when no endpoint is set: `--version`
and the hook both get slower and the difference stays put (11.12's plant, on the CI runner: `--version` +120 ms, the
ignored hook +56 ms, the difference 13 ms against 56 ms without it). So the check also publishes the merge base with
`main` and measures its off `--version` and hook in the same rounds; off costs nothing, and the 50 ms is room for noise. The black-holed row is measured two ways: a local listener that accepts and
never answers (a hung collector) and `10.255.255.1`, whose connection is never answered (a host that is gone). If the
on budget cannot be met, the fallback is in "Options considered": hand the hook's spans to the detached child to send.

### Proving it: the cross-program end-to-end test

A new test project, `test/Protostar.Cli.EndToEnd` (Reqnroll, like the acceptance suite), run by a new CI job
`e2e (ubuntu-latest)`. Docker is needed, so it is Linux only and not part of `dotnet test protostar.sln`'s default
run on Windows.

- **The stack,** on one Testcontainers network, started once per run: `postgres:18`, `rustfs/rustfs:1.0.5`, the
  registry image `ghcr.io/voidprojectssoftware/protostar-registry` pinned by digest in
  `test/Protostar.Cli.EndToEnd/registry-image.txt` (as the registry's own CI smoke test runs it: `Development`, plain
  HTTP on 8080, which the registry accepts on loopback addresses, and the dev sign-in), and the OpenTelemetry Collector
  (`otel/opentelemetry-collector-contrib`, pinned) with an `otlp` receiver on 4318 and a `file` exporter writing OTLP
  JSON lines. The registry gets `OTEL_EXPORTER_OTLP_ENDPOINT=http://collector:4318`, `http/protobuf`, and a short batch
  delay.
- **The CLI** is the binary built from the PR (the acceptance suite's `CliRunner`), run with a temp `HOME`,
  `PROTOSTAR_CONFIG_DIR`, `--harness-home`, `PROTOSTAR_REGISTRY_URL=http://localhost:<mapped>`, and
  `OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:<collector>`. It signs in with `auth login --provider dev --no-browser`,
  the test following the printed URL with an `HttpClient`, as `docs/process/working-an-issue.md` does with curl.
- **Reading:** `CollectedTelemetry` (the same helper as the registry's, copied until the monorepo) parses the file and
  waits for a trace to contain an expected span, bounded, polling the file: the thing itself, not a sleep.
- **Scenario 1, a command is one trace.** `protostar skills push` of a fixture skill. One trace id holds, parent to
  child: `protostar skills push` (CLI, `process.exit.code=0`), its `POST` Client span (`server.address`), the registry's
  `POST /v1/skills` Server span (resource `service.name=protostar-registry`), `SkillPushService.Push` with
  `protostar.resource.kind=skill`, `protostar.resource.name`, `protostar.outcome=created`, and Npgsql Client spans
  under it. Every child starts and ends within its parent's time, except across the process boundary, where only
  order is asserted (two clocks). All statuses Unset.
- **Scenario 2, a failure is findable from either end.** The test stops the RustFS container and runs
  `protostar sessions push --session <fixture>`. The registry's server span, `TranscriptService.Append` and
  `S3.PutObject` are Error with `error.type`, the service span has an `exception` event, and a registry Error log
  record carries that trace's `traceId` and the failing span's `spanId`. On the CLI side the `POST` span is Error, the
  push exits 0 and prints nothing, its root is Error with `error.type`, and the CLI's Warn log record for the failure
  carries the same trace id (cli#296).
- **Scenario 3, a hook's push joins the hook's trace.** A `Stop` payload naming a fixture transcript is piped to
  `protostar capture --hook Stop`. The trace holds `protostar capture` (`protostar.hook.event=Stop`) with
  `protostar sessions push` as its child, from another `process.pid`, and the registry's spans under that.
- **Scenario 4, no content leaves either program.** Fixtures carry a canary (a fresh Guid per run) in a SKILL.md body,
  a transcript's text, a memory file and a search query (`protostar search <canary>`), and the run uses an access token
  whose value is known. No attribute, event attribute, log body or log attribute from either service contains the
  canary or the token, and no CLI attribute contains the temp home folder's path.
- **Scenario 5, off is off.** The same `skills push` with no endpoint configured sends nothing from the CLI, and the
  registry's `POST /v1/skills` span has no parent.

### Codification

- **AGENTS.md** gains a "Telemetry" section (in this PR).
- **Mechanical checks:**
  - `TelemetryArchitectureTests` (unit): every `SetTag`/`AddTag` key in the CLI's IL is a `CliAttributes` constant or
    an allowed semantic-convention name; the only `HttpClient` that propagates is `RegistryApi`'s; the only code that
    starts a protostar child process is `BackgroundPush`, so `TRACEPARENT` cannot be forgotten in a new one; and no
    method calls `LoggerExtensions.Log*`.
  - `HookModeArchitectureTests` (unit, cli#304): every hook mode is a method marked `[HookMode]`, and nothing it can
    reach records a backup other than through `CaptureRecords.AppendFromHook` or writes to standard output, except
    `capture`'s one transcript line; a `--hook`, `--from-hook` or hidden `--session` option on a command with no such
    method fails it.
  - `scripts/check-hook-cost.mjs` in CI (11.12) holds the budget above.
  - The end-to-end canary scenario holds "no content" for both programs, including library instrumentation.

## Decomposition

Stories filed with this record, as sub-issues of #252, are listed in registry ADR 0011's "Decomposition", the one
table for the epic. The CLI's are 11.6 to 11.9, 11.11 and 11.12:

| Story | Issue | What | Depends on |
|---|---|---|---|
| 11.6 | #263 | CLI telemetry core: endpoint detection, nothing loaded when off, the root span, HttpClient propagation, OTLP logs, one deadline, the architecture tests | nothing |
| 11.7 | #264 | Hooks, detached pushes and the stdio MCP server | 11.6 |
| 11.8 | #265 | `protostar telemetry`: show and set the endpoint | 11.6 |
| 11.9 | #266 | The cross-program end-to-end test | 11.7, registry 11.4 |
| 11.11 | #267 | Send through the registry's relay | 11.8, registry 11.10 |
| 11.12 | #268 | The hook cost check in CI | 11.6 |

## Open questions (new, for the owner)

4. **Should a signed-in CLI use the registry's relay without being told to,** whenever the registry offers it? That
   would turn telemetry on for every signed-in machine. Recommend no: the relay is one more endpoint the user
   configures (`protostar telemetry endpoint registry`), which keeps answer 1's rule (on when configured) and keeps a
   self-hosted registry's users from sending by surprise.

   **Answered 2026-12-16 (#252): automatic.** A signed-in CLI with no endpoint of its own sends through
   `{registry}/v1/telemetry` whenever the registry lists `otlp-relay` (cli#267). An endpoint of its own,
   `protostar telemetry off` (a saved `telemetry.off`, added for this) and `OTEL_SDK_DISABLED=true` win over it. Whether
   the registry relays is kept from the last `/v1/meta` read (`telemetry-relay.json`), so no process, a hook least of
   all, asks before it starts; the token is the stored one, never refreshed for telemetry. There is no
   `telemetry endpoint registry`.
5. **Should `e2e (ubuntu-latest)` be a required check?** It runs a registry image, so a registry regression could block
   a CLI merge. Recommend required, with the registry image pinned by digest and bumped by a deliberate PR, so the
   check fails only on what the PR changed or what the bump brought in.

## Consequences

- **A configured endpoint costs every hook about 250 to 300 ms** on the dev VM, within the budget, and nothing when
  none is configured. Someone who configured `OTEL_EXPORTER_OTLP_ENDPOINT` for another tool (Claude Code's own
  telemetry uses the same variables) gets protostar's telemetry sent there too. That is answer 1 as decided, and
  `OTEL_SDK_DISABLED` or a protostar setting can turn it off.
- **Three packages join the CLI:** `OpenTelemetry` (with the OTLP exporter), `OpenTelemetry.Instrumentation.Http`, and
  `Microsoft.Extensions.Logging`. The single-file binary grows by a few MB.
- **A detached push's trace outlives its root.** Viewers show this fine; a query for "traces shorter than X" sees the
  hook's span, not the upload.
- **A new CI job with Docker**, a few minutes per PR.

## Options considered

- **Link the detached push to the hook instead of parenting it.** Each would be its own trace, and the hook's trace
  would end at the hand-off. Rejected: the owner asked for one trace per action, and a push started by a hook is that
  hook's action.
- **A hidden `--traceparent` option for the child.** Works on Windows without touching the hook's environment.
  Rejected because every command must read `TRACEPARENT` anyway (harnesses and CI set it), and one way in is simpler;
  the Windows set-and-restore is four lines.
- **Defer a hook's export to the detached child** (spool the finished spans to a file the child sends). Keeps the SDK
  out of the hook entirely. Kept as the fallback if the on budget is missed: it adds a file format and a second
  sender, and only `Stop` and `SessionEnd` have a child to send.
- **Turn on ReadyToRun to cut the SDK's start-up.** The probe built with `PublishReadyToRun` plus compression halved
  provider construction (about 80 ms) but made the bare start slower (211 ms), since the compressed bundle is larger.
  Not worth deciding here; 11.12's check gives the numbers to decide it later.
- **A process-long root span for `protostar mcp`.** Rejected above: one trace per day.
- **On by default to the owner's collector.** Superseded by the owner's answer 1.

## References

- [semconv-cli] Semantic conventions for CLI programs: https://opentelemetry.io/docs/specs/semconv/cli/cli-spans/
- [env-carriers] Environment variables as context propagation carriers: https://opentelemetry.io/docs/specs/otel/context/env-carriers/ (and the 2026 call to stabilize it: https://opentelemetry.io/blog/2026/environment-variable-context-propagation/)
- [semconv-mcp] Semantic conventions for MCP: https://github.com/open-telemetry/semantic-conventions-genai/blob/main/docs/gen-ai/mcp.md
- [otel-otlp] OTLP exporter README (variables, defaults): https://github.com/open-telemetry/opentelemetry-dotnet/blob/main/src/OpenTelemetry.Exporter.OpenTelemetryProtocol/README.md; the default timeout of 10 s is the specification's, https://opentelemetry.io/docs/specs/otel/protocol/exporter/
- [otel-net-trace] OpenTelemetry .NET, "Tracing: best practices" (dispose the provider or lose spans): https://github.com/open-telemetry/opentelemetry-dotnet/blob/main/docs/trace/README.md
- [otel-net-logs] OpenTelemetry .NET, "Logging: best practices": https://github.com/open-telemetry/opentelemetry-dotnet/blob/main/docs/logs/README.md
- [dotnet-env] `ProcessStartInfo.Environment` (throws when `UseShellExecute` is true): https://learn.microsoft.com/dotnet/api/system.diagnostics.processstartinfo.environment
- Registry ADR 0011 for the conventions and the remaining references.
