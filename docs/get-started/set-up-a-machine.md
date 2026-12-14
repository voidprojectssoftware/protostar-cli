---
sidebar_position: 2
title: Set up a machine
---

# Set up a machine in one command

Once the binary is [installed](./installation.md), one command gets a machine
ready to work:

```console
$ protostar setup
```

It runs these steps in order and prints one line for each: **done**,
**already done**, **needs a decision** (skills, agents and memory), **skipped** (with the
reason), or **failed**. On a terminal with colour each line starts with a symbol, and a run
that finishes everything ends with the Void Projects mark, drawn differently every time. Piped
output and `NO_COLOR` have neither.

| Step | What it does | Same as |
|---|---|---|
| Sign-in | Signs you in to the registry in your browser, unless you already have a session the registry accepts | `protostar auth login` |
| Hooks | Installs capture hooks into every harness it finds, so your skill use and sessions are captured | `protostar install-hooks --yes` |
| Skills | Backs up this machine's skills, then installs or updates your skills from the registry | `protostar skills push`, then `protostar skills pull` |
| Agents | Backs up this machine's custom agents, then installs or updates yours from the registry, by the same rules as skills | `protostar agents push`, then `protostar agents pull` |
| Memory | Backs up this machine's agent memory, then brings yours to each project checked out here, never losing a change made here | `protostar memories push`, then `protostar memories pull` |
| Configuration | Not available yet: syncing harness configuration is still to come, so this step always says so | |
| MCP server | Registers `protostar mcp` with Claude Code at user scope, once, so your agents can search your history. Leaves an existing `protostar` server alone; without the `claude` command it prints the command to run | `claude mcp add --scope user protostar -- protostar mcp` |
| Sessions | Offers to back up the sessions already on this machine | `protostar sessions push` |

Hooks go in before skills are pulled, so a skill you use the moment it arrives
is already captured, and it is not pushed straight back as a change.

Within the skills step, this machine's skills are pushed before the registry's
are pulled. A skill you changed here is backed up first, so it reaches your
other machines instead of being held back as a local change. When the registry
refuses a push because that skill also changed on another machine since you
last synced it, nothing is overwritten on either side. The step reports the
skill as changed here and in the registry, keeps your copy, and setup still
finishes.

Running setup again never undoes a rename or delete made on another machine. A
skill deleted in the registry is not pushed back, and a copy of a renamed skill
is renamed here to match when you have not edited it. A copy you edited, or a
deleted skill's copy, is kept and reported, never deleted.

## Skills that need a decision

Some skills only you can settle, and running setup again does not change them:
a skill changed here and in the registry, a copy kept although the skill was
deleted or renamed in the registry, local changes that were not backed up, and
a conflict with a folder that is not the skill. When any are found, the skills
step reads **needs a decision** and names each one with its way out, and the
closing line says how many are left instead of "already set up":

```console
$ protostar setup
✓ Sign-in: already done. Signed in to https://localhost:7443 as alice.
✓ Hooks: already done. Claude Code: capture hooks already up to date (~/.claude/settings.json)
? Skills: needs a decision (2). Nothing else to push or pull.
  brew: kept: changed here and in the registry
    keep yours:   protostar skills push brew --force (replaces v3, which stays in history)
    keep theirs:  protostar skills pull brew --force (overwrites your copy here)
    keep both:    protostar skills push brew --as NEW-NAME (pushes yours as a new skill, then pull brew)
  tidy: kept, removed from the registry: Deleted from the registry (at v1) after this copy last synced. This copy is kept: remove it if you no longer want it, or run `protostar skills push tidy --force` to restore it.
✓ Agents: already done. Nothing to push or pull.
✓ Memory: already done. Nothing to push or pull.
- Configuration: skipped. Not available yet.
✓ MCP server: already done. Claude Code already has a server named protostar; left as it is.
✓ Sessions: already done. All 3 transcripts backed up.

? Set up, but 2 skills need a decision. The Skills step above says how to settle each one.
```

Once you have settled them, the next run says the machine is already set up.

```console
$ protostar setup --yes
Opening your browser to sign in. If it doesn't open, use the URL below, then return here.
https://localhost:7443/connect/authorize?...
✓ Sign-in: done. Signed in to https://localhost:7443 as alice.
✓ Hooks: done. Claude Code: wrote capture hooks (~/.claude/settings.json)
✓ Skills: done. Pushed: 1 backed up. Pulled: 2 installed.
  brew: new version v1
  greet-user: installed v1
  tidy-imports: installed v1
✓ Agents: done. Pulled: 2 installed. 1 left for other projects' checkouts.
  reviewer: installed v3
  security-reviewer: installed v1
? Memory: needs a decision (1). Pulled: 3 written.
  demo-app: 3 written (~/.claude/projects/-home-alice-work-demo-app/memory)
    notes.md: conflicted (here and on laptop). Kept this machine's; laptop's is beside it as notes.from-laptop.md, listed in MEMORY.md. Merge it by hand, then delete the copy.
  Memory with no checkout on this machine: other-app.
    Clone one, then run `protostar sync` in it.
- Configuration: skipped. Not available yet.
✓ MCP server: done. Registered `protostar mcp` with Claude Code (user scope), so agents can search your history and memory.
2 sessions, 817.6 KB not backed up yet. Backing them up now, newest first; Ctrl+C stops cleanly and the next push carries on.
...
✓ Sessions: done. Backed up 2 sessions (817.6 KB).
  The capture hooks back up new activity from here on.

? Set up, but 1 memory file needs a decision. The Memory step above says how to settle it.
```

