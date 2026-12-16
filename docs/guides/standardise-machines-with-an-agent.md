---
sidebar_position: 6
title: Standardise your machines with an agent
---

# Standardise your machines with an agent

Each machine you work on ends up with its own Claude Code setup: a setting changed
here, a hook added there, an MCP server only the laptop has. Protostar backs up each
machine's setup to the registry, so an agent can read them all side by side, answer
"what should be the same everywhere?", and publish the answer as one named
configuration, such as `global`. Put that configuration in a cluster, and every
machine that syncs the cluster gets it.

The agent reads and writes the registry only. Nothing is applied to a machine until
you run `protostar sync` or `protostar configs pull` on it, and secret values never
reach the agent or the registry.

## Before you start

- Protostar is set up on each machine (`protostar setup`), signed in to the same
  registry.
- The registry lists `config-snapshots`, `configurations`, `config-diff`, `clusters`
  and `cluster-configurations` in its capabilities, and `mcp-endpoint` for the
  agent's tools. A command or tool that needs one the registry lacks says so by name.
- Your agent has the registry's MCP tools. In Claude Code:

  ```console
  $ claude mcp add --scope user protostar -- protostar mcp
  ```

  [Let your agents search your history](./agents-search-history.md) covers this
  step, other clients, and connecting without the CLI (for example from claude.ai).

## 1. Back up every machine's setup

On each machine, back up its setup as that machine's snapshot. `setup` does this
too; run it again after you change something.

```console
$ protostar configs push
✓ Backed up this machine's Claude Code setup as version 3, 17 entries.
  Kept on this machine, sent by name only: mcp/github/env/GITHUB_TOKEN (env), settings/env/EDITOR (env).
```

`protostar configs list` then shows one snapshot per machine. What a snapshot holds,
and what it never holds, is in the
[command reference](../reference/commands.md#protostar-configs).

## 2. Ask the agent

Ask for the standard in your own words, for example:

> Read every machine's Claude Code setup in Protostar. Work out what should be the
> same everywhere, leave out what only makes sense on one machine, and publish it as
> the configuration `global`. Show me what you will publish before you do, then add
> it to the cluster `everywhere`.

The agent works through these tools:

| Step | Tool | What it gets |
|---|---|---|
| See what there is | `list_config` | Every machine's snapshot (machine, operating system, version, when it was pushed) and every named configuration. |
| Read one | `get_config` | A snapshot or a configuration as a document, redacted, entries sorted by key. A held-back value reads as `{"heldBack": true}`. A long one comes in pages. |
| Compare two | `diff_config` | The registry's comparison, entry by entry: `only-left`, `only-right` or `changed`, a line diff for a small text file, and what in a value is tied to its machine (a path outside the home folder, a Windows drive, a script for another system). It is the same answer `protostar configs diff --json` prints. |
| Publish | `create_config` | A new named configuration from the document it composed (or a copy of one machine's snapshot with `from_machine`). It is checked as any push is. |
| Add to a cluster | `add_to_cluster` | The configuration added as an item of kind `configuration`. The cluster is created first with `create_cluster` if you do not have it. |

A cluster carries one configuration. If `everywhere` already carries another, the
agent is refused with `cluster-configuration-taken`, naming the one it carries; it
has to `remove_from_cluster` that one first, which is worth confirming with you.

## 3. Bring it to each machine

On each machine, sync the cluster:

```console
$ protostar sync everywhere
```

`sync` applies the cluster's configuration after skills, agents and memory: it shows
what would change and asks once. An entry only this machine has is kept, and an
entry changed both here and in the configuration is never forced. To apply the
configuration without a cluster, run `protostar configs pull global`. Both are
described in the [command reference](../reference/commands.md#a-clusters-configuration).

Then fill in the secret values this machine lacks:

```console
$ protostar configs secrets
```

## Change it later

Ask the agent again: it reads `global` with `get_config`, then calls `edit_config`
with `base_version` set to the version it read and replacements of the text it saw.
If someone changed `global` in the meantime, the edit is refused as stale, and the
agent reads it again. A machine picks up the new version at its next
`protostar sync`.

## Secrets stay on the machines

- A snapshot never holds an `env` value, an MCP server's `env` or `headers` values, or
  anything that looks like a secret: only the names, as `{"heldBack": true}`.
- Every tool reads redacted. Text the registry recognises as a secret reads as
  `[redacted:<type>]`.
- A write keeps held-back values held back. Giving one a value, or writing text that
  holds `[redacted:`, is refused with nothing stored.
- Each machine keeps its own secret values, and `protostar configs secrets` sets the
  ones it lacks.

## Without MCP

An agent with a shell can do the same through the CLI's `--json` output:
`protostar configs list --json`, `configs show NAME --json` (or `--machine MACHINE`)
and `configs diff --machine A --machine B --json`, described in
[JSON output](../reference/json-output.md#config-list-and-config-show). It publishes
by piping the document it composed, in the format `configs show --json` prints, into
`protostar configs create global --from=-`, and adds it to a cluster with
`protostar clusters add everywhere configuration:global`.
