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
| `PROTOSTAR_TOKEN` | An [access token](#access-tokens) to use instead of any stored sign-in, for a machine without a browser | none |
| `PROTOSTAR_CONFIG_DIR` | Where your session/credentials are stored. A full path: [a relative one is refused](#the-protostar-folder) | `~/.protostar` |
| `PROTOSTAR_NO_UPDATE_CHECK` | Set to any value, such as `1`, to stop protostar telling you about versions unasked: the daily notice that a newer protostar exists, and the [what's new](./commands.md#whats-new) block on the first run after an update. One variable covers both, since both are the same kind of interruption. `protostar update` and `protostar changelog` still work and still print release notes | off |
| `PROTOSTAR_HARNESS_ROOT` | The harness config root `install-hooks` writes to | the harness default (e.g. `~/.claude`) |
| `CLAUDE_CONFIG_DIR` | Claude Code's own config root, honored when set | `~/.claude` |
| `PROTOSTAR_CLAUDE` | The `claude` command: `setup` runs it to register the MCP server, `configs pull` to write MCP servers, and finding it is [one sign that Claude Code is installed](#when-a-harness-counts-as-installed). A path that does not exist means "no `claude`": setup prints the command instead | the first `claude` on `PATH` |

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
Logged in to https://registry.example as alice.
Registry from /home/alice/.protostar/config.json (saved by setup or auth login).
```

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
and the same read-only rules, but `PROTOSTAR_TOKEN` still wins over it when set, and `auth logout` removes it. See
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
| `~/.protostar/config.json` | Your default registry, written by `setup` and `auth login`: `{ "registry": "https://registry.example" }`. Read leniently: a missing or malformed file means no default, and unknown fields are ignored and kept when protostar rewrites it. An invalid URL in `registry` is an error that names the file. Lives under `PROTOSTAR_CONFIG_DIR` when that is set. |
| `~/.protostar/skill-ledger.json` | What protostar last backed up or pulled for each skill, per registry, so an unchanged skill is not uploaded again. |
| `~/.protostar/config-ledger.json` | What each [`configs pull`](commands.md#config-pull) wrote, per registry, harness folder and source machine: the version applied and a hash of each entry as it was here and on the source. It is how a later pull tells an entry changed here from one it put there, so it removes only what it wrote and calls a change on both sides a conflict. A missing or unreadable ledger means nothing is removed and nothing is a conflict. |
| `~/.protostar/clusters/` | The [cluster](commands.md#sync-one-cluster) this machine keeps to, one file per registry: its id and name, its members at the last sync, and the skills and agents left alone. Written by `sync NAME`, removed by `sync --all`. |
| `~/.protostar/sessions/` | How much of each session transcript has reached each registry (one file per transcript), so a push sends only what is new. |
| `~/.protostar/machine.json` | This machine's id and name, which sessions are filed under. The id is what `sessions list --machine` takes. |
| `~/.protostar/capture.log` | Problems from the capture hooks and their background pushes that you may need to act on. |
| `~/.protostar/capture-records.jsonl` | One JSON line per background backup (kind, outcome, counts, error message; never content), read by `protostar status`. Rotated at 256 KiB to `capture-records.1.jsonl`. |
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
