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

### "This protostar speaks registry API v1, but the registry supports …" {#registry-incompatible}

The CLI and registry version independently and agree on an **API contract**. This
message means the registry only speaks a major your CLI doesn't, and says which of
the two to update. Every command that asks the registry checks this first, whatever
the sign-in (browser or access token), and stops before it writes anything, here or in
the registry. With `--json` the error code is `registry_incompatible` and the exit code
is 1; hooks do nothing, quietly, until it is fixed. For the CLI that is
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

This protostar needs registry 0.14.0 or newer, and refuses an older one before
any command uses it, with the message in
[the section above](#registry-outdated). Every feature a 0.14.0 registry lists
is therefore there, and no command checks them one by one any more.

You can still meet this message when a registry answers 404 on a route it
should have, for example because something in front of it (a proxy, or a
registry built from an unusual branch) does not pass the route on. With
`--json` the error code is `registry_incompatible`. Update the registry, or
check what answers at its address; nothing on this machine needs to change. To
see what a registry reports:

```bash
curl -k https://localhost:7443/v1/meta
# {"service":"protostar-registry","version":"0.14.0","apiMajors":[1],"capabilities":["skills","sessions",…]}
```

Two capabilities came after 0.14.0, and protostar uses each only when the
registry lists it, without failing when it does not:

| Capability | When the registry does not list it |
|---|---|
| `memory-written-at` | Memory is dated by when it was backed up, not by when it was written on its machine. |
| `otlp-relay` | Telemetry is not sent through the registry; set an OTLP endpoint yourself to send it elsewhere. |

Background backups (the capture hooks) never fail the harness over this. They
record the reason, and `protostar status` shows it, for example "Memory backups
are failing … This registry is too old for memory backups".

### The browser never returns / sign-in times out

On a headless machine, the browser can't open. Use `--no-browser` to print the URL
and complete it elsewhere, and raise `--timeout` if you need more time. See
[Authenticate](../get-started/authenticate.md).

### The registry's certificate is not trusted {#certificate-refused}

Run `protostar setup --registry URL`. When the only fault is that no authority signed the certificate, it shows the
fingerprint of its key and asks whether to trust it. See
[A certificate no authority signed](commands.md#certificates).

- **"The key of ... is not the one this machine trusts":** the server has a new key, or something else is answering. Get
  the fingerprint from the server itself before you accept it.
- **"its certificate expired" or "is for another name":** the server needs another certificate. Trusting the key does not
  help.
- **A local development registry:** `dotnet dev-certs https --trust` trusts the ASP.NET Core development certificate for
  everything on the machine, the browser included.

## Still stuck?

Open an issue in the relevant repo — the **"Edit this page"** link at the bottom
of any doc takes you to its source, and the repo's issues are linked from there.
