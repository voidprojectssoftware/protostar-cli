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
| Sign-in | Signs you in to the registry in your browser, unless you already have a session the registry accepts. With `--token-stdin` (or `--token`), signs in with an access token instead | `protostar auth login` |
| Hooks | Installs capture hooks into every harness it finds, so your skill use and sessions are captured | `protostar install-hooks --yes` |
| Checkouts | Finds the checkouts of your projects already cloned here (see [Repos you have already cloned](#repos-you-have-already-cloned)); each then gets its project's skills, agents and memory. Not shown when it finds none | |
| Skills | Backs up this machine's skills, then installs or updates your skills from the registry | `protostar skills push`, then `protostar skills pull` |
| Agents | Backs up this machine's custom agents, then installs or updates yours from the registry, by the same rules as skills | `protostar agents push`, then `protostar agents pull` |
| Memory | Backs up this machine's agent memory, then brings yours to each project checked out here, never losing a change made here | `protostar memories push`, then `protostar memories pull` |
| Configuration | Applies the settings `--settings-from` names, then names the [named configurations](../reference/commands.md#protostar-configs) and the other machines' setups, with the command that previews one, then backs up this machine's Claude Code setup (not with a read-only access token). Without `--settings-from`, on a terminal, when one other machine's setup is the obvious match, the plan lists it, off, with what it would change here, and answering `s` to the plan's one question brings it too; otherwise it never applies one for you | `protostar configs push` |
| MCP server | Registers `protostar mcp` with Claude Code at user scope, once, so your agents get the registry's tools (search, read and change your skills, agents, memory and more). Leaves an existing `protostar` server alone; without the `claude` command it prints the command to run | `claude mcp add --scope user protostar -- protostar mcp` |
| Sessions | Offers to back up the sessions already on this machine | `protostar sessions push` |

## What setup will change, first

Once you are signed in, and before it writes anything, setup shows its plan: what comes down from the registry and
where it goes, what it writes into each checkout of your projects, the capture hooks, and another machine's settings
when you ask for them. On a terminal it asks once, yes by default:

```console
$ protostar setup --projects ~/repos
✓ Sign-in: done. Signed in to https://localhost:7443 as priya.

✦ Here is what setup will change on this machine.
│ From the registry
│   5 skills         ~/.claude/skills
│   2 agents         ~/.claude/agents
│ Into your checkout of acme-web
│   1 project skill  ~/repos/acme-web/.claude/skills
│   3 memory files   ~/.claude/projects/…/memory
│ Claude Code
│   capture hooks    ~/.claude/settings.json
│ Your Claude Code settings stay as they are. `--settings-from NAME` brings another machine's too.
? Go ahead? [y/n] (y):
```

A no writes nothing. With `--yes` setup does not ask: it prints the same plan, ending with "Going ahead: --yes was
given.", so a log shows what was intended.

With no terminal to ask on (a script, a pipe), or with `--json`, `CI=true`, `--no-input` or an access token in
`PROTOSTAR_TOKEN`, setup does not ask either, and without `--yes` it does not go ahead. It signs you in, prints the
plan, writes nothing else and exits `1`, as [`configs pull`](../reference/commands.md#config-pull) and the
deletes do:

```console
$ protostar setup --token-stdin < token.txt
Sign-in: done. Signed in to https://registry.example as priya with the access token 'laptop' (until 2027-03-14 04:09). old-laptop already backs up here.

Here is what setup will change on this machine.
  From the registry
    5 skills         ~/.claude/skills
  Claude Code
    capture hooks    ~/.claude/settings.json
  Your Claude Code settings stay as they are. `--settings-from NAME` brings another machine's too.
Not going ahead without --yes.

Nothing else was written: there is no terminal to ask on. Run `protostar setup --yes` to go ahead.
```

Run it again with `--yes` (your sign-in is kept, so the token is not needed again), or on a terminal to be asked. A
plan with nothing to write goes ahead without `--yes`, as it does unasked on a terminal. Until cli#352 setup went ahead
with no terminal, so a script that ran `protostar setup` without `--yes` now stops after the sign-in: add `--yes`.

## Bring another machine's settings too

Setup never applies another machine's Claude Code settings on its own. To restore them in the same run, name the
machine:

```console
$ protostar setup --settings-from old-laptop
```

The plan then shows what they would change here, entry by entry, as
[`configs pull --machine old-laptop`](../reference/commands.md#config-pull) does, and a yes writes them with
everything else. With `--yes` they are written without asking; with no terminal and no `--yes` they are shown, and
setup writes nothing after the sign-in. Secret values never leave the machine they were set on, so the plan names them and
`protostar configs secrets` sets them here.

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
✓ Configuration: already done. Settings unchanged since version 4, so nothing was backed up. No configuration and no other machine's setup is in the registry yet.
✓ MCP server: already done. Claude Code already has a server named protostar; left as it is.
✓ Sessions: already done. All 3 transcripts backed up.

? Set up, but 2 skills need a decision. The Skills step above says how to settle each one.
On this machine now: 5 skills, 2 agents and the memory of demo-app from the registry. Nothing was left.
```

Once you have settled them, the next run says the machine is already set up.

```console
$ protostar setup --yes
Opening your browser to sign in. If it doesn't open, use the URL below, then return here.
https://localhost:7443/connect/authorize?...
✓ Sign-in: done. Signed in to https://localhost:7443 as alice.
✓ Hooks: done. Claude Code: wrote capture hooks (~/.claude/settings.json)
✓ Skills: done. Pushed: 1 backed up. Pulled: 2 installed.
  brew: new (v1)
  greet-user: installed v1
  tidy-imports: installed v1
✓ Agents: done. Pulled: 2 installed. 1 left for other projects' checkouts.
  reviewer: installed v3
  security-reviewer: installed v1
? Memory: needs a decision (1). Pulled: 3 written.
  demo-app: 3 written (~/.claude/projects/-home-alice-work-demo-app/memory)
    notes.md: conflicted (here and on laptop). Kept this machine's; laptop's is beside it as notes.from-laptop.md, listed in MEMORY.md. Merge it by hand, then delete the copy.
  Memory with no checkout on this machine: other-app.
    Clone one, then run `protostar sync` in it. If one is cloned already, name the folder it is in with `protostar setup --projects DIR`.
✓ Configuration: done. Backed up this machine's Claude Code setup as version 1. In the registry: the configuration global; the setup of desktop.
  Setup does not apply one, as only you can choose which. To see what one would change here, then apply it:
    protostar configs pull global
✓ MCP server: done. Registered `protostar mcp` with Claude Code (user scope), so agents can search your history and memory.
2 sessions, 817.6 KB not backed up yet. Backing them up now, newest first; Ctrl+C stops cleanly and the next push carries on.
...
✓ Sessions: done. Backed up 2 sessions (817.6 KB).
  The capture hooks back up new activity from here on.

? Set up, but 1 memory file needs a decision. The Memory step above says how to settle it.
On this machine now: 2 skills, 2 agents and the memory of demo-app from the registry. Left: the memory of 1 project with no checkout here; 1 configuration, 1 other machine's setup in the registry, not applied here.
```

## Backing up your existing sessions

A machine you have used for a while can hold gigabytes of session history, so
setup never starts that upload without a yes. It shows how much is waiting, then:

- on a terminal, it asks `Back up now?` (the default is no);
- with `--yes`, it backs up straight away, with a progress bar. Ctrl+C stops it
  cleanly, and `protostar sessions push` carries on later;
- with no terminal (a script, a pipe) and no `--yes`, setup stops after its plan
  when it has anything to write (above). When it has nothing to write and goes
  ahead, it skips the backup and prints the exact `protostar sessions push`
  command to run.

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
✓ Configuration: already done. Settings unchanged since version 4, so nothing was backed up. No configuration and no other machine's setup is in the registry yet.
✓ MCP server: already done. Claude Code already has a server named protostar; left as it is.
✓ Sessions: already done. All 3 transcripts backed up.

✓ This machine is already set up.
  Nothing changed.
  On this machine now: 5 skills, 2 agents and the memory of demo-app from the registry. Nothing was left.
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
| `-y`, `--yes` | Go ahead without asking: the plan is still printed. Needed to go ahead with no terminal to ask on, and with `--json`, `CI=true`, `--no-input` or `PROTOSTAR_TOKEN`; without it setup signs in, prints the plan and writes nothing else. Also backs up this machine's sessions without asking. Never applies another machine's settings on its own: to bring another machine's settings too, add `--settings-from NAME`. |
| `--settings-from <MACHINE>` | Also apply another of your machines' Claude Code settings, shown in the plan first. See [Bring another machine's settings too](#bring-another-machines-settings-too). |
| `--no-browser` | Print the sign-in URL instead of opening a browser (for SSH or headless machines; see [Authenticate](./authenticate.md#containers-and-other-headless-machines)). |
| `--provider <NAME>` | Skip the registry's sign-in chooser and go straight to this provider (for example `github`). |
| `--token-stdin` | Sign in with an access token read from standard input instead of a browser: `protostar setup --token-stdin -y < token.txt`. On a terminal, with nothing piped in, setup asks `Paste your access token (hidden):` and shows nothing of what you type. See [Remote machines](authenticate.md#remote-machines). |
| `--token <TOKEN>` | The same, with the token on the command line, where your shell history keeps it and `ps` shows it to other users. |
| `--trust-certificate <KEY>` | For a registry whose certificate no authority signed, when there is no one to ask: trust it if its key has this fingerprint. See [A certificate no authority signed](../reference/commands.md#certificates). |
| `--projects <DIR>` | Also look for checkouts of your projects in this folder, and two levels below it. Give it more than once for several folders. |
| `--harness-home <DIR>` | Use a non-default harness config root, as [install-hooks](./connect-your-harness.md#pointing-at-a-non-default-harness-location) does. |

Project skills and project agents are pushed and pulled the same way the `skills`
and `agents` push and pull commands handle them, for the project the current
folder belongs to and for each checkout setup finds (below). Other projects' skills
and agents are counted as "left for other projects' checkouts", and come with
setup (or a pull) run in a checkout of their project. A registry that does not
support agents yet skips the Agents step and says so, without failing setup.

## Repos you have already cloned

A new machine often has its repos cloned before protostar is installed. Setup
looks for git checkouts in the folder you run it in and in each `--projects`
folder, and two levels below each: run from your home folder, it finds
`~/repos/acme-web`; run with `--projects ~/src`, it finds `~/src/work/acme-api`.
It never looks deeper and never anywhere else. The registry says which of your
projects each checkout is, by its first commit or its `origin` URL, so a fresh
clone is recognised.

```console
$ cd ~ && protostar setup --token-stdin -y < token.txt
✓ Sign-in: done. Signed in to https://registry.example as alice with the access token 'laptop' (until 2027-03-14 04:09).
✓ Hooks: done. Claude Code: wrote capture hooks (~/.claude/settings.json)
✓ Checkouts: found 2 checkouts of your projects in ~; each gets its project's skills, agents and memory.
  github.com/acme/acme-web (~/repos/acme-web)
  github.com/acme/data-pipeline (~/repos/data-pipeline)
✓ Skills: done. Pulled: 3 installed.
  greet: installed v1
  deploy-web (github.com/acme/acme-web): installed v1
  sql-style (github.com/acme/data-pipeline): installed v1
...
On this machine now: 3 skills and the memory of github.com/acme/acme-web and github.com/acme/data-pipeline from the registry. Left: 1 configuration, 1 other machine's setup in the registry, not applied here.
```

Each checkout found gets its project's skills, agents and memory by the rules
of a pull: a file you changed there is kept, never overwritten, and the step
says how to settle it and in which folder. Nothing is pushed from those
checkouts; `protostar sync` run in one backs up what changes there. Project
skills and agents written into a checkout show up in `git status` as untracked
files. You need not commit them: protostar keeps them in step on the checkout's
default branch.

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
`protostar auth token create --name NAME` on a machine that is signed in prints the token, and
`protostar setup --token-stdin -y < token.txt` there signs in and sets the machine up in one step.
See [Remote machines](authenticate.md#remote-machines). In a container, set
[`PROTOSTAR_TOKEN`](../reference/configuration.md#access-tokens) instead of signing in.

The pages that follow explain each step on its own, for when you want to run one
by itself.
