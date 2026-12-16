---
sidebar_position: 3
title: Troubleshooting
---

# Troubleshooting

Fixes for the issues you are most likely to hit, grouped by where they show up.

## Install & PATH

### `protostar: command not found` right after installing

`PATH` changes only apply to **new** shell sessions. Close and reopen your
terminal, then try again. If you installed with `--no-modify-path`, add the
install directory to your `PATH` yourself.

### The install script can't download a binary

The one-liner pulls from the latest
[GitHub release](https://github.com/voidprojectssoftware/protostar-cli/releases).
Check that you are online and not behind a proxy that blocks
`raw.githubusercontent.com` or `github.com`. As a fallback, download the binary
for your platform from the releases page and run `protostar install` directly —
see [Installation](../get-started/installation.md).

### First run is slow

Expected for now. The binary is self-contained and untrimmed, so startup is JIT.
A leaner, faster build is tracked as separate performance work.

## Connecting your harness

### `install-hooks` reports "already up to date" and I expected a change

That is the idempotency guarantee working: protostar found its managed entries
already present and identical, so it wrote nothing. If you changed the binary
location, pass `--exe-path` (or just re-run after moving it) to update the path
the hooks call.

### protostar refuses to edit my `settings.json`

If the file is not valid JSON, protostar will not touch it — it surfaces the error
instead of risking your settings. Fix the JSON (a trailing comma is the usual
culprit) and re-run.

### Nothing seems to happen when I use a skill

Capture currently **acknowledges** events but does not upload them yet — syncing
is not built yet. To confirm the hook is firing, check your harness transcript for
a line like `protostar capture: PostToolUse (… bytes)`.

## Authentication

### `'<' is an invalid start of a value`, or "not a protostar registry"

You pointed `--registry` at a URL that returns a **web page (HTML)** instead of
the registry API. The fix is to use the API's address. If you are running the
registry locally under .NET Aspire, the most common mistake is using the **Aspire
dashboard** port instead of the `api` resource — use the `api` URL (e.g.
`https://localhost:7443`). protostar even hints at this when it detects an Aspire
dashboard response.

### "Could not reach the registry"

The registry URL is wrong or the service is down. Verify it responds:

```bash
curl -k https://localhost:7443/v1/meta
# {"service":"protostar-registry","version":"…","apiMajors":[1]}
```

### Sign-in says the registry's API major is unsupported

The CLI and registry version independently and agree on an **API contract**. This
message means the registry only speaks a major your CLI doesn't, and says which of
the two to update. For the CLI that is
[`protostar update`](../guides/manage-your-installation.md#update-protostar). The model is explained in [Registry concepts](/registry/concepts).

### "The registry refused the access token"

The token in `PROTOSTAR_TOKEN`, or the one this machine signed in with through `auth login --token`, was revoked, has
expired, or belongs to another registry; the registry does not say which. On a machine that is signed in,
`protostar auth token list` shows the ones that exist. Create another and set `PROTOSTAR_TOKEN` to it, or sign in with
it again (`protostar auth login --token-stdin`): with the same name it stays the same machine.

### "This protostar needs registry 0.14.0 or newer" {#registry-outdated}

This protostar works only with a registry of version 0.14.0 or newer. Every command that asks the registry
reads its version once, from `/v1/meta` (the same request that lists its capabilities), and refuses an
older one before it writes anything, here or in the registry. The message names this protostar's version,
the registry's, and how to update it. With `--json` the error code is `registry_outdated` and the exit code
is 1. Signing in (`auth login`) is refused the same way, before the browser opens, and so are the MCP
tools of `protostar mcp`.

Update the registry. On a home server, from its folder:

```bash
./registry.sh update
```

[Upgrade, back up and restore](/registry/self-hosting/maintain) covers the other ways to run it. Nothing
on this machine needs to change, and nothing was lost: what the hooks did not back up meanwhile is backed
up by the next push or `protostar sync`.

What counts as the version:

- **A release** (`0.13.2`) older than 0.14.0 is refused.
- **A dev build** reports a pre-release version: an edge image (`0.14.1-alpha.0.3`), or `0.1.0-alpha.0`
  from an image built without its git history. Its version says nothing reliable about its age, so it is
  judged by its capabilities alone.
- **Any registry** that lists no capabilities, or lacks one that every 0.14.0 registry lists, is refused
  whatever version it reports. The message names the first one missing.

The capture hooks never fail noisily because of this. Against an older registry a hook, and the
background push it starts, does nothing, writes nothing, records no failure and exits 0. Run any command
(`protostar status`, say) to see why nothing is backing up.

To see what a registry reports:

```bash
curl -k https://localhost:7443/v1/meta
# {"service":"protostar-registry","version":"0.14.0","apiMajors":[1],"capabilities":["skills","sessions",…]}
```

### "This registry is too old for …" {#registry-too-old}

A shared registry can lag behind the CLI. Every registry this protostar uses is
0.14.0 or newer (see [above](#registry-outdated)), so this message is now only
about features added after 0.14.0. Before a command uses a feature added
within API v1, it checks the registry's **capabilities** (the `capabilities`
list in `/v1/meta`) and, when the feature is missing, stops with this message
instead of failing on a 404. With `--json` the error code is
`registry_incompatible`. Update the registry; nothing on this machine needs to
change. To see what a registry offers:

```bash
curl -k https://localhost:7443/v1/meta
# {"service":"protostar-registry","version":"…","apiMajors":[1],"capabilities":["skills","sessions",…]}
```

What each command needs:

| Commands | Capabilities |
|---|---|
| `skills push`, `pull`, `remote`, `setup` | `skills`; with project skills also `project-skills` and `projects` |
| `skills push` without `--force` | `stale-skill-push` (see below) |
| `skills rename`, `skills delete` | `skill-rename`, `skill-delete` |
| `agents push` | `agents`; with project agents also `projects` |
| `agents list`, `agents pull`, the Agents step of `setup` | `agents`, `agent-content`; with project agents also `projects` |
| `agents rename`, `agents delete` | `agents`; also `projects` unless `--personal-only` |
| `cluster` | `clusters` |
| `project` | `projects` |
| `auth token`, and every command with `PROTOSTAR_TOKEN` set | `access-tokens` |
| `sessions push`, `list` | `sessions` |
| `sessions show` (and `--json`) | `sessions`, `redacted-read` (`session-skills` and `session-agents` are used when listed) |
| `sessions status --verify` | `sessions`, `transcript-lookup` |
| `memories push` | `memory` |
| `memories pull` | `memory`, `memory-content` (`memory-base-versions` is used when listed) |
| `memories list` | `memory` |
| `memories show` | `memory-redacted-read` |
| `memories delete` | `memory`, `memory-delete` |
| `search` | `search`; with `--kind agent`, also `agent-search` |
| MCP `get_session` | `redacted-read` |
| MCP `get_session_skills` | `session-skills`, `redacted-read` |
| MCP `get_memory` | `memory-redacted-read` |
| MCP `search` with `kind: agent` | `search`, `agent-search` |
| MCP `get_agent` | `agent-content` |

A registry from before the list sends no `capabilities` at all. That counts as
**unknown**: commands go ahead as they always did, and a 404 gets the same
message. The exceptions are `sessions show`, `memories show` and the MCP tools: they refuse a
registry that cannot list `redacted-read`, `memory-redacted-read`,
`session-skills` or `agent-content` (and searching agents refuses one that cannot
list `agent-search`), because a registry that ignores the request to redact would
serve secrets (agents run `sessions show --json` through a shell too), and
refusing is the lesser harm.

A registry that lists capabilities without `stale-skill-push` cannot tell when a
push would replace a newer version pushed from another machine. `skills push`
refuses it and says so; `skills push --force`, which keeps your copy anyway,
pushes with a warning. The capture hook never forces, so its skill backups wait
for the registry to be updated.

Background backups (the capture hooks) never fail the harness over this. They
record the reason, and `protostar status` shows it, for example "Memory backups
are failing … This registry is too old for memory backups".

### The browser never returns / sign-in times out

On a headless machine, the browser can't open. Use `--no-browser` to print the URL
and complete it elsewhere, and raise `--timeout` if you need more time. See
[Authenticate](../get-started/authenticate.md).

### HTTPS / certificate errors against a local registry

Trust the ASP.NET Core dev certificate once: `dotnet dev-certs https --trust`.
This is required because the registry refuses plain HTTP.

## Still stuck?

Open an issue in the relevant repo — the **"Edit this page"** link at the bottom
of any doc takes you to its source, and the repo's issues are linked from there.
