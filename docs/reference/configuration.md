---
sidebar_position: 2
title: Configuration & file locations
---

# Configuration & file locations

Where protostar stores things, and the environment variables that change its
behavior.

## Environment variables

| Variable | Affects | Default |
|---|---|---|
| `PROTOSTAR_REGISTRY_URL` | The registry every command (hooks included) talks to | the saved default, then `https://localhost:7443` |
| `PROTOSTAR_TOKEN` | An [access token](#access-tokens) to use instead of any stored sign-in, for a machine without a browser. It also means no command asks anything, as `PROTOSTAR_NO_INPUT` does: a container or a CI job has nobody to answer | none |
| `PROTOSTAR_CONFIG_DIR` | Where your session/credentials are stored. A full path: [a relative one is refused](#the-protostar-folder) | `~/.protostar` |
| `PROTOSTAR_NO_UPDATE_CHECK` | Set to any value, such as `1`, to stop protostar telling you about versions unasked: the daily notice that a newer protostar exists, and the [what's new](./commands.md#whats-new) block on the first run after an update. One variable covers both, since both are the same kind of interruption. `protostar update` and `protostar changelog` still work and still print release notes | off |
| `PROTOSTAR_NO_INPUT` | `1` (or `true`) means no command asks anything, as [`--no-input`](./commands.md#global) does. `CI=true`, which CI services set, and an access token in `PROTOSTAR_TOKEN` do the same | off |
| `PROTOSTAR_HARNESS_ROOT` | The harness config root `install-hooks` writes to | the harness default (e.g. `~/.claude`) |
| `CLAUDE_CONFIG_DIR` | Claude Code's own config root, honored when set | `~/.claude` |
| `PROTOSTAR_CLAUDE` | The `claude` command: `setup` runs it to register the MCP server, `configs pull` to write MCP servers, and finding it is [one sign that Claude Code is installed](#when-a-harness-counts-as-installed). A path that does not exist means "no `claude`": setup prints the command instead | the first `claude` on `PATH` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Turns [telemetry](#telemetry) on: where each command's trace and log records are sent, an absolute `http` or `https` URL such as `http://localhost:4318` | none: nothing is sent |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `http/protobuf` or `grpc`, for the endpoint above | `http/protobuf` (not .NET's own default of `grpc`) |
| `OTEL_EXPORTER_OTLP_HEADERS` | Headers sent with every export to `OTEL_EXPORTER_OTLP_ENDPOINT`, such as an API key: `key1=value1,key2=value2`. Not sent to the endpoint saved in `config.json`, which has its own | none |
| `OTEL_EXPORTER_OTLP_TIMEOUT` | How long, in milliseconds, a command, a background push or the MCP server waits at exit to send its telemetry. A positive whole number; anything else is ignored. A hook ignores it and keeps its 300 ms | 2000 for a command, 5000 for a background push and the MCP server |
| `OTEL_SDK_DISABLED` | `true` turns telemetry off, whatever endpoint or registry relay is configured | off |
| `TRACEPARENT`, `TRACESTATE` | A W3C trace context the command's trace continues, as a CI step or a harness may set it. An invalid value is ignored | none |

A `--flag` always wins over the matching environment variable. For example,
`--registry` overrides `PROTOSTAR_REGISTRY_URL`, and `--harness-home` overrides
`PROTOSTAR_HARNESS_ROOT`.

### Registry resolution order

Every command picks its registry the same way, including the capture hooks that
Claude Code runs in the background:

1. `--registry <URL>` (command flag)
2. `PROTOSTAR_REGISTRY_URL`
3. The default saved in `~/.protostar/config.json`
4. The built-in default, `https://localhost:7443`

`protostar setup` and `protostar auth login` save the registry you signed in to as
the default once sign-in succeeds (setup also saves it when you were already
signed in). That is how hooks reach your registry: the hook commands written to
the harness settings carry no URL, and the shell Claude Code starts from usually
does not export `PROTOSTAR_REGISTRY_URL`.

`protostar auth logout` keeps the saved default. It says which registry to use,
not who is signed in, so after a logout the next `auth login` and every hook
still go to the same registry. Sign in to another registry, or edit the file, to
change it.

`protostar auth status` prints where the registry it checked came from:

```console
$ protostar auth status
Signed in to https://registry.example as alice.
Registry from /home/alice/.protostar/config.json (saved by setup or auth login).
```

### Telemetry

protostar sends OpenTelemetry traces and log records when an OTLP endpoint is configured, or when you are signed in to
a registry that relays them, and nothing at all otherwise. Each command is one trace: a root span named for the command (`protostar skills push`), a client span for each
request to the registry, and the registry's own spans under those, because each request carries a `traceparent`
header. A command that exits with a code other than 0 is marked as an error, with its exit code.

- **Hooks.** A hook is one trace too, `protostar capture`, which says which harness event it ran for
  (`protostar.hook.event`), what it did (`protostar.capture.action`: `skill-backed-up`, `session-handed-off`,
  `changes-handed-off`, `ignored` or `failed`) and, for a skill, the skill's name. The backups a hook starts in the
  background (`sessions push`, `agents push`, `configs push`) are children of the hook's span in the same trace,
  handed it through `TRACEPARENT`; a session push that the `Stop` hook's 30-second throttle skipped says
  `protostar.outcome=skipped`. The background push starts after the hook has finished, so in a trace view it begins
  after its parent ends.
- **The MCP server** (`protostar mcp`) has no trace of its own, since it runs for as long as the agent's session. Each
  request the agent makes is its own trace (`tools/call search`), or part of the agent's trace when the client sends a
  `traceparent` in the request's `_meta`, with that tool's registry requests under it. Tool arguments and results are
  not recorded.

Telemetry is on when, in order:

1. `OTEL_EXPORTER_OTLP_ENDPOINT` is set to an absolute `http` or `https` URL;
2. otherwise, `config.json` in the [protostar folder](#the-protostar-folder) has one under `telemetry.endpoint`,
   saved by [`protostar telemetry endpoint`](commands.md#protostar-telemetry):
   `{ "telemetry": { "endpoint": "http://localhost:4318", "headers": { "x-api-key": "..." } } }`. It is there for
   hooks, which run with your harness's environment rather than your shell's;
3. otherwise, when you are signed in (a browser sign-in, an access token stored by `auth login --token`, or
   `PROTOSTAR_TOKEN`) to a registry that relays telemetry (it lists `otlp-relay` in `/v1/meta`), protostar sends
   through it: traces to `{registry}/v1/telemetry/v1/traces` and log records to `{registry}/v1/telemetry/v1/logs`. See
   [The registry's relay](#the-registrys-relay).

`OTEL_SDK_DISABLED=true` turns it off whatever is configured, and so does `telemetry.off`, saved by
[`protostar telemetry off`](commands.md#protostar-telemetry-off--on) for every command and hook on the machine (`protostar
telemetry on` removes it). A value that is not a URL turns nothing on and never fails
a command, and a variable that is set but invalid is not overridden by the file. [`protostar telemetry`](commands.md#protostar-telemetry)
says which of these applies and why, and `protostar status` has a line for it.

- **Headers go with their endpoint.** `OTEL_EXPORTER_OTLP_HEADERS` is sent with `OTEL_EXPORTER_OTLP_ENDPOINT`, and
  `telemetry.headers` with `telemetry.endpoint`, never one with the other: a collector's key in your shell is not sent
  to the collector your hooks use, or the other way round. Header values are never printed, only their names, and
  `config.json` is readable by you alone (0600 on Linux and macOS) because it may hold one.

#### The registry's relay

A machine that cannot reach a collector, such as a laptop away from home or a container, sends through the registry it
is signed in to, which forwards to the registry's own collector. Nothing has to be configured: it is used whenever
nothing above names an endpoint and the registry offers it. An endpoint of your own, `protostar telemetry off` and
`OTEL_SDK_DISABLED=true` all win over it, and a registry that does not list `otlp-relay` (every registry before
v0.16.0) is never sent anything.

- **Credentials.** Each export carries your sign-in's access token as `Authorization: Bearer`, as every request to the
  registry does; a read-only token is enough. A browser sign-in also names this machine in `Protostar-Machine` once the
  machine is registered with the registry, as `protostar mcp` does; with an access token the registry stamps the
  token's own machine. The token is never printed (`protostar telemetry` shows the header names only), never written to
  a span, a log record or an environment variable, and never refreshed for telemetry: a browser sign-in whose token has
  expired sends nothing until a command renews it.
- **Hooks never ask.** Whether the registry relays is learned whenever a command or hook reads the registry's
  `/v1/meta` anyway, and kept in `telemetry-relay.json` in the [protostar folder](#the-protostar-folder), which lists
  only registries that relay. A hook uses what is kept and sends nothing through a registry not yet known to relay.
  `protostar telemetry` asks the registry when the relay is what would be used.
- **Refusals are dropped.** The relay answers `401` to a sign-in it does not accept, `404` when it has been turned off,
  `413` past 1 MiB a request, `429` past its rate (600 requests a minute per token) and `503` when its queue is full.
  Each drops that batch at once, quietly: never retried, never printed, and never a failed command.
- **Protocol.** Always `http/protobuf`, whatever `OTEL_EXPORTER_OTLP_PROTOCOL` says, since the relay takes no gRPC.

A registry whose certificate is trusted only by [its key](commands.md#certificates) gets no relayed telemetry: that key counts
for the registry's own requests and nothing else. Trust the certificate on the machine to relay through it.

#### What is sent, and what it costs

- **What is sent:** command names, exit codes, request methods, status codes and timings, the registry's host, and the
  version of protostar (`service.name` is `protostar`). Never command-line arguments, file contents, transcripts,
  memory, search text, tokens, your user name or host name, or paths under your home folder.
- **What it costs:** with no endpoint and no relay, nothing: no OpenTelemetry code is loaded. With one, each command waits at most
  2 seconds at exit to send what is left (a hook, 300 ms; a background push and the MCP server, 5 seconds), and what does not make it in time is dropped, never retried
  and never printed. `OTEL_EXPORTER_OTLP_TIMEOUT` changes the wait for a command, a background push and the MCP server
  (milliseconds, as the OpenTelemetry specification defines it), but never a hook's 300 ms, which is a promise about
  your harness session. With `http/protobuf`, a hook also
  sends the collector an empty trace export as it starts, to learn whether it is there. A collector that has not
  answered by the time the hook ends is waited for only until that deadline counted from start-up, or half of it
  from the end, whichever is later, and one that cannot be reached is not waited for at all: a collector that is down
  costs a hook far less than the whole deadline. A hook that ran slowly (a busy machine) waits the whole deadline.
- **The protocol** is `http/protobuf`, which collectors receive on port 4318, unless `OTEL_EXPORTER_OTLP_PROTOCOL` is
  `grpc` (port 4317). With `http/protobuf` the signal's path is added to the endpoint (`/v1/traces`, `/v1/logs`).
- **Shared variables.** Other tools, Claude Code among them, read the same `OTEL_*` variables. If your shell sets
  `OTEL_EXPORTER_OTLP_ENDPOINT` for one of them, protostar sends there too; set `OTEL_SDK_DISABLED=true` for protostar
  alone to stop it.
- **A stale `TRACEPARENT`.** A shell that exported `TRACEPARENT` once puts every command run from it into that one
  trace, as the OpenTelemetry specification asks. Unset it to give each command a trace of its own.
- **Requests to GitHub** (looking for updates) carry no trace context and are not traced, and neither is sign-in.

### Access tokens

Set `PROTOSTAR_TOKEN` to a value from
[`protostar auth token create`](commands.md#protostar-auth-token-create) and every command, the MCP server and the
capture hooks use it, with nothing stored.

- It wins over a stored sign-in. It is never written to disk, never refreshed and never printed. When it stops
  working the command says so and does not fall back to the sign-in.
- The machine is the token's: its name and id replace those in `machine.json`, so every container with the token is one
  machine.
- With a read-only token `protostar sync` pulls, uploads nothing and says so once. The push commands say why they do
  nothing and exit `1`. The hooks do nothing and report no failure.
- It is only sent over HTTPS, or to a registry on this computer.

[Run it in a container](/registry/self-hosting/containers) walks through it.

On a machine you log into, sign in with the token instead: `protostar auth login --registry URL --token-stdin` (or
`--token VALUE`, which `auth token create` prints ready to paste). The registry checks it first, and it is then stored
in `credentials.json` as a browser sign-in is, mode 600. It is used as `PROTOSTAR_TOKEN` is, with the token's machine
(named after this host, though, not the token) and the same read-only rules, but `PROTOSTAR_TOKEN` still wins over it when set, and `auth logout` removes it. See
[Remote machines](../get-started/authenticate.md#remote-machines).

### Harness root resolution order

When `install-hooks` decides which directory to write to, it checks, in order:

1. `--harness-home <DIR>` (command flag)
2. `PROTOSTAR_HARNESS_ROOT` (applies to any harness)
3. The harness's own variable (e.g. `CLAUDE_CONFIG_DIR` for Claude Code)
4. The harness default (e.g. `~/.claude`)

### When a harness counts as installed

Claude Code counts as installed when any of these is true:

- `~/.claude` exists;
- the `claude` command is on `PATH` (looking for it does not run it);
- `--harness-home`, `PROTOSTAR_HARNESS_ROOT` or `CLAUDE_CONFIG_DIR` names a folder, even one that does not exist yet.

So it works in a container where Claude Code has never run: the folder is created when there is something to write in
it. With none of these, protostar never creates `~/.claude`, and `setup` and `sync` exit `1` and say what to do.

## Files protostar reads and writes

| Path | What it is |
|---|---|
| `~/.protostar/credentials.json` | Your saved registry session (tokens). Owner-only permissions: `0600` on Unix, the per-user profile ACL on Windows. Override the directory with `PROTOSTAR_CONFIG_DIR`. When it exists but cannot be read, or is not a valid credentials file, commands say so and name it rather than count you signed out, and nothing writes over it, except `auth login`, which replaces a file that is not valid. |
| `~/.protostar/credentials.json.lock` | Held by the one protostar renewing a sign-in, so two never spend the same refresh token: another that needs it waits, then uses the token the first saved. Hooks never renew a sign-in; with an expired one they skip, and the next command you run renews it. Left in place, empty. |
| `~/.protostar/trusted-keys.json` | The [keys you trusted](commands.md#certificates) for registries whose certificate no authority signed: a fingerprint and a date for each registry. Not secret, but owner-only, since it decides which server gets your sessions. When it exists but cannot be read, nothing is sent to an `https` registry until you fix or delete it. |
| `~/.protostar/config.json` | Your default registry, written by `setup` and `auth login`: `{ "registry": "https://registry.example" }`, and the [telemetry](#telemetry) endpoint and headers, `telemetry.endpoint` and `telemetry.headers`, when you save them with `protostar telemetry endpoint`. Owner-only (`0600` on Unix), since a header may be a collector's key. Read leniently: a missing or malformed file means no default, and unknown fields are ignored and kept when protostar rewrites it. `protostar telemetry endpoint` never writes over a file it cannot read as JSON. An invalid URL in `registry` is an error that names the file. Lives under `PROTOSTAR_CONFIG_DIR` when that is set. |
| `~/.protostar/skill-ledger.json` | What protostar last backed up or pulled for each skill, per registry, so an unchanged skill is not uploaded again. |
| `~/.protostar/config-ledger.json` | What each [`configs pull`](commands.md#config-pull) wrote, per registry, harness folder and source machine: the version applied and a hash of each entry as it was here and on the source. It is how a later pull tells an entry changed here from one it put there, so it removes only what it wrote and calls a change on both sides a conflict. A missing or unreadable ledger means nothing is removed and nothing is a conflict. |
| `~/.protostar/clusters/` | The [cluster](commands.md#sync-one-cluster) this machine keeps to, one file per registry: its id and name, its members at the last sync, and the skills and agents left alone. Written by `sync NAME`, removed by `sync --all`. |
| `~/.protostar/sessions/` | How much of each session transcript has reached each registry (one file per transcript), so a push sends only what is new. |
| `~/.protostar/machine.json` | This machine's id and name, which sessions are filed under. The id is what `sessions list --machine` takes. |
| `~/.protostar/capture.log` | Problems from the capture hooks and their background pushes that you may need to act on. |
| `~/.protostar/capture-records.jsonl` | One JSON line per backup (kind, outcome, counts, error message; never content), read by `protostar status`: each background backup, and each backup that worked from a `setup`, `sync` or push you ran, marked `"fromCommand": true`. Rotated at 256 KiB to `capture-records.1.jsonl`. |
| `~/.protostar/update-check.json` | When protostar last looked for a newer version, and the newest one it found. |
| `~/.protostar/version-seen.json` | The newest protostar version this machine has shown the [what's new](./commands.md#whats-new) notes for, or the version that last ran. |
| `<harness>/settings.json` | Your harness settings. `install-hooks` surgically adds or removes only its own `hooks` entries here and leaves the rest untouched. For Claude Code this is `~/.claude/settings.json`. |
| The install directory | Where the `protostar` binary lives. Defaults to `%LOCALAPPDATA%\Programs\protostar` on Windows and `~/.local/bin` on Linux/macOS, added to `PATH`; override with `protostar install --dir`. |

### The protostar folder

protostar keeps its files in `~/.protostar`, even when your home folder does not exist yet: both are created when there is
something to write. They are never put in the current folder, which may be a checkout they could be committed from. So a
command that needs the folder stops and names `PROTOSTAR_CONFIG_DIR` when:

- you have no home folder: `HOME` is not set and the system does not know your user, as in some containers;
- `PROTOSTAR_CONFIG_DIR` is a relative path.

With no home folder, set `HOME`: .NET cannot check the registry's HTTPS certificate without it, so `PROTOSTAR_CONFIG_DIR`
alone is not enough for an `https://` registry. The folder `HOME` names need not exist.

Hooks never fail your harness for this. `protostar status` shows the same message.

:::tip Keep separate sessions
Because `PROTOSTAR_CONFIG_DIR` relocates the whole credential store and the saved
default registry, you can keep independent sign-ins per registry or per project by
pointing it at different directories.
:::

## Safety properties worth knowing

- **Non-destructive harness edits.** Hook installation parses your existing
  `settings.json`, changes only protostar's own entries, and refuses to write if
  the file is not valid JSON.
- **Idempotent.** Re-running `install-hooks` reproduces identical output rather
  than duplicating entries, so it is safe to run in setup scripts.
- **No secrets on disk during sign-in.** Auth uses PKCE; only the resulting
  session tokens are stored, under owner-only permissions.