## Backing up your existing sessions

A machine you have used for a while can hold gigabytes of session history, so
setup never starts that upload without a yes. It shows how much is waiting, then:

- on a terminal, it asks `Back up now?` (the default is no);
- with `--yes`, it backs up straight away, with a progress bar. Ctrl+C stops it
  cleanly, and `protostar sessions push` carries on later;
- with no terminal (a script, a pipe) and no `--yes`, it skips the backup and
  prints the exact `protostar sessions push` command to run.

Whichever you choose, the installed hooks back up new activity from then on.

## Running it again

Every step is safe to repeat. A second run changes nothing and says so:

```console
$ protostar setup
✓ Sign-in: already done. Signed in to https://localhost:7443 as alice.
✓ Hooks: already done. Claude Code: capture hooks already up to date (~/.claude/settings.json)
✓ Skills: already done. Nothing to push or pull.
✓ Agents: already done. Nothing to push or pull.
✓ Memory: already done. Nothing to push or pull.
- Configuration: skipped. Not available yet.
✓ MCP server: already done. Claude Code already has a server named protostar; left as it is.
✓ Sessions: already done. All 3 transcripts backed up.

✓ This machine is already set up.
  Nothing changed.
```

Setup exits `0` when no step failed (a skipped step, or a skill that needs a
decision, is not a failure) and `1` otherwise. It also exits `1` when there is no
[harness to set up](../reference/configuration.md#when-a-harness-counts-as-installed): install Claude Code, then run
it again. Steps that need the registry are skipped when sign-in fails, and the
rest still run, so one run tells you everything that needs attention.

## Options

| Option | Description |
|---|---|
| `--registry <URL>` | The registry to use. Defaults to `$PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. Saved as the default once you are signed in, so hooks use it too. |
| `-y`, `--yes` | Back up this machine's sessions without asking. |
| `--no-browser` | Print the sign-in URL instead of opening a browser (for SSH or headless machines; see [Authenticate](./authenticate.md#headless-machines)). |
| `--provider <NAME>` | Skip the registry's sign-in chooser and go straight to this provider (for example `github`). |
| `--harness-home <DIR>` | Use a non-default harness config root, as [install-hooks](./connect-your-harness.md#pointing-at-a-non-default-harness-location) does. |

Project skills and project agents are pushed and pulled the same way the `skills`
and `agents` push and pull commands handle them: only those of the project the
current folder belongs to, installed into that checkout. Other projects' skills
and agents are counted as "left for other projects' checkouts", and come with
setup (or a pull) run in a checkout of their project. Run setup from your home
folder to sync global skills and personal agents only. A registry that does not
support agents yet skips the Agents step and says so, without failing setup.

## Keep machines level with `protostar sync`

Once a machine is set up, `protostar sync` brings it level with your others: it
pushes, then pulls, your skills, agents and memory, by the same rules as setup,
and ends with one summary of what went up, what came down and what needs your
decision, with the command for each. It does not sign in, install hooks or
register the MCP server; without a session it tells you to run setup. See
[`protostar sync`](../reference/commands.md#protostar-sync).

## Use a cluster

A work laptop or a container rarely needs everything. Put what it needs in a
[cluster](../reference/commands.md#protostar-clusters) once, from any machine:

```console
$ protostar clusters create laptop
$ protostar clusters add laptop skill:brew agent:reviewer project:github.com/example/demo
```

On the new machine, sign in and name the cluster before running setup, so that
nothing else comes down first:

```console
$ protostar auth login
$ protostar sync laptop
$ protostar setup
```

From then on `sync`, `setup` and the capture hooks keep to that cluster. Skills
and agents that were already there are left alone, changes to what is in the
cluster go back to your other machines, and something new you make is backed up
with the command that adds it. `protostar sync --all` goes back to everything.
See [Sync one cluster](../reference/commands.md#sync-one-cluster).

On a remote machine, where the browser sign-in cannot come back, sign in with an access token:
`protostar auth token create --name NAME` on a machine that is signed in prints the `auth login` command to paste there.
See [Remote machines](authenticate.md#remote-machines). In a container, set
[`PROTOSTAR_TOKEN`](../reference/configuration.md#access-tokens) instead of signing in.

The pages that follow explain each step on its own, for when you want to run one
by itself.
