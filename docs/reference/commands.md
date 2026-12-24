| The cluster's configuration | Applied last, as [`configs pull NAME`](#protostar-configs) applies it: the preview, then one question. See below. |
| `configuration:NAME` | A [named configuration](#protostar-configs), by its name or its id. A cluster carries at most one, and `sync` applies it. |
---
sidebar_position: 1
title: Command reference
---

# Command reference

Every `protostar` command and its options. Run `protostar --help` or
`protostar <command> --help` for the same information at the terminal.

Options go after the command they belong to: `protostar sessions list --json`,
`protostar projects show --dir ../other`. An option written before a subcommand
(`protostar skills --global-only push`) is refused, and the error gives the
command line with the option moved after it. A command with no subcommand keeps
its options where they are: `protostar skills --global-only` and
`protostar projects --dir ../other` work.

An option the command does not have (`protostar skills pull --forse`) is refused
before anything runs, and the error names the closest option it does have
(`--force`). `--version` belongs to `protostar` itself: `protostar skills
--version` is refused and points at `protostar --version`.

## Global

```console
$ protostar                 # print the banner and a hint to --help
$ protostar --help          # list commands, one line each
$ protostar --help --all    # and the environment variables and exit codes
$ protostar --version, -v   # print the version (e.g. 0.1.0)
```

`--help` lists the commands, one line each, and ends with the line that names `protostar --help --all`. That adds the
environment variables protostar reads and its exit codes (`0`, `1`, `2`, `3`, `100`; the full list is in
[JSON output](json-output.md#exit-codes)). Each option in a command's help is one line; what it means at more length is
in sections under the options, such as `GOING AHEAD` in `setup --help`.

### Standard output and standard error {#streams}

Standard output carries what a command was asked for: tables, lists, a file's text, the steps of a run. Error and
warning lines go to standard error, so `protostar skills list > skills.txt` keeps the table and the terminal still shows
`Not signed in`. Until council wave 6 (cli#354) only a refused command line went to standard error, and a token or
registry error came out on standard output with the data. `--json` is unchanged: its output, errors included, is on
standard output and standard error is empty.

### Never ask: `--no-input` {#no-input}

`--no-input`, before or after any command, means nothing is asked: every question takes its safe default and says
which, on one line, such as `Back up now? No: the default, as --no-input was given.` A command that needs a yes to go on
(a delete, `update --version`, `configs pull`, `setup` with something to write) stops instead and says to pass `--yes`.
`CI=true`, `PROTOSTAR_NO_INPUT=1` and an access token in `PROTOSTAR_TOKEN` do the same, so a container started with
`docker -t`, which has a terminal, never waits for an answer that never comes (`Nothing else was written:
PROTOSTAR_TOKEN is set. Run `protostar setup --yes` to go ahead.`). Without any of them a command asks only
when standard output is a terminal and a person can answer: on standard input, or, when standard input is a pipe (as
with `--token-stdin`), on the terminal itself (`/dev/tty`, `CONIN$` on Windows), as ssh and sudo do. A typed value,
such as a secret for `configs secrets`, is only ever read from standard input.

## `protostar setup`

Set up this machine in one step: sign in, install capture hooks, back up this
machine's skills and then pull the registry's, do the same for your personal
custom agents and for your agents' memory (as [`memories push`](#protostar-memories-push)
and [`memories pull`](#protostar-memories-pull) do, and always for the checkout you
run it in, even one just cloned), bring the same to the other checkouts of your projects it finds
(see below), back up this machine's Claude Code setup as [`configs push`](#protostar-configs-push) does,
register the MCP server with Claude Code (see below), and offer to back up existing sessions. Prints one line
per step (done, already done, needs a decision, skipped, or failed), then a last line that says what
is on this machine from the registry and what was left, and why. It is safe to run again. Exits `1` when a step failed or there is
[no harness to set up](./configuration.md#when-a-harness-counts-as-installed), otherwise `0`.

On a machine that keeps to a [cluster](#sync-one-cluster), skills, agents and memory keep to it here too, and a
**Cluster** line says which one.

**The plan first.** Once signed in, and before it writes anything, setup shows what it is about to change on this
machine: the skills, agents and memory files that come down, with counts and the folder each goes to; the project
skills, agents and memory it writes for each checkout it found; the capture hooks and the `settings.json` they go into;
and, with `--settings-from`, the other machine's settings. Every checkout it found is named, also one with nothing new
to bring. On a terminal, without `--yes` or `--json`, it asks once, "Go ahead?", yes by default; a no writes nothing. With `--yes` it does not ask, but still prints the plan,
so a log shows what was intended. With no one to ask (no terminal, `--json`, `CI=true`, `--no-input` or
`PROTOSTAR_TOKEN`) and no `--yes`, setup signs in, prints the plan, writes nothing else, and ends with
`Nothing else was written: there is no terminal to ask on. Run `protostar setup --yes` to go ahead.` (exit `1`), as
`configs pull` and the deletes do. Until cli#352 it went ahead there: a script that ran `setup` without `--yes` now
stops after the sign-in. A run with nothing to write shows no plan, and goes ahead without `--yes`.

**Checkouts already on the machine.** Setup looks for git checkouts in the folder it runs in and in each
`--projects` folder, and two levels below each, never deeper and never anywhere else. It passes over hidden folders
and `node_modules`, and looks in nothing below a checkout it found. It asks the registry which
project each one is in, by its root commit, then its `origin` URL, as a session backup does. Each checkout of one of
your projects gets that project's skills, agents and memory, by the same rules as a pull: nothing changed there is
overwritten, and project skills are only written on the checkout's default branch. A **Checkouts** line lists them.
Nothing is pushed from them; run `protostar sync` in one to back up what changes there. Project skills and agents
written into a checkout are untracked files to git. You need not commit them: protostar keeps them in step.

**Configuration.** Setup names the named configurations and the other machines whose setups are in the registry, then
backs up this machine's Claude Code setup as its snapshot, unless the access token is read-only (the step then reads
*skipped*, never *already done*). As `protostar sync` does, it sends nothing when the setup is unchanged since its last
backup. Setup never applies another machine's settings on its own. `--settings-from NAME` brings them in the same
run: the plan shows what they would change here, as `configs pull --machine NAME` does, and a yes to the plan (or
`--yes`) writes them before the backup, so the backup holds them. With no terminal and no `--yes` they are shown, and
setup writes nothing after the sign-in. Without the flag, on a terminal, when the account has exactly one other machine's setup, or one pushed at
least 30 days after every other, the plan lists it as "Also bring settings from old-laptop: off", with what it would
change here, and its one question takes a third answer, each meaning on the question line itself:
`Go ahead? y yes · s also bring old-laptop's settings · n stop [y/s/n] (y)`. `s` goes ahead and brings them too; `y` goes
ahead without them. There is no second question. With `--yes`, `--json` or nobody to ask, it is not offered.
Otherwise it names the commands: `configs pull NAME` (or `--machine M`), which shows what would change before
it writes anything, and `setup --settings-from M`.

**New from another machine.** What another machine added since this machine last synced is listed in the plan, with
the machine it came from, and comes down with the rest on a yes. On a machine's first sync, setup on a new laptop,
everything is new.

**`--json`.** One object at the end instead of the steps, with a record per step: see
[JSON output](json-output.md#setup). Nothing is asked; `--yes` gives the answers a terminal would. Without `--yes`,
setup signs in and writes nothing else, and the object's `error.code` is `needs_yes`.

The MCP step runs `claude mcp add --scope user protostar -- <path to protostar> mcp`
once, through Claude Code's own command rather than by editing `~/.claude.json`.
When a server named `protostar` is already registered, in any scope, it is left
exactly as it is. When the `claude` command is not on `PATH`, the step is skipped
and prints the command for you to run. With `--harness-home`, `claude` runs with
that folder as `CLAUDE_CONFIG_DIR`.

| Option | Description |
|---|---|
| `--registry <URL>` | Registry base URL. Defaults to `$PROTOSTAR_REGISTRY_URL`, then the saved default, then the built-in dev default. Saved as the default once sign-in succeeds. |
| `-y`, `--yes` | Go ahead without asking, after printing the plan. Without it, setup asks once on a terminal; with no terminal to ask on, or with `--json`, `CI`, `--no-input` or `PROTOSTAR_TOKEN`, it signs in, prints the plan and writes nothing else. It also backs up this machine's sessions and writes the settings its cluster shares; another machine's settings come only with `--settings-from`. |
| `--settings-from <MACHINE>` | Also apply this machine's Claude Code settings from another of your machines, by name or id, as `configs pull --machine NAME` does. Setup shows what would change in its plan first, and writes it on a yes, or with `--yes`. |
| `--no-browser` | Print the sign-in URL instead of opening a browser. |
| `--provider <NAME>` | Skip the registry's sign-in chooser and go straight to this provider. |
| `--token <TOKEN>` | Sign in with an access token instead of a browser, as `auth login --token` does. The value stays in your shell history and is shown to other users by `ps`; prefer `--token-stdin`. |
| `--token-stdin` | Like `--token`, with the token read from standard input: `protostar setup --token-stdin -y < token.txt`. On a terminal, with nothing piped in, it asks `Paste your access token (hidden):` and shows nothing of what is typed; with `--no-input`, `CI` or `PROTOSTAR_TOKEN` it is refused there. |
| `--trust-certificate <KEY>` | Trust the registry's certificate, and remember its key, if the key has this fingerprint: `sha256/` and 44 characters, as the server prints it. For when there is no one to ask, and to accept a key that changed. See [A certificate no authority signed](#certificates). |
| `--machine-name <NAME>` | Name this machine in the registry, as history, sessions, search and every table show it. Defaults to the host name; with an access token in `PROTOSTAR_TOKEN`, the token's name. [`machines rename`](#protostar-machines-rename-new) changes it later. |
| `--projects <DIR>` | Also look for checkouts of your projects in this folder, and two levels below it. Give it more than once for several folders. |
| `--harness-home <DIR>` | Override the harness config root. |
| `--json` | Print one JSON object at the end instead of the steps. See [JSON output](json-output.md#setup). |
| `--verbose` | Show the plan's settings entries by their keys with their values in full, as `configs pull --verbose` does. |

See [Set up a machine](../get-started/set-up-a-machine.md).

## `protostar sync`

Bring this machine level with your others: push, then pull, your skills, custom
agents and memory (personal, and the current folder's project's), by the same
rules as each module's own `push` and `pull` (nothing is overwritten and nothing
is forced). Each module gets one line as in `setup`, with the items that moved, then
one summary says what went up, what came down, and what needs your decision with the
command that settles each one. A run with nothing to do ends with one line instead. A module that fails (the registry dropping mid-run, a refusal)
does not stop the others; the summary names it.

The git checkout you run it in always gets its project's memory, from the root or
any folder inside it, even when you have just cloned it and never opened it in
your harness. Other checkouts are found from the sessions your harness recorded.
Run in a folder that is not in a checkout, such as `~/repos`, it also looks for
checkouts there and two levels below, as [`setup`](#protostar-setup) does, and
gives each its project's skills, agents and memory; a **Checkouts** line lists them.

Last, it backs up this machine's Claude Code setup as its [snapshot](#protostar-configs-push), on a **Configuration**
line. It compares the setup with a fingerprint of its last backup, kept on this machine (the same one the `SessionEnd`
hook uses), and sends nothing, not even a request, when they match. A cluster never limits it: the snapshot is this
machine's own record. A new version counts under "Up" as this machine's setup. With a read-only access token nothing is
backed up.

What a run could not cover is listed under "Left out" with the reason, and the
closing line then does not say the machine is level: a memory folder whose project
is unknown, a memory file over the size limit, or memory, skills and agents of
projects with no checkout found here. None of that changes the exit code. A memory
conflict stays a decision until you merge the copy and delete it.

With a read-only [access token](configuration.md#access-tokens) it only pulls. When there is nothing left to pull that
is a success, and the output says once that nothing was uploaded. A skill or agent you edited here is kept as it is,
listed under "Kept here", and is not a decision, since a read-only token could never push it: a CI job or image with a
read-only token and one local edit still exits `0`. One changed here and in the registry is still a decision.

**New from another machine.** Before its steps, `sync` looks for the skills and agents in the registry that another
machine added since this machine last synced: ones no record of this machine's syncs names, whose newest version
another machine pushed. On a terminal it lists them, each with the machine that added it, and asks once,
"Install these 2 here?", yes by default. A no leaves them in the registry, and the summary names each under "Left out"
with the `skills pull` or `agents pull` command that installs it. The no is remembered on this machine
(`~/.protostar/declined.json`, by registry, with the version declined): the next sync, setup included, asks nothing about
that item, leaves it out again and lists it under "Left out" as "not installed, as you chose before". It is asked about
again when another machine pushes a new version of it. The way back in is the command the summary names:
`protostar skills pull NAME` (or `agents pull NAME`) installs it, and from then on it syncs like any other. With
`--yes`, with no terminal, or with `--json`, what was not declined is installed, and each is named with its machine
(`new, from old-laptop`, and `new` in the JSON); what was declined stays out. On a machine's first sync, everything is
new and nothing is asked.

`sync` does not sign in, install hooks, register the MCP server or back up
sessions: run [`protostar setup`](#protostar-setup) once on a new machine for
those. Without a session, or with
[no harness on this machine](./configuration.md#when-a-harness-counts-as-installed), it says so and syncs nothing.
Exits `1` then, and when anything failed, was refused or needs a decision, otherwise `0`.

```console
$ protostar sync
✓ Skills: done. Pulled: 1 installed, 1 updated.
  brew: updated to v2
  greet: installed v1
✓ Agents: already done. Nothing to push or pull.
✓ Memory: done. Pushed: 1 backed up.
✓ Configuration: done. Backed up this machine's Claude Code setup as version 3: its settings changed since version 2.

Summary (https://registry.example)
  Up: 1 memory file and this machine's setup.
  Down: 2 skills.
✓ This machine is level with the registry.
```

### Sync one cluster {#sync-one-cluster}

`protostar sync NAME` brings only what is in that [cluster](#protostar-clusters): its skills, its agents, and everything
of its projects (skills, agents and memory) in their checkouts. The machine then keeps to the cluster: plain `sync`,
`setup` and the capture hooks all do, and each `sync` says which one it used. `protostar sync --all` goes back to
everything.

```console
$ protostar sync laptop
✓ Skills: done. Pulled: 1 installed.
  brew: installed v1
✓ Agents: already done. Nothing to push or pull.
✓ Memory: already done. Nothing to push or pull.

Summary (https://registry.example), cluster laptop
  Down: 1 skill.
  This machine now keeps to the cluster laptop: this sync and every later sync, setup and hook bring only what is in it. To sync everything again:
    `protostar sync --all`
  Left alone: 2 skills and 1 agent that were here already and not in the cluster.
✓ This machine is level with the cluster laptop.
```

The line saying the machine now keeps to the cluster, and how to go back, is printed by every `sync NAME` that changes
the cluster: from everything, or from another cluster.

| On this machine | What happens |
|---|---|
| A skill or agent in the cluster | Pushed and pulled by the usual rules. |
| A personal skill or agent that was here before and is not in the cluster | Left alone: not pushed, not pulled. Counted once. Naming another cluster, or `--all`, decides this again. |
| A personal skill or agent you make later | Backed up, but not added to the cluster. `sync` prints the `clusters add` command once. |
| A project that is not in the cluster | Nothing of it is pushed or pulled. `sync` in its checkout prints the `clusters add` command. |
| Something taken out of the cluster | Stays on the machine and is no longer synced. `sync` says so once. |
| Session history | Always backed up, whatever the cluster. |

- A cluster that does not exist exits `1` before anything is written or remembered.
- A renamed cluster is followed. If it was deleted, `sync`, `setup` and the hooks sync nothing but sessions until you
  run `protostar sync OTHER` or `protostar sync --all`.
- The choice is per registry and per machine. Commands you name items to, such as `skills push` and `agents pull`, are
  not limited by it.

#### A cluster's configuration

When the cluster carries a [named configuration](#protostar-configs), `sync` applies it after skills, agents and memory,
exactly as `protostar configs pull NAME` would: it shows what would change, then asks once. Plain `sync` with no cluster
never applies a configuration, and the capture hooks never do.

- **Nothing to change:** the step is done, and nothing is asked.
- **`--yes`:** applied without asking, after the preview. This is how a container syncs.
- **No terminal and no `--yes`:** nothing is written. The summary names the change as a decision with the commands that
  settle it, and `sync` exits `1`.
- **A conflict** (changed here and in the configuration since the last apply) is never forced. It is left as it is here,
  and the summary gives `protostar configs pull NAME --force`.
- Secret values stay this machine's. One the configuration names and this machine lacks is listed for
  `protostar configs secrets`. Protostar's own hooks in `settings.json` are never touched.
- A configuration renamed in the registry stays in the cluster and is applied under its new name; this machine's record of
  what it applied follows it, since it is kept by id. One deleted from the registry, or taken out of the cluster, is
  named once as taken out: what it wrote here stays, and nothing more is applied.
- With a read-only access token the configuration is still applied: applying only reads the registry.

`setup` does the same on a machine that keeps to a cluster, just before it backs up this machine's setup (so the backup holds what was applied), and its `--yes` also answers this question. With `sync --json` nothing is previewed or asked: `--yes` applies, and without it nothing is written and the summary's `decisions` say so.

| Argument or option | Description |
|---|---|
| `[NAME]` | The cluster to sync and keep to. |
| `--all` | Forget the cluster and sync everything. |
| `--registry <URL>` | Registry base URL. Defaults to `$PROTOSTAR_REGISTRY_URL`, then the saved default, then the built-in dev default. |
| `--harness-home <DIR>` | Override the harness config root. |
| `-y`, `--yes` | Install what another machine added since the last sync, and apply the cluster's configuration, without asking. Without a terminal the new items are installed and the configuration is not applied. |
| `--json` | Print one JSON object at the end instead of the steps and summary. See [JSON output](json-output.md#sync). |

## `protostar status`

Answer "is this machine syncing?" in one place: the registry in use and where it
came from, whether you are signed in, whether each harness has the capture hooks,
where skills, agents and memory stand with the registry in both directions (how many are here in step with it and
how many of those came down, and when; and when they were last backed up from here, by the hooks in the background or
by a `sync`, `setup` or push you ran), when sessions and this machine's setup were last backed up, the
failures since then with the newest error, the newest note about a backup that
worked but needs telling (such as a skill filed in a different project after
`projects unlink`), sessions whose backup failed and wait
for a retry, and the session bytes not backed up yet. On a machine that keeps to a [cluster](#sync-one-cluster), it says which one.

Then **Here and the registry** compares this machine with the registry for skills, agents, memory and settings: for
each, how many items are in step, ahead here (changed or made here, not in the registry yet), behind here (newer in
the registry, or not here yet) and need a decision (changed on both sides, or removed in the registry while kept
here), and the one command that levels it: `push` when only ahead, `pull` when only behind, `protostar sync` when
both, and the kind's `list` when something needs a decision, since it shows the ways out. Skills and agents are
compared as `skills list` and `agents list` compare them (personal, and this folder's project's), memory for the
projects with a memory folder here, and settings from this machine alone, against its last backup. Sessions are not
compared: status already says what is pending.

Everything else comes from this machine. The registry is asked one quick question first, whether the stored sign-in
is still good (and that the cluster, if any, still exists), which gives up after 3 seconds; only when it is good does
status make the comparison: one pass of list requests, no downloads. `--offline` skips both. With no stored sign-in
the registry is not contacted at all. A registry that does not answer in 3 seconds may be waking up (one whose database
pauses when idle takes 15 to 30 seconds to answer its first request), so it is asked once more and given 30 seconds;
only then does status say it did not answer.

Exits `0` when the machine is syncing and `1` when something needs attention: not
signed in, the sign-in refused, the registry not answering, no harness, hooks
missing on a machine that chose them, the cluster deleted, the newest background backup of a kind failed, or sessions waiting to be
retried. Pending bytes alone are not a problem, since a live session always has
some until its next push. With a read-only access token nothing is meant to back up, so only the sign-in counts.

Capture hooks are a choice: `setup` and `install-hooks` make it. On a machine that never had them (signed in with
`auth login` alone) the Hooks row says how to get them, and their absence is not a problem; the machine backs up when
you run `protostar sync`. Once hooks have been installed, or have backed something up here, their going missing is.

```console
$ protostar status
Registry   https://registry.example (from ~/.protostar/config.json (saved by setup or auth login))
Sign-in    signed in as octocat
Hooks      claude-code: installed in
             ~/.claude/settings.json
Skills     5 skills in step with the registry; 5 came down 2 min ago (2026-11-20 10:41); backed up from here 3 min ago (2026-11-20 10:40)
Sessions   2 failures since the last backup 1 h ago (2026-11-20 09:12); newest 3 min ago (2026-11-20 10:40): session not backed up: the registry could not be reached. ...
Memory     12 memory files in step with the registry; 12 came down 2 min ago (2026-11-20 10:41)
Agents     nothing here yet
Setup      backed up from here 2 min ago (2026-11-20 10:41)
Pending    130 B in 1 transcript (goes with the next hook, or run `protostar sessions push`)
Telemetry  on, to http://localhost:4318 (from telemetry.endpoint in ~/.protostar/config.json)

Here and the registry
  Skills    1 ahead here                            protostar skills push
  Agents    1 behind here                           protostar agents pull
  Memory    1 in step, 1 ahead here, 1 behind here  protostar sync
  Settings  ahead here                              protostar configs push

Needs attention:
  - Session backups are failing: the registry could not be reached. They resume on their own once it can.
```

| Option | Description |
|---|---|
| `--registry <URL>` | Registry base URL. Defaults to `$PROTOSTAR_REGISTRY_URL`, then the saved default, then the built-in dev default. |
| `--harness-home <DIR>` | Override the harness config root. |
| `--offline` | Do not ask the registry anything: whether the sign-in is still good, or how this machine compares with it. |
| `--json` | Print one JSON object instead of the report. |

Each of the Skills, Agents and Memory rows says where that kind stands both ways, because one direction alone reads as
a contradiction: right after a `setup` that pulled everything, "no backup recorded yet" is true (nothing went up from
here) but sounds like nothing synced. What is here and what came down comes from the sync ledgers
(`~/.protostar/skill-ledger.json`, `agent-ledger.json` and `memory/`), which record when a pull wrote each item; what
went up comes from the capture records. A row with neither says "nothing here yet". Sessions and the setup only go up,
so their rows say when they were last backed up from here, or "nothing backed up from here yet". The Setup row also
says when another machine's settings, or a named configuration, were last applied here (by `configs pull`, setup's
offer or a cluster's configuration in `sync`), such as "old-laptop's settings applied here 2 min ago". That comes from
the config ledger (`~/.protostar/config-ledger.json`), for the registry and Claude Code folder status looks at, so no
request is added. A settings path is a
line of its own, shortened from its start on a narrow terminal rather than broken mid-word. Once the registry was
compared, the rows leave out what is in step (the comparison below says it) and keep what went up from here.

With `--json`, standard output holds one object: `ok` (boolean), `registry`,
`registrySource` (`flag`, `environment`, `configFile`, `default`), `signIn`
(`state`: `signedOut`, `signedIn`, `notChecked`, `rejected`, `unreachable`,
`unreadable` when the credentials file could not be read; `login`; `problem` saying why for `unreadable`; with an access token in use also `accessToken`, with `name`, `readOnly`, `expiresAt`, `problem` and `source`, `environment` for `PROTOSTAR_TOKEN` or `stored` for `auth login --token`), `cluster` (only on a machine that keeps to one: `id`, `name`, `since`, and `problem` when it cannot be used), `hooks` (`harness`, `settingsPath`, `installed`, `error`), `hooksChosen` (whether this machine took hooks on, so their absence is `hooksMissing`), `backups` (one
per `kind`: `skills`, `sessions`, `memory`, `agents`, `configuration` (the **Setup** row), with `failing`, `lastSuccessAt` (the last backup from here),
`lastFailureAt`, `failuresSinceSuccess`, `lastReason`, `lastError`, `lastNoteAt`, `lastNote`, and for `skills`, `agents`
and `memory` also `synced` (how many are here in step with the registry), `cameDown` (how many of those a pull wrote here,
unchanged since) and `lastPulledAt` (when the newest of them came down, left out when none did), and for `configuration`
also `appliedFrom` (the name of the machine or configuration last applied here), `appliedFromKind` (`machine` or
`configuration`) and `appliedAt` (when), all left out when nothing was applied here),
`standing` (only when the registry was compared: one per `kind`, `skills`, `agents`, `memory`, `settings`, with
`inStep`, `ahead`, `behind`, `decisions`, `fix` (the command, left out when level) and `problem` (why that kind could
not be compared)), `failedSessions` (`id`, `harness`, `path`, `failedAt`), `pending` (`bytes`,
`transcripts`), `telemetry` (`on`, `source`, `endpoint`, and `reason` when off; see [`protostar telemetry`](#protostar-telemetry); never a problem) and `problems`, the stable reasons for a non-zero exit:
`notSignedIn`, `sessionRejected`, `registryUnreachable`, `noHarness`,
`hooksMissing`, `skillsFailing`, `sessionsFailing`, `memoryFailing`, `agentsFailing`,
`configurationFailing`, `sessionsAwaitingRetry`, `clusterUnusable`, `signInUnreadable`. Names are camelCase and absent values are left out. An
unusable registry URL prints `{"error":{"code":"invalid_registry","message":...}}`
to standard error and exits `1`.

The backup history comes from `~/.protostar/capture-records.jsonl`, which the
hooks append to (see [`capture`](#protostar-capture)). Records for another
registry are ignored, and so are failed skill, agent and memory backups from before the machine took on its cluster. Agent backups also clear when you settle one by hand: an
`agents push` (or the Agents step of `setup`) that leaves nothing failed writes a
successful record, so `status` stops reporting a refusal you already resolved,
for example with `agents push NAME --force`. One that fails writes nothing.

## `protostar install`

Install protostar to a per-user directory and add it to `PATH`.

| Option | Description |
|---|---|
| `--dir <DIR>` | Install to a specific directory instead of the default per-user location. |
| `--no-modify-path` | Do not edit `PATH`; you manage it yourself. |
| `--json` | Print one object instead of text: the binary installed, `PATH`, and the hooks. See [JSON output](json-output.md#install-and-uninstall). |

See [Installation](../get-started/installation.md) and
[Update, move, or uninstall](../guides/manage-your-installation.md).

## `protostar update`

Replace this protostar with the newest release, and say which version it went from
and to. When it is already the newest, it says so and exits `0`.

| Option | Description |
|---|---|
| `--check` | Only say whether there is a newer version. Changes nothing. |
| `--channel <stable\|edge>` | Take the release from this [channel](../guides/choose-a-channel.md), even an older one. Without it, the channel is the one this version came from, and an update never goes back. |
| `--version <VERSION>` | Install exactly this release, such as `0.12.0`, older or newer than this one. It is checked as any update is. Asks first; with `--check`, only says whether it can be installed. |
| `-y`, `--yes` | Install the `--version` release without asking. Needed when input is not a terminal, and with `--json`. |
| `--json` | Print one JSON object instead of the text. See [JSON output](json-output.md#update). |

`--check` says what it found and changes nothing:

```console
$ protostar update --check
protostar 0.14.0 is available (you have 0.13.0). To install it:
  protostar update

To pin 0.14.0 in a container image or on a CI runner (sh, then PowerShell):
  curl -fsSL https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts/install.sh | sh -s -- --version 0.14.0
  & ([scriptblock]::Create((irm https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts/install.ps1))) -Version 0.14.0
More in https://docs.voidprojects.ai/cli/get-started/installation
$ protostar update --check
✓ You have the latest (0.14.0).
...
```

Every `--check` ends with the two lines that install exactly that version, so a Dockerfile
can be written where there is no browser. `update --help` ends with the same lines, with
`VERSION` to fill in, under `PIN A VERSION`.

`--version` goes up or down to one release, and asks first:

```console
$ protostar update --version 0.12.0
Install protostar 0.12.0 in place of 0.13.0, an older version? [y/n] (n): y
✓ Installed protostar 0.12.0 in place of 0.13.0, an older version (/home/me/.local/bin/protostar)
Release notes: https://github.com/voidprojectssoftware/protostar-cli/blob/main/CHANGELOG.md
```

Only a stable release can be named, and the newest edge build: edge keeps no other.
The channel a build is on, in `update` and in [`changelog`](#protostar-changelog), comes
from its version: one with a part after `-`, such as `0.13.1-alpha.0.11`, is edge.

The release comes from this project's GitHub releases. Before it replaces anything,
protostar checks its size and sha256 digest and runs it once. When an update fails or
you stop it with Ctrl+C, the version you had stays and the exit code is `1`.

| Exit code | `update` | `update --check` |
|---|---|---|
| `0` | Updated, or already the newest (with `--version`, that version is already installed). | This is the newest. |
| `100` | | There is a newer version. |
| `3` | This protostar cannot update itself here: a development build, a platform with no release binary, or a folder you cannot write to. | This protostar cannot check: a development build, or a platform with no release binary. |
| `1` | The update failed or was stopped; the old version is in place. | The check failed, such as GitHub not answering. |

To pin a version in an image, use the install script's `--version`, which installs it
in one step; see [Installation](../get-started/installation.md#a-particular-version).
On a machine where protostar is already installed, `protostar update --version X --yes`
does the same.

- It replaces the binary that is running, wherever that is. A symbolic link to it stays.
- A coding agent that is open keeps using the old `protostar mcp` until it restarts.
- A command or hook that is just starting at the moment of the swap can stop with an
  error. Run the command again. The next hook backs up what that one missed.
- It refuses when you cannot write to the folder, for a development build, and on a
  platform with no release binary (such as Linux on ARM), and says what to do instead.

After "Updated from A to B" it prints what is new in the releases it crossed, read
from the new version's own [changelog](#protostar-changelog), at most 12 changes,
then `protostar changelog --since A` for the rest. If the new version cannot be
asked, the update still succeeds and prints only the address of the changelog.

Versions up to 0.5.0 do not have this command: run the
[install script](../get-started/installation.md) once more.

### The notice

When a newer version exists, protostar says so in one line after a command's output:

```console
protostar 0.7.0 is available, this is 0.6.0. Run protostar update
```

It looks at most once a day, while a command that talks to your registry runs, and
does not make the command wait: if the answer is not there when the command ends, that
day has no notice unless an earlier look already found the version. The notice goes to
standard error, and only when both output streams are a terminal. There is none for
hooks, `protostar mcp`, `--json`, with `CI` set, in development builds, or with
[`PROTOSTAR_NO_UPDATE_CHECK`](./configuration.md#environment-variables) set. The
request to GitHub says nothing about you or your registry.

### What's new, after an update {#whats-new}

The first command you run on a newer version than this machine last ran prints what
is new since then, once, before the command's own output:

```console
protostar 0.10.0: what's new since 0.8.1
0.10.0 (2026-12-14)
  Features
    cli: memory delete, keeping the versions or erasing them with --all-versions
    ...
0.9.0 (2026-12-13)
  Features
    memory: a pull tells the registry which files each checkout took, ...
```

It does not matter how the new version arrived: `protostar update`, the install script,
or a copy by hand. After `protostar update`, which already printed the notes, the next
command prints nothing. More than 12 changes are cut, ending with the
`protostar changelog --since` command that prints the rest.

- A first install, the same version, or an older one prints nothing.
- Versions up to 0.10.0 kept no record of the version last seen. On a machine where one
  of them ran (it left `update-check.json` in protostar's folder), the first command on
  the new version prints that version's own release once, headed
  `protostar 0.11.0: what's new` with no "since". An edge build prints the newest release
  it contains and says so, as `protostar changelog` does.
- Between two edge builds with no release between them there is nothing to print.
  An edge build contains the releases before it, not notes of its own.
- The same rules as for the notice above decide when it may appear: only on a terminal,
  never for hooks, `protostar mcp`, `--json` or with `CI` set, and not with
  [`PROTOSTAR_NO_UPDATE_CHECK`](./configuration.md#environment-variables) set. A run where it
  may not appear leaves it for the next one that may, so a hook never uses it up.

The version last seen is kept in `version-seen.json` in protostar's
[folder](./configuration.md).

## `protostar changelog`

Print the release notes built into this protostar: the changelog of the commit it
was built from, so it needs no network.

| Option | Description |
|---|---|
| `--since <VERSION>` | Every release after `VERSION` up to this one, newest first, instead of this version's notes. |
| `--json` | One JSON object; see [JSON output](./json-output.md#changelog). |

Without options it prints this version's notes. An edge build is not a release: it
prints what it has that no release has yet (the changes merged since, from the
pull request titles), then the notes of the newest release it contains. A local
build has no such list, and says its notes are that release's. Each release lists its changes
by kind (Features, Bug Fixes), with the part of protostar they touch first, and the
output ends with the address of the full changelog on GitHub.

```console
$ protostar changelog --since 0.9.0
0.10.0 (2026-12-14)
  Features
    cli: memory delete, keeping the versions or erasing them with --all-versions
    cli: memory is backed up when its transcripts were cleaned up
    cli: project skills and agents sync only from the default branch
    sessions: sessions delete removes a session from the registry for good
The full changelog: https://github.com/voidprojectssoftware/protostar-cli/blob/main/CHANGELOG.md
```

## `protostar telemetry`

Say whether protostar sends [telemetry](configuration.md#telemetry), where to, and why: the endpoint and where it came
from (`OTEL_EXPORTER_OTLP_ENDPOINT`, `telemetry.endpoint` saved in `config.json`, or the
[relay](configuration.md#the-registrys-relay) of the registry you are signed in to), the protocol, the names of the
headers sent with it, and any value that was ignored and why, or why it is off. Exits `0`. It reads this machine only,
except when the relay is what would be used: then it reads the registry's `/v1/meta` (within 3 seconds) to learn
whether it still relays, and keeps the answer for hooks.

```console
$ protostar telemetry
Telemetry  on
Endpoint   https://registry.example/v1/telemetry (from the relay of https://registry.example, the registry you are signed in to)
Protocol   http/protobuf
Headers    Authorization, Protostar-Machine (from your sign-in; values are never shown)

Every protostar command and hook on this machine sends its trace through the registry you are signed in to, which forwards it to its collector. An endpoint of your own wins over it; `protostar telemetry off` stops it.
```

With an endpoint of your own:

```console
$ protostar telemetry
Telemetry  on
Endpoint   http://localhost:4318 (from telemetry.endpoint in ~/.protostar/config.json)
Protocol   http/protobuf
Headers    x-api-key (from telemetry.headers; values are never shown)

Every protostar command and hook on this machine sends its trace there. `protostar telemetry test` checks that the collector accepts it.
```

The variable wins over the setting, as `PROTOSTAR_REGISTRY_URL` wins over the default registry, and the report says so
when both are there, and either wins over the registry's relay. `OTEL_SDK_DISABLED=true` and `protostar telemetry off`
win over everything and are named as the reason telemetry is off. A value that
is not a usable URL is explained without being repeated, since it may be something pasted in the wrong place.

| Option | Description |
|---|---|
| `--json` | One JSON object: `on`, `source` (`environment`, `setting`, `relay` or `none`), `endpoint`, `registry` (with `relay`, the registry it goes through), `protocol`, `headers` (names only), `headersFrom`, `disabled` and `off` (only when true), `saved` (the endpoint in `config.json`, in use or not), `configFile`, and `notes`, each with a stable `code` (`disabled`, `off`, `invalidVariable`, `invalidSetting`, `settingOverridden`, `settingHeadersUnused`, `variableHeadersUnused`, `unsupportedProtocol`, `relayProtocol`, `configUnreadable`) and a `message`. |

An endpoint is always shown without a user name, password or query string, which can hold a key: those parts are
written `…`. Header values are never shown anywhere, in `--json` either.

### `protostar telemetry endpoint <URL> | --clear`

Save the OTLP endpoint every protostar command and hook sends to, as `telemetry.endpoint` in `config.json`. Hooks and
the backups they start run with your harness's environment, not your shell's, so this is how they get an endpoint
without `OTEL_*` variables in the harness.

```console
$ protostar telemetry endpoint http://localhost:4318 --header x-api-key=...
Saved: hooks and commands send telemetry to http://localhost:4318, with header x-api-key (values not shown). (~/.protostar/config.json)
$ protostar telemetry endpoint --clear
Removed the telemetry endpoint and its headers. (~/.protostar/config.json)
```

| Option | Description |
|---|---|
| `--header <NAME=VALUE>` | A header to send with every export, such as a collector's API key. Repeat it for more. The headers given replace any saved before, and none removes them. |
| `--clear` | Remove the saved endpoint and its headers. Already done, and exit `0`, when none is saved. |
| `--json` | The same object as `protostar telemetry --json`, with `changed` added. |

- **Only an absolute `http` or `https` URL is saved.** Anything else is refused with exit code `1`
  (`invalid_endpoint` with `--json`), and nothing is written. A `--header` that is not `NAME=VALUE`, or whose value
  holds a line break, is refused the same way (`invalid_header`).
- **A `config.json` that is not valid JSON is never written over**, which would lose the default registry. The command
  names the file and exits `1` (`config_unusable`).
- **The file is owner-only** (`0600` on Linux and macOS), and the rest of it, such as the default registry, is kept.
- **A header value typed on the command line** is in your shell's history and, while the command runs, visible to
  other users' `ps`. On a shared machine, edit `config.json` instead.
- If `OTEL_EXPORTER_OTLP_ENDPOINT` or `OTEL_SDK_DISABLED` is set in the shell you saved from, the command says that the
  shell sends elsewhere, or nothing, while hooks use what was saved.

### `protostar telemetry off | on`

`off` saves `telemetry.off` in `config.json`, and no protostar command or hook on the machine sends telemetry, whatever
endpoint, variable or registry relay is configured, until `on` removes it. The saved endpoint and its headers are kept.

```console
$ protostar telemetry off
Telemetry is off: no command or hook on this machine sends any, whatever endpoint or relay is configured. (~/.protostar/config.json)
  `protostar telemetry on` turns it back on.
$ protostar telemetry on
Telemetry is no longer turned off. (~/.protostar/config.json)
  It goes to http://localhost:4318 (from telemetry.endpoint in ~/.protostar/config.json).
```

Saying it twice is already done and exits `0`. `--json` prints the same object as `protostar telemetry --json`, with
`changed` added. A `config.json` that is not valid JSON is never written over (`config_unusable`, exit `1`).

### `protostar telemetry test`

Send one span, `Telemetry.Test`, where telemetry goes (the same endpoint, protocol and headers as every command), and
say whether the collector accepted it within 5 seconds. Through the registry's relay it is the relay that must accept
it; it refuses a sign-in it does not take, and drops what it cannot (too large, too many, its queue full).

```console
$ protostar telemetry test
Accepted: the collector at http://localhost:4318 (http/protobuf, from telemetry.endpoint in ~/.protostar/config.json) took a test span in 63 ms.
$ protostar telemetry test
Not accepted: the collector at http://localhost:4319 (http/protobuf, from telemetry.endpoint in ~/.protostar/config.json) refused the test span or could not be reached, after 58 ms.
  Check the address and port (4318 for http/protobuf, 4317 for grpc), OTEL_EXPORTER_OTLP_PROTOCOL, and any headers the collector needs.
```

Exits `0` when it was accepted and `1` when it was refused, nothing answered within 5 seconds, or telemetry is off
(`telemetry_off` with `--json`, and nothing is sent). With `--json`, one object: `accepted`, `outcome` (`accepted`,
`refused` or `timedOut`), `endpoint`, `source`, `protocol`, `elapsedMs` and `deadlineMs`.

A port that nothing listens on is reported as `refused` at once on Linux. Windows retries a connection that
was refused for about 2 seconds before giving up, so there `refused` takes that long, and on a busy machine the retries
can outlast the deadline and be reported as `timedOut`. Either way the span was not accepted and the exit code is `1`.

## `protostar uninstall`

Remove protostar's capture hooks and its own files from the install folder: the
binary, what an update left beside it, and the files a development build's install
copied. Other files in the folder stay, and the folder is removed only when it is
empty afterwards. On Windows the folder leaves your `PATH` only when it is removed.
A binary that is a symbolic link is removed as a link; what it
points at stays.

| Option | Description |
|---|---|
| `-d, --dir <DIR>` | Install folder to remove from. Defaults to the per-user location. |
| `--no-modify-path` | Do not remove the install folder from `PATH`. |
| `--no-hooks` | Keep the capture hooks in detected harnesses. |
| `--harness-home <DIR>` | Override the harness config root when removing hooks. |
| `--json` | Print one object instead of text. See [JSON output](json-output.md#install-and-uninstall). |

## `protostar install-hooks`

Detect supported harnesses and install protostar's capture hooks into the selected
ones, idempotently. With no flags and a terminal attached, it prompts you to pick
harnesses; otherwise it runs non-interactively.

| Option | Description |
|---|---|
| `-H, --harness <ID>` | Target a specific harness by id (repeatable). Implies non-interactive. |
| `--all` | Select all detected harnesses without prompting. |
| `-y, --yes` | Non-interactive: skip the prompt and use all detected harnesses. |
| `--harness-home <DIR>` | Override the harness config root (testing or a non-default location). |
| `--exe-path <PATH>` | Path to the protostar binary the hooks should invoke. Defaults to the running binary. |
| `--dry-run` | Show what would change without writing. |
| `--remove` | Remove protostar's capture hooks instead of installing them. |
| `--json` | Print one object instead of text, with what changed in each harness. Nothing is asked: every harness found is used, as with `--yes`. See [JSON output](json-output.md#install-hooks). |

See [Connect your harness](../get-started/connect-your-harness.md).

## `protostar skills`

List the skills protostar finds on this machine, in personal scope (for example
`~/.claude/skills`) and project scope (walking up from the current directory),
across every supported harness.

| Option | Description |
|---|---|
| `-H, --harness <ID>` | Only discover skills for this harness id. |
| `--harness-home <DIR>` | Override the harness config root (testing or a non-default location). |
| `--project <DIR>` | Where to start looking for project-scoped skills. Defaults to the current directory. |
| `--personal-only`, `--global-only` | Discover only personal skills; skip the project scope. |

### `protostar skills push [NAME...]`

Back up local skills to the registry. With no names, every skill `protostar skills`
lists is pushed; otherwise only the named ones. You must be
[signed in](../get-started/authenticate.md) first.

Each skill is uploaded on its own, so one refused skill does not stop the rest. For
each skill you see one of:

- **new (v1)**: the registry did not have this skill, and stored it as its first version.
- **updated to vN**: the registry had this skill, and stored your edit as version N.
- **unchanged (vN)**: the registry already had exactly this content.
- **refused**: the registry would not store it (for example, it is over the size
  limit or its SKILL.md is missing), with the reason. A skill larger than the registry
  takes in one push (`skillRequestBytes` in `/v1/meta`, about 4 MB on a registry
  behind AWS Lambda) is refused before it is sent.
- **skipped**: another skill with the same name and identical content was already
  pushed in this run, so the registry already has it.
- **conflict**: another skill of the same scope with the same name but different
  content was pushed in this run (two harnesses' personal skills, say). The registry
  holds one skill per name in each scope, so this copy is not backed up; rename one
  of them to back up both.
- **failed**: the upload did not complete (for example, the registry was
  unreachable).
- **changed here and in the registry**: the registry refused the push because the
  skill changed there (pushed from another machine) after this copy was last pushed
  or pulled here. Nothing was overwritten on either side. Choose what to keep; the
  three ways out are printed below the table and listed under
  [Changed here and in the registry](#changed-here-and-in-the-registry).

A project skill (one in a project's `.claude/skills`) is backed up as that
project's skill: protostar works out the project from the folder the skill's
`.claude` is in, the same way it files sessions (see `protostar projects`). So a
personal `deploy` and a project's `deploy`, or two projects' `deploy`, are separate
skills in the registry with separate versions. The scope column shows which
project the registry filed it under.

Every file in the skill's directory is uploaded, except version control and
dependency folders (`.git`, `.hg`, `.svn`, `node_modules`, `__pycache__`, `.venv`),
files with those names, and symbolic links. A skill with a file or folder whose name
starts or ends with whitespace fails before upload, because the registry does not
accept such names; rename it and push again. The registry also refuses a skill whose
`SKILL.md` name contains `/` or `\`. The exit code is `0` when every skill reached the registry, otherwise `1`.

Takes the same options as `protostar skills`, plus:

| Option | Description |
|---|---|
| `--registry <URL>` | Registry to back up to. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `--force` | Upload every selected skill even if it has not changed since its last backup. When the registry has a newer version than the one this copy was based on, replace it (keep yours): the output names the version replaced, which stays in the registry's history. |
| `--as <NEW-NAME>` | Push the one named skill as a new registry skill called `NEW-NAME`, and rename the copy here to match (its `SKILL.md` name, and its folder when the folder has the old name). Refused before anything is pushed or changed when `NEW-NAME` is already taken in the skill's scope (personal, or its project): by another skill here (its folder or its `SKILL.md` name, in any harness), by any folder of that name beside it, or by a registry skill, or one deleted or renamed away from the registry. The refusal names what holds the name and suggests a free one. |
| `--json` | Print one JSON array, a record per skill and what the push did with it, instead of the table. See [JSON output](json-output.md#skills-push-and-agents-push). |

protostar remembers what it last backed up to each registry in
`~/.protostar/skill-ledger.json`, so a skill that has not changed is not uploaded
again. `skills push` still asks the registry for its list of skills, one request
however many skills there are, to confirm that each unchanged skill is still there
under the name and project it was backed up as.

A skill deleted or renamed in the registry since this copy last synced (from any
machine, this one included) is **not** uploaded again, because that would undo the
delete or rename. The registry remembers every name it deleted or renamed away, and
its row says what happened and the ways out:

```console
│ personal │ tidy       │ deleted in the registry: 'tidy' was deleted from the registry (at v1) after this copy last synced, so it was not uploaded again. Remove this copy if you no longer want it, or run `protostar skills push tidy --force` to restore it. │
│ personal │ greet-user │ renamed to hello in the registry: 'greet-user' was renamed to 'hello' in the registry (at v1) after this copy last synced, so it was not uploaded again under the old name. `protostar skills pull` renames this copy to 'hello'. │
```

A copy edited here since it synced is refused the same way, like a
[stale push](#changed-here-and-in-the-registry): nothing is uploaded and your
changes stay here. `--force` restores a deleted skill on purpose (it is pushed as a
new skill of that name), or keeps an edited copy of a renamed skill as a separate
skill under its old name. A name that was deleted can be used again: a new skill
that no machine has synced before (one created after the delete) is backed up as
usual, and its versions are numbered after the deleted skill's, so no old copy is
mistaken for it: a copy of the deleted skill is reported, not pushed over the new
one, and `pull` leaves it alone unless you pass `--force`. A
project skill that `protostar projects link` moved to another project is followed
there, not pushed again. The [capture hook](#protostar-capture) does not list, so an
unchanged skill still costs it no network call; an edited copy of a removed skill
is refused once, and the hook does not send that same content again. Use `--force`
to upload every selected skill regardless.

A project skill's base version is a version of the project its copy last synced
in, so it is only ever sent to that project. When the folder has since moved to
another project (an unlink, then a link back, say), the copy is pushed as one that
has no base there: if that project has a skill of the same name, the push is refused
as [changed here and in the registry](#changed-here-and-in-the-registry), with the
usual ways out. To check, push and the capture hook ask the registry which project
the folder is in, once per folder and only for an edited copy they are about to
upload; when the registry cannot say, that copy is not sent and the next push tries
again. `agents push` does the same for project agents.

A copy this machine has no sync record of (a restored backup, dotfiles, or a lost
`~/.protostar`) is recognised too, by content: when its files are byte-identical to a
version of a skill deleted or renamed in the registry, it is that skill, and it is
reported instead of uploaded as a new one. Only the hashes the registry already
keeps are compared (it lists each removed name's version hashes when it serves
`skill-tombstone-hashes`); nothing is uploaded to ask. Push and the hook check only
such a never-synced copy, which they were about to upload anyway:

```console
│ personal │ greet-user │ renamed to hello in the registry: This copy has no sync record here, but it is identical to v1 of 'greet-user', which was renamed to 'hello' in the registry (at v1). It was not uploaded under the old name. `protostar skills pull` renames this copy to 'hello'. │
```

A copy with other content that only reuses the name is a new skill and is backed up
as usual.

Each push tells the registry which version this copy was last pushed or pulled as.
When that is no longer the registry's latest version, the registry refuses the push
instead of stacking it on top, and the skill shows as **changed here and in the
registry**. A copy protostar has no record of is pushed as "based on no version", so
it can create a skill but never silently replace one. A CLI from before this check
sends nothing to check, so it keeps the old behaviour (the later push wins) until
upgraded.

#### Changed here and in the registry

A skill is in this state when it was edited on this machine and the registry also
moved past the version this machine last had. `skills push` reports it,
`skills list` shows it, and `skills pull` leaves the copy alone. Pick one:

| To keep | Run | What happens |
|---|---|---|
| Yours | `protostar skills push NAME --force` | Your copy becomes the next version. The registry's version it replaces stays in history. |
| Theirs | `protostar skills pull NAME --force` | The registry's version overwrites your copy here. |
| Both | `protostar skills push NAME --as NEW-NAME`, then `protostar skills pull NAME` | Your copy is pushed as the new skill `NEW-NAME` and renamed here; the pull installs the registry's `NAME` beside it. |

Any version replaced this way, or lost before this check existed, can be fetched
again with `protostar skills pull NAME --version N`.

### `protostar skills list [NAME...]`

List the skills in your registry and on this machine, and how each one compares.
Nothing is downloaded or written. Signed out, or when the registry cannot be
reached, it lists the skills on this machine, says why the rest is missing and
exits 1. `--local` reads only this machine, without contacting the registry, and
exits 0. Its **Backed up** column says, from what this machine last synced, which
registry version each copy is, `changed since vN` for one edited here since, or
`not yet` for one never backed up, and a line under the table gives
`protostar skills push` for those (`agents list --local` does the same for agents).
The old name, `protostar skills remote`, still works and is left out of
`--help`. Each registry skill is followed by its id (registry ADR 0009), which
`skills show`, `edit`, `rename` and `delete` take with `--id` instead of the name.
Given names, it lists only those, and its closing line speaks for them alone
(`money-math is on this machine and matches the registry.`), never for the whole
registry. Each skill shows its latest registry version and one of:

- **up to date**: this machine has exactly the registry's latest version.
- **not installed**: the skill is in the registry but not on this machine.
- **update available (have vN)**: this machine has an older version that has not
  been edited here since it was last pushed or pulled.
- **local changes**: this machine's copy differs from the registry and may hold
  work done here (or protostar has no record of it). `pull` will not overwrite it
  without `--force`.
- **changed here and in the registry (this copy is based on vN)**: edited here
  since vN while the registry moved past vN, or a push of exactly this content was
  refused for that reason. `pull` will not overwrite it without `--force`; the ways
  to keep yours, theirs or both are printed below the table (see
  [Changed here and in the registry](#changed-here-and-in-the-registry)).
- **only here (not backed up)**: the skill is on this machine but not in the
  registry. Back it up with `protostar skills push`.
- **gone from the registry**: this machine's copy was synced as a skill that has
  since been deleted or renamed in the registry. `push` does not upload it. For a
  rename, `pull` renames an unedited copy to the new name (its folder and its
  `SKILL.md` name) so the registry's skill pulls into it; an edited copy is kept
  as it is. A deleted skill's copy is kept too. Nothing local is ever deleted: the
  note says how to remove the copy or restore it with `push --force`.
- **a new skill took this name**: this machine's copy was synced from a skill that
  was deleted, and a new, unrelated skill of the same name is in the registry now.
  `push` does not upload the copy and `pull` does not overwrite it without
  `--force`; `push NAME --as NEW-NAME` keeps it as a separate skill.
- **conflict**: the skill cannot be pulled safely, and the reason is shown. Either
  a folder with the skill's name already exists and is not this skill (a skill with
  another name, a folder with no `SKILL.md`, or the same name in different case), or
  your registry holds two skills whose names differ only by case. `pull` skips it,
  even with `--force`. Move or rename the folder, or rename one of the skills.

- **other project**: a project skill of a project other than the one the current
  folder is in. It is never compared or pulled here; the note says which project it
  belongs to and where a pull from a checkout of that project would put it.

Personal skills are compared with each harness's personal skills folder (for Claude
Code, `~/.claude/skills`). Project skills are compared only when the current folder
is in their project, and then with that checkout's own project skills folder
(`<repo top level>/.claude/skills`; in a git worktree, the worktree's own top
level). A Project column appears when any project skill is listed.

Pass skill names to compare only those. With one name and `--version N`, the
comparison is with that skill's version N instead of its latest: **matches vN**,
**can be replaced with vN** (this copy is unedited, so `pull --version N` would
replace it), or one of the protected states above, which `pull --version N` would
leave alone.

| Option | Description |
|---|---|
| `--version <N>` | Compare the one named skill with its version N: what `skills pull NAME --version N` would do. |
| `-H, --harness <ID>` | Only compare with this harness. |
| `--harness-home <DIR>` | Override the harness config root. |
| `--project <DIR>` | The folder whose project skills to compare. Defaults to the current directory. |
| `--personal-only`, `--global-only` | Only personal (global) skills. |
| `--local` | Only this machine's skills, without contacting the registry. Cannot go with `--version`. |
| `--json` | Print one JSON array of [skill records](./json-output.md#skills-list-and-agents-list) instead of a table. |
| `--registry <URL>` | Registry to read. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |

### `protostar skills show [NAME]`

Print a skill's `SKILL.md` from the registry, with secrets replaced by markers such
as `[redacted:github-token]`, and name its other files (a file that is not text is
named and left out). The skill is found as `rename` finds it: this folder's
project's skill of that name, else the personal one. `--local` prints this machine's
copy instead, unredacted, without contacting the registry. Use `pull` to get the
stored bytes.

| Option | Description |
|---|---|
| `--version <N>` | Show version N instead of the current one. |
| `--local` | This machine's copy, without the registry. |
| `--json` | Print one JSON object, the [skill](./json-output.md#skills-show-and-agents-show). |
| `--project <DIR>`, `--personal-only`, `--registry` | As for `skills rename`. |
| `--id <ID>` | The skill's id, as `skills list` prints it, instead of NAME. It finds the skill wherever it is filed, under whatever name it has now. Not with `--local`. |

The header names the skill's id and the machine that sent the version as it was then and its system, as `from vm-dev-01 (ubuntu
24.04)`.

### `protostar skills create NAME`

Write a new skill, a folder holding one `SKILL.md`, where `push` finds it, and back
it up in the same step. Without `--from`, a text editor opens on the smallest valid
`SKILL.md` (its name, and a description to fill in). The editor is `$VISUAL`, then
`$EDITOR`, then the system's default (nano or vi, Notepad, TextEdit), which is only
used on a terminal. Create never overwrites anything, and refuses a name already used
here or in the registry, or deleted or renamed away there, as `push --as` does. A
`SKILL.md` whose `name:` is not NAME, or that has no description, is refused and
your file is kept. On a machine that keeps to a cluster, a new personal skill is backed
up but not added to it; the command to add it is printed.

| Option | Description |
|---|---|
| `--from <FILE>` | Take the `SKILL.md` from FILE, or from standard input with `--from=-` (one word: a separate `-` is not read as its value). No editor opens. |
| `--project <DIR>` | Create a skill of this folder's project, in the checkout's `.claude/skills`. Without it the skill is personal. |
| `--harness-home`, `--registry` | As for `skills push`. |
| `--json` | Print the skill as pushed as one [JSON object](json-output.md#skill-and-agent-changes). Needs `--from`. |

### `protostar skills edit [NAME]`

Edit the registry skill's `SKILL.md` in a text editor (chosen as for `create`) and
push it as the next version. Only `SKILL.md` is edited, and the command says so;
every other file of the version is pushed again unchanged. The edit starts from the
registry's stored bytes, never the redacted text.

- Refused while this machine's copy has changes that were never pushed: push them,
  or drop them with `pull --force`, first.
- Nothing changed: nothing is sent.
- A changed `name:` line is refused and points at `skills rename`.
- The push is based on the version downloaded. If the registry moved on meanwhile it
  refuses, and the edited file is kept and its path printed. `edit` has no `--force`.
- Afterwards this machine's copy follows, by `pull`'s rules.

| Option | Description |
|---|---|
| `--from <FILE>` | Take the new `SKILL.md` from FILE, or from standard input with `--from=-` (one word: a separate `-` is not read as its value). |
| `--project <DIR>`, `--personal-only`, `--registry`, `--harness-home` | As for `skills rename`. |
| `--id <ID>` | The skill's id instead of NAME, as for `skills show`. A project's skill is edited by id only from a checkout of its project, since the push files it by that folder. |
| `--json` | Print the edit as one [JSON object](json-output.md#skill-and-agent-changes). Needs `--from`. |

### `protostar skills pull [NAME...]`

Install or update skills from your registry on this machine. With no names, every
skill in the registry is pulled, which is the quick way to set up a new machine;
otherwise only the named ones (an exact match first, then ignoring case).

A personal skill that is not installed is written to the harness's personal skills
folder (`~/.claude/skills/<name>` for Claude Code). A project skill is pulled only in
a checkout of its project, into that checkout's `.claude/skills/<name>`, and never
into any other repo; other projects' skills are reported as **not here** with the
project they belong to. A skill that is installed is updated in
place: files the new version dropped are deleted, and version control and
dependency folders inside it (such as `.git`) are left alone. A skill with **local
changes** is never overwritten unless you pass `--force`. Back those changes up with
`protostar skills push` instead if you want to keep them. A **conflict** is never
written, even with `--force`: that flag overwrites your edits to the skill, never an
unrelated folder.

A pull with no names also settles copies of skills deleted or renamed in the
registry since they synced. An unedited copy of a renamed skill follows the
rename: its folder and its `SKILL.md` name change to the new name, and the
registry's skill then pulls into it (**followed the rename**). A copy edited here,
a copy whose new name is already taken here, and any copy of a deleted skill are
kept as they are (**kept, removed from the registry**), with the ways out. Local files
are never deleted. A copy with no sync record whose content equals a version of the
renamed skill follows the rename the same way.

For an edited copy of a renamed skill the row gives the exact steps to move your
changes into the new name: `protostar skills pull NEW` installs it beside your copy,
`diff -r` on the two folders shows your changes (the `name:` line differs on
purpose), you copy them across and `protostar skills push NEW`, then delete the old
folder. Until you do, or choose another way out, `protostar setup` ends with "needs a
decision". [`protostar skills dismiss`](#protostar-skills-dismiss-name) is the way
to say "keep it here, stop asking".

Before anything is written, every file is checked against the checksum the registry
sent. A path that would land outside the skill folder, pass through a symbolic
link, go inside a folder protostar never reads (such as `.git` or `node_modules`),
or have a name that starts or ends with whitespace fails the skill. So does a skill
folder that is itself a symbolic link: pull into the folder it points to instead. After a pull, the ledger records the installed
content, so the capture hook does not push it straight back.

The registry does not store file permissions. An updated file keeps its existing
permissions, and a new file that starts with `#!` is made executable for you.

The exit code is `0` unless a skill failed to download or write, or was skipped as a
conflict. Skills kept because of local changes, or because they changed here and in
the registry, do not count as failures.

With one name and `--version N`, version N is installed instead of the latest, to
recover earlier work (including work overwritten before protostar checked for
concurrent edits). Every rule above still applies: a copy with local changes is
kept unless you pass `--force`, and a conflict or another project's skill is never
written. The ledger then records the copy as version N, so a plain `skills pull`
would replace it with the latest again; run `protostar skills push NAME --force` to
make it the latest instead.

| Option | Description |
|---|---|
| `-H, --harness <ID>` | Only install into this harness. |
| `--harness-home <DIR>` | Override the harness config root. |
| `--project <DIR>` | The folder whose project skills to install. Defaults to the current directory. |
| `--personal-only`, `--global-only` | Only pull personal skills. |
| `--registry <URL>` | Registry to pull from. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `--force` | Overwrite skills that have local changes, including ones changed here and in the registry. Never overrides a conflict. |
| `--version <N>` | Install version N of the one named skill instead of its latest. |
| `--json` | Print one [JSON array](json-output.md#skill-and-agent-changes), a record per skill. |

### `protostar skills history <NAME>`

List a skill's versions, newest first, one row each: when each was pushed, from
which machine, and what it did (`created`, `edited`, `renamed from money-math`).
A rename or delete is not a version, so it is said on the version it happened at. You must be
[signed in](../get-started/authenticate.md) first.

```console
$ protostar skills history rounding
rounding
skill · personal · https://localhost:7774
╭─────────┬──────────────────┬───────────────────────────┬─────────────────────────╮
│ Version │ When             │ Machine                   │ Change                  │
├─────────┼──────────────────┼───────────────────────────┼─────────────────────────┤
│ v3      │ 2026-12-14 03:38 │ WIN-DESK windows 11 26100 │ edited                  │
│ v2      │ 2026-12-14 03:38 │ vm-dev-01 ubuntu 24.04    │ renamed from money-math │
│ v1      │ 2026-12-14 03:37 │ vm-dev-01 ubuntu 24.04    │ created                 │
╰─────────┴──────────────────┴───────────────────────────┴─────────────────────────╯
3 versions. `protostar skills show rounding --version 1` reads one. `protostar skills diff rounding 2 3` compares two.
```

A rename keeps every version. A rename that sets the skill's own `name:` line
stores the next version to do it, and that
row reads `renamed from OLD`. A rename that stored nothing is said on the version
current then: `edited, then renamed from OLD`. The machine is named as the
registry has it now, so a [`machines rename`](#protostar-machines-rename-new)
shows here too, with the system it ran (`ubuntu 24.04`, `windows 11 26100`). Every row of one machine shows the same system: the newest
version's that names the release. A machine with no system recorded shows alone. Two machines that share a name are followed
by the start of their id. A machine no longer registered shows as
`unregistered machine 1a2b3c4d`, and `-` means the pushing client did not say. A skill deleted from the registry
still has a history: each version's number with no time, machine or content,
which the delete removed, the last reading `edited, then deleted`, and when it
was deleted under the table. Which skill a name means works as
for `rename`, and `--id <ID>` names the skill by its id instead, as for `skills show`. `--json` prints the registry's answer
as one object.

### `protostar skills diff <NAME> [V1] [V2]`

Compare two versions of a skill: a unified diff of `SKILL.md`, then the other
files that were added, removed or changed. Without versions, the version before
the current one is compared with the current one; with `V1` alone, `V1` with the
current one. Both are read with secrets redacted, as `skills show` reads them.

```console
$ protostar skills diff money-math
--- SKILL.md (v1)
+++ SKILL.md (v2)
@@ -2,5 +2,6 @@
 name: money-math
 description: Rounding rules.
 ---
-Round half to even.
+Round half away from zero.
 Use decimal, never float.
+Show two places.
v1 against v2 of money-math, secrets redacted.
```

The exit code is `0` whether or not the versions differ, and `1` when the skill
or a version is not found. `--json` prints `from`, `to` and `files`, each with
`path`, `change` and, for `SKILL.md`, the diff's lines.

`--id <ID>` names the skill by its id instead of NAME; the versions then come
straight after it: `protostar skills diff --id ID 1 3`.

`--local` compares this machine's copy (found as `skills show --local` finds it)
with the registry's current version, and sends nothing. Neither side is redacted,
since the copy is yours as it is on disk. It ends with what to do next: pull, when
the copy is unedited since it synced, otherwise push or `pull --force`.

```console
$ protostar skills diff money-math --local
--- SKILL.md (v3 in the registry)
+++ SKILL.md (this machine)
@@ -3,3 +3,4 @@
 description: Rounding rules.
 ---
 Round half away from zero.
+Show two places.
v3 in the registry against this machine's copy, ~/.claude/skills/money-math.
`protostar skills push money-math` backs it up. `protostar skills pull money-math --force` takes the registry's.
```

With `--json`, `to` is `"local"` and `localPath` names the copy.

### `protostar skills rename [OLD] [NEW]`

Rename a skill in the registry. Its version history comes with it, and this
machine's copies follow: the local folder is renamed, its `SKILL.md` gets the new
name, and that change is stored as a new version by the registry itself. You must be
[signed in](../get-started/authenticate.md) first.

```console
$ protostar skills rename notes journal
Renamed the personal skill notes to journal in https://localhost:7579. Its version
history came with it.
Its SKILL.md now names it journal: pushed as v2.
Local copy renamed here: ~/.claude/skills/notes -> ~/.claude/skills/journal
The registry remembers the old name, so other machines do not push it back. Their
next `protostar skills pull` (or setup) renames an unedited copy to match; a copy
edited there is kept and reported.
```

`<OLD>` must be the registry skill's exact current name. The current folder's project
skill of that name or the personal skill of that name is meant, whichever exists.
When both exist, the registry refuses and names both with
their ids, so pick one with `--id` or `--personal-only`. A name the registry does not have is an error
(exit `1`). With `--id`, give only the new name: `protostar skills rename --id <ID>
<NEW>`. The skill keeps its id through the rename, and the rename is asked of the
registry by that id.

| Option | Description |
|---|---|
| `--project <DIR>` | The folder whose project skill is meant. Defaults to the current directory; with no project skill of that name there, the personal skill is meant. When both exist, the registry refuses and names them (pick one with --id or --personal-only). |
| `--personal-only`, `--global-only` | Only the personal skill of that name, even when this folder's project has one. |
| `--registry <URL>` | Registry to change. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `--id <ID>` | The skill's id instead of `<OLD>`, as for `skills show`. A project's skill is renamed by id only from a checkout of its project, since its `SKILL.md` is pushed again under the new name. |
| `--json` | Print the rename as one [JSON object](json-output.md#skill-and-agent-changes). |

### `protostar skills delete [NAME]`

Delete a skill and every one of its versions from the registry. It cannot be
undone. The command lists this machine's copies. On a terminal it asks whether they
go too; `--local` removes them and `--keep-local` keeps them, without asking. A copy
that stays shows in `protostar skills list` as **gone from the registry**. The registry
remembers the delete, so neither `protostar skills push` nor `protostar setup`, on
this machine or another, uploads a copy of it again. Remove a copy you no longer
want; `protostar skills push NAME --force` restores the skill on purpose, as a new
skill.

The command says what it is about to delete and asks first. With no terminal to
ask on (a script, a pipe) it refuses unless you pass `--yes`:

```console
$ protostar skills delete journal < /dev/null
This deletes the personal skill journal from https://localhost:7579.
  From the registry
    all 2 versions  for every machine. It cannot be undone.
  On this machine
    ~/.claude/skills/journal
  This machine's copies are kept: only the registry's copy goes.
Not deleted: confirmation is needed and there is no terminal to ask on. Pass
--yes to delete without asking.
```

After the delete, on a terminal, it asks whether to remove this machine's copies
too (default no); a copy with changes that were never pushed is not offered, and
`--local` keeps it too, saying so. With `--yes` it neither shows what it is about
to delete nor asks: it prints one line, `Deleted the personal skill journal and its
versions from ...`, and keeps the copies unless `--local` is given.

Which skill a name means works as for `rename`. The exit code is `0` when the
skill was deleted or you answered no, and `1` when it was not found, the
registry refused, or confirmation was needed and not possible.

With a read-only [access token](configuration.md#access-tokens), `delete`, `rename`
and `edit` refuse at once, before they look the skill up or ask anything: "The
access token in use is read-only, so it cannot change anything in the registry."
The same goes for `agents delete`, `rename` and `edit`.

| Option | Description |
|---|---|
| `--project <DIR>` | The folder whose project skill is meant. Defaults to the current directory; with no project skill of that name there, the personal skill is meant. When both exist, the registry refuses and names them (pick one with --id or --personal-only). |
| `--personal-only`, `--global-only` | Only the personal skill of that name, even when this folder's project has one. |
| `--registry <URL>` | Registry to change. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `-y`, `--yes` | Delete without asking. Needed when input is not a terminal. |
| `--json` | Print the delete as [JSON](json-output.md#deletes). Needs `--yes`. |
| `--local` | Also remove this machine's copies, without asking. A copy with changes never pushed is kept. |
| `--keep-local` | Keep this machine's copies, without asking. |
| `--id <ID>` | The skill's id instead of NAME, as for `skills show`. Found wherever it is filed. |
| `--harness-home <DIR>` | Only the personal skill's copies under this harness config root are shown and, with `--local`, removed. Without it, every copy this machine recorded syncing, wherever it is. A project skill's copies are in its checkouts, so this does not change them. |

### `protostar skills dismiss <NAME>`

Keep this machine's copy of a skill deleted or renamed in the registry exactly as it
is, unsynced, and stop being asked about it. No file and nothing in the registry
changes: the ledger remembers the copy's content as dismissed, so `skills push` and
the capture hook skip it, `skills pull` never renames it, and `protostar setup` no
longer counts it as a decision. If you edit the copy again, the question comes back.

```console
$ protostar skills dismiss greet-user
Dismissed greet-user at ~/.claude/skills/greet-user: Renamed to 'hello' in the registry (at v1). Dismissed: kept here as it is, unsynced, and never uploaded or renamed. Delete the folder when you no longer want it, or run `protostar skills push greet-user --force` to back it up as a separate skill named 'greet-user'.
```

Only a copy that `protostar skills list` lists as **gone from the registry** can be
dismissed; any other name exits `1` with "Nothing to dismiss". `push NAME --force`
still backs a dismissed copy up as a separate skill.

| Option | Description |
|---|---|
| `-H, --harness <ID>` | Only this harness's copies. |
| `--harness-home <DIR>` | Override the harness config root (testing or a non-default location). |
| `--project <DIR>` | The folder whose project skills count too. Defaults to the current directory. |
| `--personal-only`, `--global-only` | Only personal skills. |
| `--registry <URL>` | Registry to use. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `--json` | Print one [JSON array](json-output.md#skill-and-agent-changes), a record per copy dismissed. |

## `protostar agents`

Back up your Claude Code custom agents: the Markdown files in `~/.claude/agents/`
(personal) and in a project's `.claude/agents/`, subfolders included. An agent is
named by the `name` in its front matter, not by its file name, and is versioned in
the registry like a skill: personal agents belong to you, project agents to the
folder's project (the same one its sessions and skills go to).

### `protostar agents push [NAME...]`

Backs up every agent found (or the named ones) and uploads only what changed since
its last backup. Run it inside a project to include that project's agents.

| Option | Meaning |
|---|---|
| `--project <DIR>` | Where to look for project agents. Defaults to the current directory. |
| `--personal-only` | Skip the project's agents. |
| `--force` | Upload even if unchanged, replace the registry's version when it changed elsewhere since this copy was synced (keep mine; the replaced version stays in history), and restore an agent deleted or renamed in the registry. |
| `--as <NEW-NAME>` | Push the one named agent as a new registry agent called `NEW-NAME` (keep both), and move the file here to `NEW-NAME.md` in the same folder, with its `name` line set to match. The registry keeps that new path, so the original agent can be pulled back to the path it had, on this machine and on any other. Refused before anything is pushed or changed when `NEW-NAME` is already taken in the agent's scope (personal, or its project): by another agent here (in any harness), by a file of that name beside it, or by a registry agent, or one deleted or renamed away from the registry. The refusal names what holds the name and suggests a free one. |
| `--json` | Print one JSON array, a record per agent file and what the push did with it, instead of the table. See [JSON output](json-output.md#skills-push-and-agents-push). |
| `-H, --harness`, `--harness-home`, `--registry` | As for `skills push`. |

A file whose front matter has no `name` (or no `description`) is refused without
being sent: Claude Code does not load it either. When an agent changed here and in
the registry since this copy was synced, nothing is overwritten and the push says
which version the registry has, with the ways out: `protostar agents push NAME --force`
keeps your copy, `protostar agents pull NAME --force` takes the registry's, and
`protostar agents push NAME --as NEW-NAME` followed by `protostar agents pull NAME`
keeps both. A copy of an
agent deleted or renamed in the registry is reported, not uploaded. So is a copy with no
sync record here (restored dotfiles, a lost `~/.protostar`) whose content equals a version
of such an agent, when the registry keeps those versions' hashes (`agent-tombstone-hashes`):
it is recorded as that version and reported as kept, never uploaded under the old name. Exit code 1 when anything was not backed up.

**Renaming an agent by editing its `name:` line** (Claude Code's own way) is
noticed: a file whose `name:` no longer says the agent it last synced as, at the
same path, is not uploaded as a new agent, which would leave both names in the
registry at one path that no machine can hold. The push says so and names
`protostar agents rename OLD NEW`, which renames the agent in the registry and
records this file under the new name, keeping its history (see
[`agents rename`](#protostar-agents-rename-old-new)). To keep both agents instead,
put the old name back and use `--as NEW`. When the registry already renamed the
agent to the same new name, the copy is simply recorded under it; when the old
agent was deleted, there is nothing to rename, and `--force` backs the file up as
a new agent. Two files of one scope with the same name: the first is backed up,
the other refused (or skipped when identical). Each of these refusals is
remembered, so the capture hook does not try the same file again at the end of
every session; it tries again once the file changes, and a duplicate once it is
the only file with its name.

You rarely need to run it: at the end of each session the capture hook backs up the
agents that changed (see [`capture`](#protostar-capture)).

### `protostar agents list [NAME...]`

Bare `protostar agents` runs this, with any options given, and exits like it.

Lists the agents in the registry and on this machine, and how each compares: its scope
(personal, or the project it belongs to), the registry's latest version, what this
machine has (`not installed`, `up to date`, `update available`, `local changes`,
`changed here and in the registry`, `gone from the registry`, `conflict`, or `only
here`), and the file it lives in, relative to the agents folder. Another project's
agents are listed as theirs; they are only pulled from a checkout of that project.
Signed out, or when the registry cannot be reached, it lists the agents on this
machine, says why the rest is missing and exits 1. `--local` reads only this
machine and exits 0. The old name, `protostar agents remote`, still works and is
left out of `--help`. Each registry agent is followed by its id (registry ADR 0009),
which `agents show`, `edit`, `rename` and `delete` take with `--id` instead of the name.

| Option | Meaning |
|---|---|
| `--version <N>` | Compare the one named agent with its version N: what `agents pull NAME --version N` would do. |
| `--project <DIR>` | The folder whose project agents to compare. Defaults to the current directory. |
| `--personal-only` | Only personal agents. |
| `--local` | Only this machine's agents, without contacting the registry. |
| `--json` | Print one JSON array of [agent records](./json-output.md#skills-list-and-agents-list) instead of a table. |
| `-H, --harness`, `--harness-home`, `--registry` | As for `skills list`. |

### `protostar agents show [NAME]`

Print an agent's file from the registry with secrets redacted, with its id in the
header and, as for `skills show`, the machine and system the version came from. The agent is found as `agents rename` finds it, or by `--id <ID>` (needs
`agent-ids`), wherever it is filed. `--local` prints this machine's file instead, without
contacting the registry. `--version N` shows an earlier version, and `--json` prints
one [JSON object](./json-output.md#skills-show-and-agents-show).

### `protostar agents create NAME`

Write a new agent as `NAME.md` in the personal agents folder (or, with
`--project <DIR>`, that checkout's `.claude/agents`) and back it up in one step. It
works as [`skills create`](#protostar-skills-create-name) does: an editor or
`--from`, never over an existing file, never a name in use or removed, and the
`name:` and `description:` lines must be there. `--json` prints the agent as pushed, as
[`skills create`](json-output.md#skill-and-agent-changes) does, and needs `--from`.

### `protostar agents edit [NAME]`

Edit the registry's agent in a text editor and push it, with the rules of
[`skills edit`](#protostar-skills-edit-name): refused over unpushed local changes,
nothing sent when nothing changed, a changed `name:` line refused (use
`agents rename`), a refused push keeps your file and prints its path, and this
machine's copy follows afterwards. `--id <ID>` names the agent instead of NAME; a
project's agent is edited by id only from a checkout of its project. `--from FILE` (or `--from=-` for standard input) takes the file without an
editor. `--json` prints the edit as [`skills edit`](json-output.md#skill-and-agent-changes) does, and needs `--from`.

### `protostar agents pull [NAME...]`

Installs the registry's agents that are missing here and updates copies that are
unedited since they last synced. **A copy edited here is never overwritten** without
`--force`, and a file that is not the agent is never overwritten at all. A missing
agent is written at the path it was pushed from (subfolders included), inside
`~/.claude/agents/` or, for this folder's project, `<repo>/.claude/agents/`; a
path that would leave that folder is refused. Run it again and nothing changes.

| Option | Meaning |
|---|---|
| `--force` | Overwrite copies with local changes, including ones changed here and in the registry (keep theirs). Never overwrites a conflict. |
| `--version <N>` | Install version N of the one named agent instead of its current version. Local changes are still kept unless `--force`. |
| `--json` | Print one [JSON array](json-output.md#skill-and-agent-changes), a record per agent. |
| `--project <DIR>` | The folder whose project agents to install. Defaults to the current directory. |
| `--personal-only` | Only personal agents. |
| `-H, --harness`, `--harness-home`, `--registry` | As for `skills pull`. |

When an agent was renamed in the registry, a pull renames an unedited copy here to
follow: it sets the `name` line in the file, which stays where it is (the registry
keeps the path the agent was pushed from, so every machine has it in the same
place). The same applies when a fresh machine pulls a renamed agent, whose stored
file still says its old name. An edited copy of a renamed agent, and any copy of a
deleted agent, is kept and reported; local files are never deleted.
A copy with no sync record whose content equals a version of the renamed agent follows
the rename the same way. Until you settle a kept copy, `protostar setup` ends with "needs
a decision"; [`protostar agents dismiss`](#protostar-agents-dismiss-name) is the way to
say "keep it here, stop asking".

Project agents follow the folder's project exactly as project skills do,
including after `protostar projects link`. That includes agents pulled while the folder
was linked and left behind by an unlink (see [`projects unlink`](#protostar-projects-unlink)). Like project skills, they are written
into the checkout, where git sees them; whether to commit them is yours to decide.
Exit code 1 when an agent failed or conflicted.

### `protostar agents history <NAME>`

List an agent's versions, newest first, as [`skills history`](#protostar-skills-history-name)
does for a skill. Which agent a name means works as
for `rename`; `--id <ID>` names it by its id instead.

### `protostar agents diff <NAME> [V1] [V2]`

Compare two versions of an agent's file, as [`skills diff`](#protostar-skills-diff-name-v1-v2)
does for `SKILL.md`. When the file was pushed from another path in the newer
version, the diff says where it moved from. `--id <ID>` and `--local` work as for
`skills diff`.

### `protostar agents rename [OLD] [NEW]`

Rename an agent in the registry. Its version history comes with it. This
machine's copies get the new name in their `name:` line, and a file named after
the old name (`reviewer.md`) is moved to the new one (`code-reviewer.md`) beside
it. The file stays where it is, and the command says why, when something is
already at the new path or git tracks the file (rename it with `git mv`, so its
history follows). A file you named otherwise keeps its name. The registry also sets the stored file's `name:` line, as a new version
that keeps its path, and an unedited copy here is recorded at that version. A pull on another machine follows the rename in place, in
its own file. You must be [signed in](../get-started/authenticate.md) first.

```console
$ protostar agents rename reviewer code-reviewer
Renamed the personal agent reviewer to code-reviewer in https://localhost:7727.
Its version history came with it.
Local copy renamed and moved: ~/.claude/agents/review/reviewer.md is now
~/.claude/agents/review/code-reviewer.md
The registry remembers the old name, so other machines do not push it back.
Their next `protostar agents pull` (or setup) renames an unedited copy to match;
a copy edited there is kept and reported.
```

**A copy here with changes that were never pushed stops the rename** before the
registry is asked, and nothing changes. Push the changes first
(`protostar agents push OLD`), or drop them (`protostar agents pull OLD --force`),
then rename again.

**A copy whose `name:` line already says `<NEW>`** (renamed by editing the file,
which `agents push` refuses and points here for) does not stop the rename. Its
content is left as it is (the file moves as above) and recorded under the new
name at the version it synced.
Any other changes in it stay local changes, so the next `agents push` (or the
capture hook) backs them up on that same version, refused as usual if the agent
has moved on in the registry since.

`<OLD>` must be the registry agent's exact current name. Without options, the
personal agent of that name or the current folder's project agent of that name
is meant, whichever exists; when both do, the command refuses and names them, so
pick one with `--personal-only` or `--project <DIR>`. A name the registry does
not have, a taken new name, and unpushed changes are errors (exit `1`). With
`--id`, give only the new name: `protostar agents rename --id <ID> <NEW>`; the
agent keeps its id.

| Option | Description |
|---|---|
| `--project <DIR>` | Only the agent of this folder's project. |
| `--personal-only` | Only the personal agent of that name, even when this folder's project has one. |
| `--registry <URL>` | Registry to change. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `--id <ID>` | The agent's id, as `agents list` prints it, instead of `<OLD>`. Found wherever it is filed. Needs `agent-ids`. |
| `--json` | Print the rename as one [JSON object](json-output.md#skill-and-agent-changes). |

### `protostar agents delete [NAME]`

Delete an agent and every one of its versions from the registry. It cannot be
undone. It removes no file on any other machine. The command lists this machine's
copies; on a terminal it asks whether they go too, and `--local` removes them or
`--keep-local` keeps them without asking. A copy that stays shows in
`protostar agents list` as **gone from the registry**. The registry remembers the delete, so neither
`protostar agents push`, the capture hook, nor `protostar setup`, on this machine
or another, uploads a copy of it again, edited or not. Remove a copy you no
longer want; `protostar agents push NAME --force` restores the agent on purpose,
as a new agent.

The command says what it is about to delete and asks first. With no terminal to
ask on (a script, a pipe) it refuses unless you pass `--yes`:

```console
$ protostar agents delete migrator < /dev/null
This deletes the personal agent migrator from https://localhost:7727.
  From the registry
    all 2 versions  for every machine. It cannot be undone.
  On this machine
    ~/.claude/agents/migrator.md
  This machine's files are kept: only the registry's copy goes.
Not deleted: confirmation is needed and there is no terminal to ask on. Pass
--yes to delete without asking.
```

After the delete, on a terminal, it asks whether to remove this machine's files
too (default no); a file with changes that were never pushed is not offered, and
`--local` keeps it too, saying so. With `--yes` it neither shows what it is about
to delete nor asks: it prints one line, and keeps the files unless `--local` is given.

Which agent a name means works as for `rename`. The exit code is `0` when the
agent was deleted or you answered no, and `1` when it was not found or
ambiguous, the registry refused, or confirmation was needed and not possible.

| Option | Description |
|---|---|
| `--project <DIR>` | Only the agent of this folder's project. |
| `--personal-only` | Only the personal agent of that name, even when this folder's project has one. |
| `--registry <URL>` | Registry to change. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `-y`, `--yes` | Delete without asking. Needed when input is not a terminal. |
| `--json` | Print the delete as [JSON](json-output.md#deletes). Needs `--yes`. |
| `--local` | Also remove this machine's files, without asking. A file with changes never pushed is kept. |
| `--keep-local` | Keep this machine's files, without asking. |
| `--id <ID>` | The agent's id instead of NAME, as for `agents rename`. |
| `--harness-home <DIR>` | Only the personal agent's files under this harness config root, as for `skills delete`. |

### `protostar agents dismiss <NAME>`

Keep this machine's copy of an agent deleted or renamed in the registry exactly as it
is, unsynced, and stop being asked about it. No file and nothing in the registry
changes: the ledger remembers the copy's content as dismissed, so `agents push` and
the capture hook skip it, `agents pull` never renames it, and `protostar setup` no
longer counts it as a decision. If you edit the copy again, the question comes back.

```console
$ protostar agents dismiss oldie
Dismissed oldie at ~/.claude/agents/oldie.md: Deleted in the registry (at v1). Dismissed: kept here as it is, unsynced, and never uploaded. Delete the file when you no longer want it, or run `protostar agents push oldie --force` to back it up as a separate agent named 'oldie'.
```

Only a copy that `protostar agents list` lists as **gone from the registry** can be
dismissed; any other name exits `1` with "Nothing to dismiss". `push NAME --force`
still backs a dismissed copy up as a separate agent.

| Option | Description |
|---|---|
| `-H, --harness <ID>` | Only this harness's copies. |
| `--harness-home <DIR>` | Override the harness config root (testing or a non-default location). |
| `--project <DIR>` | The folder whose project agents count too. Defaults to the current directory. |
| `--personal-only` | Only personal agents. |
| `--registry <URL>` | Registry to use. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `--json` | Print one [JSON array](json-output.md#skill-and-agent-changes), a record per copy dismissed. |

## `protostar configs`

Back up this machine's Claude Code setup to the registry as this machine's **snapshot**: its settings, its hooks, its MCP
servers and its instruction files, entry by entry. Each machine has its own snapshot, and every change to it is a new
version. Secret values never leave the machine: only their names do, and `configs secrets` fills in what a machine lacks. The
commands that use the registry take `--registry <URL>`. With a read-only
access token, only `list`, `show`, `diff` and `pull` work, and `secrets`, which asks no registry.

A **named configuration**, such as `global`, belongs to no machine. It starts as a copy of a machine's snapshot or as a
document a person or an agent wrote, is versioned like a snapshot, and is applied to any machine with `configs pull NAME`.
A bare name is always a configuration and a machine is always `--machine`, so a configuration may share a machine's
name.

What a snapshot holds, from Claude Code's files:

| Entry | From | Rule |
|---|---|---|
| `settings/KEY` | `~/.claude/settings.json` | One entry per top-level key. `hooks` and `env` are split, below. |
| `settings/env/NAME` | the `env` block of the settings | The name only. The value is never read into the snapshot, whatever it is. |
| `hooks/EVENT/MATCHER` | the `hooks` block of the settings | One entry per event and matcher (empty for a hook with no matcher). Protostar's own capture hooks are left out: `setup` manages them on each machine. |
| `mcp/NAME` | the `mcpServers` object of `~/.claude.json` | Every `env` and `headers` value is held back, by name. The server that runs `protostar mcp` is left out. Nothing else in that file is read, and it is never written. |
| `mcp/PROJECT/NAME` | `projects.FOLDER.mcpServers` in `~/.claude.json`: servers added with `--scope local`, for one folder | Keyed by the folder's registry project id (the one `protostar projects` shows), never by its path, so the same checkout on another machine gets the same key. The folder path is not sent. A folder the registry has no project for yet, or that is gone from disk, is skipped and listed; backing up a session from it gives it a project. When two folders of one project (worktrees) set a server differently, the main worktree's is kept and a note says so. Held back as for `mcp/NAME`. |
| `file/PATH` | under `~/.claude/` | `CLAUDE.md`, `keybindings.json`, `commands/**/*.md`, `output-styles/**/*.md`, and any file under `~/.claude/` that a hook or the status line names. A command naming a file outside `~/.claude/` is kept as a command; that file is not taken. A file over 1 MiB is left out, with a note. |
| `marketplace/NAME` | `~/.claude/plugins/known_marketplaces.json` | The marketplace's `source` only, such as `{"source": "github", "repo": "owner/repo"}`. Where it was cloned to and when are this machine's and are not sent. A `headers` value of a URL source is held back. |
| `plugin/NAME@MARKETPLACE` | `~/.claude/plugins/installed_plugins.json` | User-scope installs only, with their `version`, for information. The install path and the plugin cache are not sent. Project-scope installs belong to their repo. Which plugins are on is `settings/enabledPlugins`. |

Never taken: `settings.local.json`, `.credentials.json`, `skills/` and `agents/` (they have their own commands),
`projects/`, the rest of `plugins/` (its caches and clones), history, sessions and caches. Of `~/.claude.json`, only `mcpServers` and each
`projects.FOLDER.mcpServers` are read. A project's own `.mcp.json` stays in its repo, where git already has it.
`~/.claude/mcp.json` is not read either: Claude Code does not read that file (it reads `~/.claude.json`, a project's
`.mcp.json` and the managed `managed-mcp.json`), so a server there is not one Claude Code runs.

Before anything is sent:

- **Held back always:** every `env` value, and every MCP server's `env` and `headers` value. The entry keeps its name,
  with `{"heldBack": true}` where the value was.
- **Held back when it looks like a secret:** any other string, MCP `args` included, that matches the same patterns the
  registry redacts (a GitHub token, a `password=` assignment, a private key). It becomes
  `{"heldBack": true, "secretType": "github-token"}` in place.
- **A file that holds a secret is held back whole:** its name is sent, its bytes are not. Move the secret into an
  environment variable the script reads, and the script is backed up on the next push.
- **The home folder is stored as `~`,** in every setting and text file, with either separator, so `/home/me/x` and
  `C:\Users\Me\x` are stored as `~/x` and `~\x`.

The registry checks every value again and refuses, by entry and pattern type, anything that should have been held back.

### `protostar configs push`

Back up this machine's setup as its snapshot. When the registry already holds the same entries, nothing is sent. To
key local-scope MCP servers by project, the registry is asked which project each of their folders is in; if it cannot
answer, nothing is sent:

```console
$ protostar configs push
✓ Backed up this machine's Claude Code setup as version 3, 17 entries.
  Kept on this machine, sent by name only: file/hooks/deploy.sh (github-token), mcp/github/env/GITHUB_TOKEN (env), settings/env/EDITOR (env).
! Not backed up: the MCP servers of /home/me/scratch (notes), because the registry has no project for it yet; backing up a session from it makes one.
$ protostar configs push
✓ Already backed up: this machine's Claude Code setup is version 3, 17 entries.
```

| Option | |
|---|---|
| `--harness-home <DIR>` | Read Claude Code's setup from this folder instead of `~/.claude`. `.claude.json` is then read from inside it. |
| `--json` | Print the backup as one [JSON object](json-output.md#config-changes). |

A setup larger than the registry takes in one request (`configurationRequestBytes` in `/v1/meta`, about 4 MB on a
registry behind AWS Lambda) is refused before it is sent, with its size and the limit.

### `protostar configs list`

Bare `protostar configs` runs this, with any options given, and exits like it.

List every machine's snapshot: the machine, its operating system, the version and how many entries it has. This machine
is marked. Then the named configurations, with their version and entries.
`--json` prints [one record per snapshot and per configuration](json-output.md#config-list-and-config-show), each
snapshot with its own `id` (registry ADR 0009), which `configs show`, `pull` and `delete` take with `--id` instead of
`--machine`.

### `protostar configs show <NAME> | --machine <MACHINE>`

Show a named configuration, or a machine's snapshot, entry by entry, with held-back values as `held back` and secrets
redacted. A configuration copied from a machine says which, and which version. `MACHINE` is a name or an id, as `list`
shows them; a name more than one machine has is refused, with their ids. `--id <ID>` names a snapshot by its own id
instead; a snapshot's header ends with it. `--version N` shows an earlier
version. `--json` prints the [document](json-output.md#config-list-and-config-show).

### `protostar configs create <NAME> --from-machine <MACHINE> | --from <FILE>` {#config-create}

Make a named configuration. With `--from-machine`, the registry copies that machine's current snapshot as it stores it;
later pushes from that machine do not change the copy. With `--from FILE`, or `--from=-` to read standard input, the
document is JSON as `configs show --json` prints a document's `document` (format 1, a file's bytes as base64
`content`). That is how an agent publishes one (registry ADR 0004).

A written document is checked here and sent only as `push` would send it: this machine's home folder becomes `~`, and a
string or file that looks like a secret is held back. A value where values are never sent, an `env` entry or an MCP
server's `env` or `headers`, is refused before anything is sent, naming the entry and never repeating the value:
write each as `{"heldBack": true}` and set it on each machine with `configs secrets`. A name the registry already has
is refused; change that one with `edit`.

```console
$ protostar configs create global --from-machine laptop
✓ Created the configuration global as version 1, 17 entries, copied from laptop's snapshot.
  Apply it to a machine with `protostar configs pull global`.
$ cat team.json | protostar configs create team --from=-
✓ Created the configuration team as version 1, 4 entries.
  Held back, sent by name only: mcp/github/env/GITHUB_TOKEN (env).
  Apply it to a machine with `protostar configs pull team`.
```

`--json` prints what was stored as one [JSON object](json-output.md#config-changes).

### `protostar configs edit <NAME>` {#config-edit}

Download the configuration's current version into a file, open it in your editor (`$VISUAL`, then `$EDITOR`), and
store what you save as the next version. Held-back values stay as `{"heldBack": true}` markers. A file left unchanged
sends nothing. `--from FILE` or `--from=-` takes the new document from there instead of an editor, for scripts and
agents; it is checked as `create` checks one.

The new version is based on the version downloaded. When someone saved a newer one meanwhile, nothing is stored, your
edit is kept in its file, and the message names the version the registry is at:

```console
$ protostar configs edit global
Editing global version 2. Values held back stay as markers; set them on each machine with protostar configs secrets.
✗ Not saved: the registry moved on to version 3 while you were editing version 2, and an edit never overwrites it.
Your edit is kept at /tmp/protostar-edit-…/global.json
Run `protostar configs edit global` again, and copy your changes across from the kept file.
```

`--json` prints what was stored as one [JSON object](json-output.md#config-changes). It needs `--from`: no editor is
opened, so `--json` without `--from` is refused (`invalid_usage`).

### `protostar configs rename <OLD> <NEW>`

Rename a named configuration. Its versions stay. The old name is remembered, so a later edit or delete of the old name is
refused with the new one. `--json` prints `name` and `previousName`.

### `protostar configs diff <A> [<B>]`

Each side is a named configuration, or a machine's snapshot with `--machine <MACHINE>`, compared in the order given:
`configs diff --machine desktop global` puts desktop on the left. Compare two sides, or, with one, that side with this
machine's setup as it is now.
This machine's side is read from disk and built as `push` builds it, values held back, and sent only to be compared: the
registry stores nothing, so the snapshot's version does not change. The registry decides what differs, the same way for
every client. A read-only access token may diff.

- Entries equal on both sides are counted, not listed. Home folders are stored as `~`, so `/home/alice/.claude/x` and
  `/home/bob/.claude/x` are equal.
- A held-back value compares by name only: present on both is equal, whatever the values are; present on one side is a
  difference.
- A changed setting shows only its parts that differ, each on a line: `-` for the left side's value, `+` for the right's,
  then which side has it ("only on laptop" when the other lacks it). An object is read key by key (`permissions.allow`
  is `allow` under `settings/permissions`), a list of plain values as a set, so one rule added is that one rule, and
  any other list by position (`[0].command`). Piped, the same words without colour.
- A changed file shows a line diff when both sides are UTF-8 text of at most 64 KiB; otherwise its size and hash.
- A value tied to its machine is marked: a path outside the home folder, a Windows drive path, a shell script when the
  other machine runs Windows, a PowerShell script when it does not.

```console
$ protostar configs diff --machine laptop --machine desktop
Comparing laptop (linux, version 1) with desktop (windows, version 1).

Only on laptop:
  mcp/db
    args     --data
             ~/data
    type     stdio
    command  /opt/db/bin/db-mcp
    machine-specific on laptop: a path outside the home folder: /opt/db/bin/db-mcp
  settings/env/GITHUB_TOKEN  held back

Different:
  file/CLAUDE.md
    --- left/file/CLAUDE.md
    +++ right/file/CLAUDE.md
    @@ -1,3 +1,3 @@
     # Rules
     Be brief.
    -Use tabs.
    +Use spaces.
  settings/model
    - opus    on laptop
    + sonnet  on desktop
  settings/permissions
    - allow  Read(~/notes/**)  only on laptop
    + allow  Bash(npm test)    only on desktop

✓ 2 only on laptop, 3 different, 4 the same. 1 tied to its machine.
```

| Option | |
|---|---|
| `--harness-home <DIR>` | Read this machine's setup from this folder instead of `~/.claude`, when it is a side. |
| `--json` | Print the [registry's comparison](json-output.md#config-diff). |

### `protostar configs pull <NAME> | --machine <MACHINE>` {#config-pull}

Apply a named configuration, or another machine's setup, to this one. Both work the same way; below, "the other
machine" is the configuration when one is named, and its pulls are recorded by the configuration's id, so a rename
keeps the record. It first shows every entry it would add, change or remove, the conflicts, and
what it cannot write, then asks. Nothing is written before you answer. It overlays: an entry only this machine has is kept.
The registry decides what differs, as for `configs diff`; this machine decides what
to do about it, from its own files and its record of earlier pulls. A read-only access token may pull, since nothing is
written to the registry.

- **Added, changed:** an entry the other machine has and this one lacks or has differently.
- **Removed:** only an entry an earlier pull of the same machine wrote, and that is still as that pull left it. So a
  setting the other machine dropped leaves this one too, and this machine's own extras stay.
- **Conflicts:** an entry changed here since the last pull of that machine, and changed there too. Both values are shown,
  and it is written only with `--force`. An entry changed (or removed) only here is kept as it is.
- **Home folder:** settings and hooks keep `~/` as stored, so `Read(~/notes/**)` and `~/.claude/statusline.sh` read the
  same on every machine: Claude Code expands `~/` in a permission rule, and a shell expands it in a status line or hook
  command. In MCP servers, marketplaces and scripts, which no shell may read first, `~` at the start of a path becomes
  this machine's home, as does `~\` in a setting from Windows. Markdown files (`CLAUDE.md`, commands, output styles) are
  written as stored.
- **Secrets:** no secret value comes from the registry, which never has one. An MCP server keeps this machine's `env` and
  `headers` values, those the other machine does not name included. One this machine lacks is left out, and listed with
  every other missing value for `protostar configs secrets`. A file the other machine held back whole, or a value the
  registry redacted, is not written.
- **Tied to the other machine:** an absolute path outside the home folder, a Windows drive path on Linux or macOS, a `.sh`
  script on Windows or a `.ps1` one elsewhere, a marketplace whose source is a local folder, and a plugin from such a
  marketplace. These are marked, and in a terminal a second question asks about them (default no). `--yes` writes them too.
- **Plugins and marketplaces** are only ever added, through Claude Code's own CLI. A plugin is installed at the version
  its marketplace offers now, not the one recorded, and the preview says so. A plugin this machine has at another version
  is left alone. A marketplace this machine has from another source is listed as not written, since Claude Code keeps
  one per name. A pull never uninstalls either.
- **Protostar's own hooks and MCP server** are never written or removed: `setup` manages them on each machine.

The preview gives every entry its own line, named in words with its value summarised: `model  opus`,
`permissions  7 allow, 3 deny`, `status line  ~/.claude/statusline.sh`, `MCP server linear  http, https://…`,
`CLAUDE.md  494 bytes`. A changed entry shows both values the same way, and a file its line diff. `--verbose` shows each
entry by its key with its value in full, as JSON.

When the pull wrote anything, this machine's setup is backed up in the same run, as `sync` would back it up (not with a
read-only access token). So `protostar status` reads the settings as in step straight after, and the next `sync` has
nothing to send. A backup that fails is named, amber, and leaves the exit code as the pull's.

How it writes: `settings.json` is read, changed key by key, and written through a temporary file, keeping every key the
pull does not name. A hook entry replaces only the other handlers of its event and matcher. Files are written only under
`~/.claude/`, with their executable bit. MCP servers go through Claude Code's own command, never by editing
`~/.claude.json`: `claude mcp add-json --scope user NAME -`, with the JSON on standard input so no secret value is ever
in the process list (a changed one is removed first with `claude mcp remove --scope user NAME`, and put back if the add
fails). `claude` runs without the variables that mark a Claude Code session (`CLAUDECODE`, `CLAUDE_CODE_CHILD_SESSION`
and the like), since Claude Code refuses JSON on standard input inside a session; a pull run by an agent still writes. A
`claude` that will not read standard input gets the JSON as an argument only for a server with no secret value in it;
any other is listed as not written, with the command to run yourself. A local-scope server (`mcp/PROJECT/NAME`) is
written with `--scope local`, run in this machine's checkout of the project: a folder Claude Code has been used in that the
registry places in that project, the main worktree first. With no such checkout it is listed as not written.
Marketplaces are added first, with `claude plugin marketplace add SOURCE --scope user` (SOURCE is `owner/repo#ref`, a git
URL, a `marketplace.json` URL or a folder, with `--sparse` for a sparse checkout), then plugins are installed with
`claude plugin install NAME@MARKETPLACE --scope user`. A plugin whose marketplace could not be added is not tried. A
marketplace source the CLI cannot take (an npm package, a folder inside a repository, a URL fetched with headers) is listed
as not written. Without a `claude` command, MCP servers, marketplaces and plugins are listed as skipped, with the
commands to run, secret values shown as placeholders. Claude Code's command is optional, so a skip is amber and leaves
the exit code at 0; run the same pull again once Claude Code is installed and it writes only what is still missing.
Any other entry that could not be written fails the pull (exit 1). `setup` and `sync` treat these the same way.

```console
$ protostar configs pull --machine laptop
✦ This pulls laptop (linux, version 3) onto this machine (windows).
│ To add
│   MCP server db  stdio, /opt/db/bin/db-mcp --data ~/data
│     tied to laptop: a path outside the home folder: /opt/db/bin/db-mcp
│   permissions    1 allow
│ To change
│   model
│     this machine  sonnet
│     laptop        opus
│ Secret values laptop has and this machine does not (the registry never holds them)
│   GITHUB_TOKEN   env
│ Set them here with `protostar configs secrets`.
│ 2 to add, 1 to change, 9 already the same.
? Write these 2 changes to this machine? [y/n] (n): y
Also write the 1 entry tied to laptop (marked above)? [y/n] (n): n
✓ Pulled laptop's setup, version 3: 1 added, 1 changed.
  settings/model
  settings/permissions
- 1 entry tied to laptop not written, as you chose.
✓ Backed up this machine's Claude Code setup as version 4: model and permissions changed since version 3.
```

Without a terminal and without `--yes`, it shows the preview, writes nothing and exits `1`. It also exits `1` when a
conflict is left unwritten or an MCP server, marketplace or plugin could not be written. What each pull wrote is recorded in
`~/.protostar/config-ledger.json`.

| Option | |
|---|---|
| `--harness-home <DIR>` | Apply to the setup in this folder instead of `~/.claude`. `.claude.json` is then read, and `claude` run, with this folder as `CLAUDE_CONFIG_DIR`. |
| `-y`, `--yes` | Write without asking, the entries tied to the other machine included. Needed without a terminal. |
| `--force` | In a conflict, write the other machine's side. |
| `--verbose` | Show each entry by its key with its value in full, instead of in words. |
| `--json` | Print what was written as one [JSON object](json-output.md#config-changes), with no preview and no question. Needs `--yes`. |

### `protostar configs secrets` {#config-secrets}

Type in the secret values a pulled setup held back and this machine lacks, one at a time, at a hidden prompt. Each is
asked by name, with where it goes: the `env` block of `settings.json`, or an MCP server's `env` or `headers`. A value is
written on this machine only. Nothing is sent to the registry: the command asks no registry at all, so it works signed
out and offline.

It knows what to ask from the record of earlier pulls (`~/.protostar/config-ledger.json`), which keeps the names of the
values each source held back, never a value. A value is missing when its place is here and empty: a settings `env` name
`settings.json` lacks, or an `env` or header name an MCP server here lacks. A server this machine does not have (a pull
did not write it) is not asked about. A pull made by an older protostar recorded no names: pull again first.

```console
$ protostar configs secrets
Secret values this machine has none for (the registry never holds them):
  mcp/api/headers/Authorization  MCP server api's headers, from laptop
  mcp/github/env/GITHUB_TOKEN  MCP server github's env, from laptop
  settings/env/API_KEY  the env block of settings.json, from laptop
! Held back whole, so they cannot be filled in here:
  file/hooks/deploy.sh  (github-token, on laptop)
Move each secret into an environment variable the script or setting reads, then push from the machine that has it.

Type each value; it is not shown. Leave one empty to skip it.
Authorization for MCP server api's headers:
GITHUB_TOKEN for MCP server github's env:
API_KEY for the env block of settings.json:
✓ Set 2 values on this machine. Nothing was sent to the registry.
  mcp/github/env/GITHUB_TOKEN
  settings/env/API_KEY
    ran claude mcp remove --scope user github
    ran claude mcp add-json --scope user github -  (the JSON on standard input)
! Skipped, still missing: mcp/api/headers/Authorization.
Run `protostar configs secrets` again to set it.
```

- **Hidden:** nothing typed is shown, not even as `*`. No value is printed, logged, or put in `--json`.
- **An empty answer skips** the value. It stays listed for the next run.
- **Settings `env` values** go into `settings.json` the way `configs pull` writes it: read, changed, and written through a
  temporary file, keeping every other key.
- **MCP values** go through Claude Code's own command, as `configs pull` writes a server: the server as this machine has
  it, with the new values added, is removed and added again with `claude mcp add-json --scope user NAME -` (or
  `--scope local`, in the checkout the pull wrote it in), the JSON on standard input, so no value is ever in the process
  list. If `claude` fails, the server is put back as it was and the command to run yourself is printed, with each value
  as a placeholder.
- **A file held back whole** (a script with a secret in it), or a value a secret pattern found elsewhere, cannot be
  typed in: putting the secret back would leave a script that holds it again. It is listed with the advice to move the
  secret into an environment variable the script reads.
- A later `configs pull` keeps every value set here, as it keeps all of this machine's secret values.

Without a terminal it lists what is missing, asks nothing and exits `1`. It also exits `1` when a value could not be
written. Otherwise it exits `0`, values skipped included.

| Option | |
|---|---|
| `--harness-home <DIR>` | Fill in the setup in this folder instead of `~/.claude`. `.claude.json` is then read, and `claude` run, with this folder as `CLAUDE_CONFIG_DIR`. |
| `--json` | Print the [missing values' names](json-output.md#config-secrets) and ask nothing. Never prints a value. |

### `protostar configs delete <NAME> | --machine <MACHINE>`

Delete a named configuration and every version of it, or a machine's snapshot and every version of it, after asking
(`--yes` to skip the question). No machine's files are touched. A deleted configuration's name is remembered, so an edit
of it is refused; creating that name again starts after its last version. A machine stays registered, and its next push
starts again at version 1, as a new snapshot with a new id. `--id <ID>` names a snapshot by its id instead of
`--machine`, as for `configs show`; so does `configs pull`. `--json` with `--yes` prints what was deleted as
[JSON](json-output.md#deletes).

## `protostar machines`

List every machine that backed something up to the registry: when it was last seen, and what the registry holds from
it. `protostar machines list` is the same command, and `machine` works too.

```console
$ protostar machines
╭───────────────────────┬─────────┬───────────┬──────────┬───────┬─────────┬───────────────╮
│ Machine               │ System  │ Last seen │ Sessions │ Setup │ Memory  │ Memory pulled │
├───────────────────────┼─────────┼───────────┼──────────┼───────┼─────────┼───────────────┤
│ laptop (this machine) │ linux   │ just now  │ 12       │ v3    │ 8 files │ none          │
│ desktop               │ windows │ 2 d ago   │ none     │ none  │ none    │ 8 files       │
╰───────────────────────┴─────────┴───────────┴──────────┴───────┴─────────┴───────────────╯
2 machines on https://registry.example. `protostar machines --json` gives their ids, for `protostar sessions list --machine ID`.
```

- **Machine** is the name the registry has for it now. Two machines that share a name are followed by the start of
  their id, `laptop (1a2b3c4d)`, and only then.
- **Sessions** counts up to 200 per machine; `200+` means at least that many.
- **Setup** is the version of the machine's snapshot from [`configs push`](#protostar-configs).
- **Memory** is the memory files the machine backed up (sent a version of) and still holds, deleted ones left out.
  **Memory pulled** is the files it holds only because it pulled them, so a pull is never counted as a backup.
- `--json` adds the times (the newest session, when the snapshot was pushed) and how many projects the memory is in.
- `?` means the registry did not answer for that part. Only the list of machines is needed.
- An MCP client signed in to the registry with write access (Claude Code through `protostar-mcp`, claude.ai) is
  registered as a machine so what it writes is attributed. It is not a computer, so it is listed under **Connected
  apps** below the table, with when it was last seen, and counted apart in the closing line and in `auth status`.
  History and other lists still name it where it wrote something.
- **Last seen** is when the machine last sent the registry a backup (a session or its settings), or when it first
  registered if it has sent none. Signing in again, re-registering or renaming it does not move it, and neither does
  opening a laptop; backing up from it does. A note under the table says so.
- **protostar-cli** under Connected apps is not another computer: it is the sign-in `protostar mcp` uses, which
  `protostar auth login` (and so `setup`) makes. The registry files it apart from the machine it came from for now
  (registry#220). A note under the list says so.

| Option | Description |
|---|---|
| `--registry <URL>` | Registry base URL. Defaults to `$PROTOSTAR_REGISTRY_URL`, then the saved default, then the built-in dev default. |
| `--json` | Print one JSON array of [machine records](json-output.md#machines), each with its id and `kind` (`computer` or `mcp-client`). |

### `protostar machines rename <NEW>`

Rename this machine in the registry, or another with `--machine`. History, sessions, search, `memories list` and every
table show the new name, for what the machine pushed before the rename too. The machine keeps its id, so nothing it
backed up moves.

```console
$ protostar machines rename work-laptop
This machine is now work-laptop in the registry, not vm-dev-01.
History, sessions and search show the new name. `protostar machines` lists them all.
```

This machine also keeps the name in `~/.protostar/machine.json`, so its next registration sends it. A machine signed in
with an access token is the token's machine, shared by everything that uses the token: renaming it renames that one
machine, and this machine keeps the name for the token. Name a machine as you sign it in with `--machine-name` on
[`setup`](#protostar-setup) or [`auth login`](#protostar-auth-login).

| Option | Description |
|---|---|
| `--machine <ID>` | Rename another machine: its id, the start of it (four characters or more), or its name, ignoring case. A name two machines share is refused, with their ids. |
| `--registry <URL>` | Registry base URL. Defaults to `$PROTOSTAR_REGISTRY_URL`, then the saved default, then the built-in dev default. |
| `--json` | Print [the rename](json-output.md#machines-rename) as one JSON object. |

It needs a token that may write; a read-only access token is refused before anything is sent.

## `protostar clusters`

Group some of your skills, agents and projects, and at most one named configuration, under a name, so a machine syncs only those: `protostar sync NAME`
makes the machine keep to the cluster from then on, and `protostar sync --all` goes back to everything. A cluster holds references: a member that is renamed
stays in, and one that is deleted from the registry drops out. A new item that takes a deleted one's name does not join,
and neither does one restored with `push --force`. A cluster cannot contain another cluster.

Clusters live in the registry, so these commands change nothing on this machine. To bring one to a machine, run
[`protostar sync NAME`](#sync-one-cluster). All of them take `--registry <URL>`, as elsewhere. With a read-only access token, only `list` and
`show` work.

### `protostar clusters list`

List your clusters and how many skills, agents and projects each holds. Bare `protostar clusters` does the same. `--json` prints
[one record per cluster](json-output.md#cluster-list-and-cluster-show), with its members.

### `protostar clusters show <NAME>`

Show what is in a cluster, under each item's current name:

```console
$ protostar clusters show laptop
laptop holds 2 skills, 1 project.
╭─────────┬─────────────────────────╮
│ Kind    │ Name                    │
├─────────┼─────────────────────────┤
│ skill   │ code-review             │
│ skill   │ notes                   │
│ project │ github.com/example/demo │
╰─────────┴─────────────────────────╯
```

`--json` prints the same [record](json-output.md#cluster-list-and-cluster-show).

### `protostar clusters create <NAME>`

Create an empty cluster. A name is up to 64 letters, digits, `.`, `_` and `-`, starting with a letter or digit. `all` is
not allowed, since it would be confused with everything you have. `--json` prints the cluster as
[JSON](json-output.md#cluster-changes).

### `protostar clusters add <NAME> <ITEM...>`

Add items to a cluster. When you have no cluster of that name, it is created first and the output says so; if the
items are then refused, the new cluster is deleted again, so nothing changed. An item is one of your personal skills,
one of your personal agents, or a project:

| `ITEM` | Means |
|---|---|
| `NAME` | Whatever has that name, when only one skill, agent or project does. |
| `skill:NAME` | The personal skill. |
| `agent:NAME` | The personal agent. |
| `project:NAME` | The project, by its name or id as `protostar projects list` shows them. |
| `project:.` | The project of the current folder. |

A name that fits more than one item is never guessed. Nothing is added, and the command to run for each is printed:

```console
$ protostar clusters add laptop notes reviewer
'reviewer' fits more than one item: the skill reviewer, the agent reviewer. Say which. Nothing changed.
Run the one you mean:
  protostar clusters add laptop notes skill:reviewer
  protostar clusters add laptop notes agent:reviewer
```

A project brings its own skills, agents and memory, so one of its skills or agents cannot be added by itself. The command
says which project to add. Either every item is added or none is. Adding one that is already in the cluster is not an error.
`--json` prints what changed as [JSON](json-output.md#cluster-changes); a name that fits more than one item is the error
`ambiguous`, with the candidates.

A cluster carries one configuration. Adding a second is refused, naming the one it has, with the two commands that
replace it:

```console
$ protostar clusters add containers configuration:work
The cluster 'containers' carries the configuration 'global', and a cluster carries only one. Remove 'global' from it first to carry 'work' instead. Nothing changed.
A cluster carries one configuration. To carry work instead of global:
  protostar clusters remove containers configuration:global
  protostar clusters add containers configuration:work
```

### `protostar clusters remove <NAME> <ITEM...>`

Take items out of a cluster, named as for `add`. The items are not deleted. A name is looked up among the cluster's members
only, and one that is not a member is reported but is not an error. `--json` prints what changed as
[JSON](json-output.md#cluster-changes).

### `protostar clusters rename <OLD> <NEW>`

Rename a cluster. What is in it stays. `--json` prints the cluster under its new name, with `previousName`, as
[JSON](json-output.md#cluster-changes).

### `protostar clusters delete <NAME>`

Delete a cluster, never what is in it. It says how many members stay and asks first. `-y` or `--yes` answers yes, and is
needed when input is not a terminal. `--json` with `--yes` prints the cluster deleted as [JSON](json-output.md#deletes).

## `protostar sessions`

Back up your harness's session transcripts to the registry, see what is backed
up, and read a session back. Each session is filed under the [project](../guides/projects.md) of the folder
it ran in. `protostar sessions` on its own prints its help; use one of the commands
below.

These options are shared by `push`, `status` and `list` (`show` takes `--registry`
and `--harness`, since it reads only the registry):

| Option | Description |
|---|---|
| `--registry <URL>` | Registry to use. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `-H, --harness <ID>` | Only this harness id (for example `claude-code`). |
| `--harness-home <DIR>` | Override the harness config root. |

### `protostar sessions push`

Back up every session transcript on this machine, newest first. Only what the
registry does not have yet is sent, so a second push sends nothing. You must be
[signed in](../get-started/authenticate.md) first.

On a terminal a progress bar shows the bytes sent and how fast they are going over
the network (`sending 4.8 MB/s`, compressed). When output goes to a file or a
pipe, you get one line when the run starts and one each time another tenth is
done. A run reaches 100% only when every transcript in it was backed up; a
transcript that is skipped or fails is counted as not finished and its bytes never
count as done.

Ctrl+C stops cleanly between or during chunks. Nothing is lost, and the next push
carries on from where this one stopped:

```console
$ protostar sessions push > push.log    # Ctrl+C part way
$ cat push.log
Backing up 2 transcripts (160 MB), newest first.
10%: 24 MB of 160 MB, 0 of 2 transcripts done, sending 4.6 MB/s.
20%: 40 MB of 160 MB, 0 of 2 transcripts done, sending 4.8 MB/s.
30%: 56 MB of 160 MB, 1 of 2 transcripts done, sending 4.8 MB/s.
╭──────────┬─────────┬───────┬────────────────────────────────╮
│ Session  │ Kind    │  Sent │ Result                         │
├──────────┼─────────┼───────┼────────────────────────────────┤
│ 5f0c1d2e │ session │ 16 MB │ partly backed up, 104 MB to go │
│ 6a1b2c3d │ session │ 40 MB │ backed up                      │
╰──────────┴─────────┴───────┴────────────────────────────────╯
5 transcripts: 1 backed up (56 MB sent), 3 already up to date, 1 not finished.
Registry: https://localhost:7579.
Stopped part way. Nothing is lost: run `protostar sessions push` again to carry
on.
```

A transcript another protostar process is already uploading (a capture hook's
background push, say) is skipped with that reason and goes next time.

A transcript is sent in chunks, each at most 16 MiB as read and no larger,
compressed, than the registry takes in one request (`transcriptChunkBytes` in
`/v1/meta`: 16 MiB, or about 4 MB on a registry behind AWS Lambda). A registry
that lists `mid-line-chunks` takes a chunk that ends in the middle of a line, so a
line too large for one request (a tool result holding an image, say) is sent in
pieces, and a push stopped part way carries on from what the registry holds. Only
lines the file has finished are sent, never the one still being written. An older
registry gets chunks of whole lines: a single line too large for it on its own is
not sent, the transcript fails with that reason, and the lines before it are kept.

Several transcripts go at once, each one's chunks in order, so the network is not
idle while a request waits for its answer. The push starts with 2 chunks in
flight and adds one while each makes it faster, up to 8; when one more adds
nothing, your uplink is full, and it holds there. When the registry is busy and
answers `429`, it sends fewer at once and sends the refused chunk again
([ADR 0009](../architecture/decisions/0009-a-backup-fills-the-uplink-several-chunks-at-once.md)).
`setup`'s backup does the same; the capture hooks send one chunk at a time.

The exit code is `0` when everything is backed up, `130` when stopped with Ctrl+C,
and `1` otherwise.

| Option | Description |
|---|---|
| `--verify` | Ask the registry what it holds of every backed-up transcript, in batches, and back up again what it lost. A transcript the registry holds differently from this machine's record is left alone and reported. |
| `--max-uploads <N>` | The most chunks in flight at once, 1 to 8. Defaults to 8. Lower it to leave room on a connection you share. |
| `--uploads <N>` | Exactly this many chunks in flight, 1 to 8, instead of finding how many make it faster. For diagnosing a slow backup. |
| `--json` | Print one JSON array, a record per transcript, instead of progress and a table. See [JSON output](json-output.md#sessions-push). |

`--verify` costs requests even when nothing changed, so plain pushes and the
capture hooks never do it.

:::note `--session`, for hooks
The capture hooks run `protostar sessions push --session <PATH>` to back up one
session (and its subagents) in the background, with no progress display; problems
go to `~/.protostar/capture.log`. It is hidden from `--help` and cannot be combined
with `--verify`. You should not need to run it yourself.
:::

### `protostar sessions status`

Show what is and is not backed up on this machine. It works offline: it compares
the transcripts on disk with what this machine last recorded as sent. A table
lists the pending transcripts and why each is pending, followed by a summary:

```console
$ protostar sessions status
5 transcripts on this machine (5 sessions, 0 subagents). All backed up. Last
backup: 2 min ago.
```

The exit code is `0` when everything is backed up and `1` while anything is
pending.

| Option | Description |
|---|---|
| `-a, --all` | List every transcript, backed up ones too, not only the pending ones. |
| `--verify` | Also ask the registry what it holds, to confirm the backups are really there (before wiping a machine, say). Changes nothing; it needs you to be signed in. |
| `--json` | Print one JSON array, a record per transcript, instead of a table. See [JSON output](json-output.md#sessions-status). |

```console
$ protostar sessions status --verify
5 transcripts on this machine (5 sessions, 0 subagents). All backed up. Last
backup: 2 min ago.
Verified 5 transcripts against the registry: 5 confirmed, 0 missing, 0 short.
```

### `protostar sessions list`

Bare `protostar sessions` runs this, with any options given, and exits like it.

List the sessions the registry holds from every machine, newest activity first,
plus this machine's sessions that are not fully backed up yet. Each row shows the day
it was last active, its title, project, machine, harness, number of prompts, size,
backup state and the start of its key. On a narrow terminal the harness, prompts
and size go first, then the title and project are cut, so 80 columns still show the
machine.

```console
$ protostar sessions list --project nomatch
No sessions match --project nomatch. Leave the filter out to see every session.
```

When the registry cannot be reached, or you are not signed in, it still lists
this machine's pending sessions, says why the rest are missing, and exits `1`.

| Option | Description |
|---|---|
| `-p, --project <ID\|NAME>` | Only sessions in this project: its id, or text in its name (for example the repo name, `demo-app`). The registry picks the project: a whole short name wins, and text several projects share stops with them listed. |
| `--machine <ID>` | Only sessions from this machine id. |
| `--since <DATE>` | Only sessions active on or after this date or time (for example `2026-11-12`, read in your local time zone). |
| `-n, --limit <N>` | How many to show, from 1 to 200. Defaults to 25. |
| `--json` | Print one JSON array, a record per session, instead of a table, for agents and scripts. |

With `--json`, each row is the registry's record of the session, with its stable
`id` first. A row for a session not fully backed up has a `pending` object added,
and a row the registry does not have at all (made from the file on this machine)
has no title and zero counts. A registry error goes to standard error as an error
object with a `code`, so standard output stays valid JSON. The fields and codes are
in [JSON output for agents and scripts](json-output.md).

```console
$ protostar sessions list --json -n 1
[{"id":"00000000-0000-0000-0000-000000001113","harness":"claude-code","key":"00000000-0000-0000-0000-000000001113","kind":"session","title":"hello 2","firstPrompt":"hello 2","projectId":"84ae7ab4-363a-4328-b80c-81c5f6495764","project":"github.com/example/demo-app","workingDirectory":"/home/alice/src/demo-app","machineId":"e43c5bac-e1ac-4493-b2fb-21abbca63a1b","machineName":"vm-dev-01","sourcePath":"/home/alice/.claude/projects/-home-alice-src-demo-app/00000000-0000-0000-0000-000000001113.jsonl","userMessages":1,"assistantMessages":1,"length":2511,"subagentCount":0}]
```

## `protostar memories`

Back up the memory your agents keep about each project, browse it across projects
and machines, and bring it to the same project on another machine. Claude Code keeps it in
`<config root>/projects/<folder>/memory/`, one markdown file per note plus a
`MEMORY.md` index. Each memory folder is filed under the
[project](../guides/projects.md) of the checkout it belongs to, found from the
working directory a session transcript in the same folder records (the folder's
name is never decoded), so memory and sessions share a project. `protostar memories`
on its own prints its help.

Every subcommand takes these, except that `show` reads only the registry and has no
`--harness-home`:

| Option | Description |
|---|---|
| `--registry <URL>` | Registry to use. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `--harness-home <DIR>` | Override the harness config root. |

Memory whose project cannot be known is still backed up, under a stand-in project
of its own named after the folder, for example `home-alice-tmp-scratch (folder not found)`.
One folder on one machine always lands on the same stand-in; the same folder name on
another machine is another folder. `memories list` shows its files under it, and
`memories pull` never writes it anywhere, since it has no checkout. If protostar later
finds where the folder belongs (a transcript appears, or the directory is created
again), the next push sends every file once more with the checkout, and the registry
moves the stand-in's memory to the checkout's project and removes the stand-in. A
`MEMORY.md` that project already has keeps every version of both, as if two machines
had backed it up.

How a memory folder's project is found:

- A folder with no transcript of its own
  borrows one from a worktree or subfolder session only when that session's
  checkout is the one the folder is named after. A folder that `memories pull` (or
  `sync`) wrote, or that a push once backed up, is recognised without a
  transcript: protostar records which git checkout it was for, and that record is
  used while the checkout is still there and still the same repo (same root
  commit, or with none, the same remotes). If it was moved, deleted or replaced,
  the folder is skipped and the message names the checkout, rather than filed under
  a stand-in apart from the project it was backed up for. A transcript always
  wins over the record. Last, since Claude Code deletes old transcripts but never
  memory, protostar looks on disk for the directory the folder is named after,
  encoding real paths the way the harness does (never decoding the name): exactly
  one match is used. When the name fits more than one (`/tmp/x/my-repo` and
  `/tmp/x/my/repo`), or none, the folder goes to its stand-in. The capture hooks never look on
  disk.

Some memory folders are reported as skipped rather than backed up:

- a folder whose recorded checkout was moved, deleted or replaced, as above;
- a second memory folder of the same checkout: worktrees share their main
  worktree's memory, which is backed up once. Nothing is lost, so these are not
  named one by one: `memories push` and `memories status` count them on one line,
  `setup` and `sync` say nothing, and `memories list --json` lists them with
  `kind` `shared`;
- any file over 256 KiB, or the limit the registry gives in `/v1/meta` when it lists
  `meta-limits`. Memory notes are a few KiB; the limit only stops something
  that is not a note.

### `protostar memories push`

Back up the memory files that are new, changed or deleted since the last backup.
An unchanged file costs a stat and no network call, so a second push sends
nothing. A changed file becomes a new version in the registry and the earlier
versions are kept. A file deleted on this machine is never deleted from the
registry: it is marked deleted on this machine and keeps its versions.

```console
$ protostar memories push
╭─────────┬────────────────────────┬──────────┬─────────┬───────────╮
│ Project │ Folder                 │ Uploaded │ Deleted │ Result    │
├─────────┼────────────────────────┼──────────┼─────────┼───────────┤
│ alpha   │ /home/alice/src/alpha  │        3 │       0 │ backed up │
│ beta    │ /home/alice/src/beta   │        2 │       0 │ backed up │
╰─────────┴────────────────────────┴──────────┴─────────┴───────────╯
Backed up 5 files for 2 projects from vm-dev-01. Registry: https://localhost:7443.
```

The exit code is `0` when every memory folder that could be backed up was, and `1`
otherwise. Skipped folders and files are reported but do not fail the push. `--json`
prints one JSON array, a record per memory folder, instead of the table; see
[JSON output](json-output.md#memories-push).

When a push places a folder that was backed up under a stand-in, it says so:

```console
$ protostar memories push
Memory of -home-alice-src-zoe, backed up when nobody could place it, is filed
under github.com/example/zoe now.
Memory for 1 project was already up to date in https://localhost:7443.
```

The capture hooks' background push (see [`capture`](#protostar-capture)) also backs
up the memory of the session's project, so memory goes up as agents write it.

### `protostar memories status`

Show which memory files are not backed up, and which conflicts a pull left for you
to resolve. It works offline: it compares the files on disk with what this machine
last recorded as sent.

```console
$ protostar memories status
Memory for 2 projects on this machine, 5 files. All backed up.
```

A conflict stays listed while its copy (`<name>.from-<machine>.md`, see
[`memories pull`](#protostar-memories-pull)) is in the memory folder. Merge what is
worth keeping into the file it is beside, then delete the copy.

A file [moved to another project](#protostar-memories-move-id) while it was changed
here is listed too, as `moved to <project>; changed here, so kept and not backed up`.
No push sends it, as that would file it back under this project. Copy what is worth
keeping into the project it moved to with `memories edit`, then delete it here.

The exit code is `0` when nothing is pending, no conflict is left and no moved file is
kept, and `1` otherwise.

### `protostar memories list`

Bare `protostar memories` runs this, with any options given, and exits like it.

List the memory files of every project, and which machines hold each one at which
version. No project needs to be checked out here, and nothing is changed. It
compares no content: two machines at different versions are shown side by side, and
what to do about it is up to you.

```console
$ protostar memories list
╭──────────┬───────────┬──────────────────────────────────────┬──────────┬───────────────────────────────────────────────────╮
│ Project  │ File      │ Id                                   │ Versions │ Copies                                            │
├──────────┼───────────┼──────────────────────────────────────┼──────────┼───────────────────────────────────────────────────┤
│ alpha    │ MEMORY.md │ 1e573111-9282-45ce-8dc8-9ffbd6bc501f │        1 │ laptop (this machine) v1                          │
│          │ dns.md    │ e0043b15-c57f-4b7c-92fa-0cd79cc7dd5b │        2 │ 2 machines (this one v1) changed since, not backed up │
│ beta     │ MEMORY.md │ 5b0f6c2e-6a43-4f43-9d0c-2a1f7f3e8d11 │        1 │ desktop v1                                        │
╰──────────┴───────────┴──────────────────────────────────────┴──────────┴───────────────────────────────────────────────────╯
`protostar memories list --json` lists each machine's copy.
```

One row per file. **Copies** names the one machine that holds a file; for several it counts them, with this machine's
version and state when it has a copy. `--json` lists every copy with its machine and version.

**Versions** is how many versions the registry keeps, numbered from 1 (a file created again after
[`memories delete --all-versions`](#protostar-memories-delete-path) is numbered after the erased ones). Read any of
them with [`memories show --version`](#protostar-memories-show-path). Each copy is at
the version its machine last sent or pulled. A pull tells the registry which files it
took (not with a read-only access token); a machine that pulled with
an older protostar is shown only once it sends the file. Other machines that
share a name are followed by the start of their id. On a terminal a project is named on its
first row only; piped output names it on every row. For this
machine the files on disk are used, pulled ones included, with a note when one is not
backed up, changed since it was synced, deleted, too large, a conflict copy from a
pull, or missing from the registry. A file deleted from the registry with `memories delete` is listed only
while this machine still has it, marked "deleted from the registry" or "erased from the registry".
The **Id** column is each file's id (registry ADR 0009), which `memories show`, `edit` and
`delete` take with `--id` instead of the path and project. It is left out first on a narrow terminal.

When the registry cannot be reached, or you are not signed in, it lists the files on
this machine under their folder's name, says why the rest are missing, and exits `1`.
A memory folder here that cannot be matched to a project is named with the reason,
whatever the filter.

| Option | Description |
|---|---|
| `-p, --project <ID\|NAME\|.>` | Only this project: its id, text in its name (text several projects share stops with them listed), or `.` for the project this folder belongs to. |
| `--local` | Only the files on this machine, without contacting the registry. Exits `0`. |
| `--json` | Print one JSON array, a record per file, instead of the table. See [JSON output](json-output.md#memories-list). |

### `protostar memories show [PATH]`

Print a memory file as the registry has it now. `PATH` is its path in the project's
memory folder, as `memories list` shows it. The project does not need to be checked out
here.

```console
$ protostar memories show dns.md --project alpha
dns.md
github.com/example/alpha · v2 · from desktop (windows 11 26100) · written 2026-11-02 09:14 · id 3c1e542b-8170-46ce-adc4-39b9d47ecb34

# DNS

Records go in through the API, with token [redacted:github-token].
```

`from` names the machine that sent the version as it was then, with its system.
`written` is when the version was written on that machine, the file's modification time there, not when
it was backed up or pulled; from a registry that lists `memory-written-at`. A push sends each file's
modification time to such a registry; a version sent without one is dated when the registry received it.

The registry redacts the secrets it recognises. To get the stored bytes, use
[`memories pull`](#protostar-memories-pull).

| Option | Description |
|---|---|
| `-p, --project <ID\|NAME\|.>` | The project: its id, text in its name, or `.` for the project this folder belongs to (the default). A name that matches several projects with memory lists them and exits `1`. |
| `--id <ID>` | The file's id, or its first 8 characters as `memories list --ids` and `search` print them, instead of `PATH` and `--project`. `PATH` may be those 8 characters too: `memories show 1e573111`. The id never changes, so it finds the file after its project was renamed, or after a stand-in for its folder was replaced by the real project, even when that merged it into the real project's file at the same path. |
| `--version <N>` | Show version N instead of the current one. |
| `--json` | Print one JSON object instead of the text. See [JSON output](json-output.md#memories-show). |

The exit code is `0` when the file was printed, and `1` otherwise.

### `protostar memories create <PATH>`

### `protostar memories edit [PATH]`

Create a memory file in the registry, or change the registry's version of one. Neither
needs the project checked out here. Both open a text editor, as `skills edit` does:
`$VISUAL`, then `$EDITOR`, then the system's default (nano or vi, Notepad, TextEdit),
which is only used on a terminal. An editor that saves by writing a new file and
renaming it over the old one works too. `create` starts from the note the registry says a new one starts from, and `edit`
starts from the file's stored bytes, never the redacted text `memories show` prints. The
file you edit is in a new folder under the system's temporary folder that only you can
open; it is removed once the edit is stored or nothing changed.

```console
$ protostar memories edit notes/deploy.md
✓ Saved notes/deploy.md in github.com/example/alpha as version 4. Its id is 4b1e7c52-0f3a-4d8e-9a61-2c5d7e8f9b10.
  Updated this machine's copy /home/me/.claude/projects/-home-me-src-alpha/memory/notes/deploy.md
```

- The file's id ends the line: `memories show --id`, `edit --id`, `move` and `delete --id` take it, and it does not change when the file moves. `memories show`, `edit --id` and `delete --id` also take its first 8 characters, as `memories list --ids` and `search` print it.
- Close the editor without a change and nothing is sent. A new note left empty is not
  created.
- If the file changed in the registry while you edited it, nothing is stored. Your edit
  is kept, its path is printed, and you run `memories pull` and then edit again. There is
  no `--force`.
- If a copy of the file on this machine has changes not backed up yet, the command stops
  before the editor opens. Push them or drop them first.
- Every checkout of the project on this machine gets the new version, and the ledger
  records it, so the next `push` or `sync` has nothing to send.
- `create` refuses a path the registry already has. A file deleted on every machine can
  be created again. It does not add the new file to `MEMORY.md`: run
  `memories edit MEMORY.md` for that.

Without a terminal, give the content with `--from`. Both commands need a sign-in that can
write: a read-only access token is refused.

| Option | Description |
|---|---|
| `-p, --project <ID\|NAME\|.>` | The project, as for `memories show`. `.` (the default) also finds a project that has no memory yet. |
| `--id <ID>` | `edit` only: the file's id instead of `PATH` and `--project`, as for `memories show`. |
| `--from <FILE>` | Take the new content from this file, or from standard input with `--from=-` (one word: a separate `-` is not read as its value), and open no editor. |
| `--harness-home <DIR>` | Override the harness config root, where this machine's copies are. |
| `--json` | Print what was stored as one [JSON object](json-output.md#memory-changes). Needs `--from`. |

The exit code is `0` when the file was stored or nothing needed sending, and `1`
otherwise.

### `protostar memories delete [PATH]`

Delete a memory file from the registry for every machine. The project does not need to
be checked out here, and no machine's file is deleted, this one's included. It asks
first, naming the file, its project, how many versions go and the copies on this
machine.

```console
$ protostar memories delete notes/old.md
✦ This deletes notes/old.md in github.com/example/alpha from registry.example for every machine.
│ From the registry
│   the file               an edit on any machine brings it back
│   3 versions             stay, and one is read with `protostar memories show notes/old.md --version 3`
│   a secret in it         stays too. To erase every version instead, add --all-versions.
│ On this machine
│   …/memory/notes/old.md  kept
│ No machine's local file is deleted: only the registry's copy is marked deleted.
? Delete notes/old.md? [y/n] (n): y
✓ Deleted notes/old.md in github.com/example/alpha for every machine. Its 3 versions are kept.
  Read the last with `protostar memories show notes/old.md --version 3`.
  This machine's copy is untouched: /home/me/.claude/projects/-home-me-src-alpha/memory/notes/old.md
```

By default the versions are kept. `memories list` and `memories pull` stop offering the file
(a machine that still has it sees it marked "deleted from the registry"), search stops
finding it, and `memories show --version N` still reads each version. A machine that sends
the old file again, whether or not it remembers syncing it, does not bring it back. New
content does: an edit on any machine that is then pushed, `memories edit`, or
`memories create`.

`--all-versions` erases every version instead, for a note a secret was written into. It
cannot be undone. Nothing of the content stays in the registry, its search entries
included; only the path, the version numbers used and a hash of each erased version
remain, so the registry can refuse them. A push of the path is then refused, and `memory
push` names the file and says so; a push of any erased content is refused even after the
file starts again. `memories create` starts it again, numbered after the erased versions.
Machines that still hold the file keep it: remove those copies yourself.

Without a terminal, `--yes` is needed, and without it nothing changes and the exit code
is `1`. It needs a sign-in that can write.

| Option | Description |
|---|---|
| `-p, --project <ID\|NAME\|.>` | The project, as for `memories show`. |
| `--id <ID>` | The file's id instead of `PATH` and `--project`, as for `memories show`. |
| `--all-versions` | Erase every version for good, rather than keep them. |
| `-y, --yes` | Delete without asking. Needed when input is not a terminal. |
| `--json` | Print how the delete ended as [JSON](json-output.md#deletes). Needs `--yes`. |
| `--harness-home <DIR>` | Override the harness config root, where this machine's copies are. |

The exit code is `0` when the file is deleted, now or before, or you answer no, and `1`
otherwise.

### `protostar memories move <ID>`

Move one memory file to the project it is about, keeping its id and every version. For
a note filed under the wrong project, such as one in a parent folder's memory that is
about one product, or one that came along when a folder was
[linked](#protostar-projects-link-project). Name the file by its id, as
`memories list` shows it, and the project by its name or id, as
`protostar projects list` shows them.

```console
$ protostar memories move 3b0ea196-0c4e-4f7b-9a51-2d1c8e7f6a10 --to protostar
✓ Moved protostar-ports.md from void-projects to protostar, with its versions. Its id is still 3b0ea196-0c4e-4f7b-9a51-2d1c8e7f6a10.
Each machine's next `protostar memories pull` brings it to protostar. It leaves void-projects, except where it was changed.
MEMORY.md is unchanged in both projects.
```

The move is one step in the registry: the file is in one project afterwards, never in
both or neither. Nothing on this machine changes until a pull. Then, in each checkout
of the old project, a copy unchanged since it was last synced is removed (`moved to
protostar; removed here, where it was unchanged`), and a copy changed here is kept and
no longer backed up (see [`memories status`](#protostar-memories-status)). Checkouts
of the new project get the file. Neither project's `MEMORY.md` is changed: edit the
index lines yourself.

When the project already has a file at that path, nothing moves and the command names
that file. `--merge` merges the two into it instead: it keeps every version of both
and its own id, the copy changed last is its content, and the moved file's id reads
it from then on. The text is not merged; tidy it with `memories edit`. `--path` gives
the file another name in the new project instead.

It needs a sign-in that can write.

| Option | Description |
|---|---|
| `--to <NAME\|ID>` | The project to move it to: its name or id. Required. |
| `--path <PATH>` | A new path in that project's memory folder. |
| `--merge` | Merge into a file already at the path, instead of stopping. |
| `--json` | Print where the file is now as one [JSON object](json-output.md#memory-changes). |

The exit code is `0` when the file moved or merged, and `1` otherwise.

### `protostar memories pull`

Bring the registry's memory to each project checked out on this machine, so a new
agent session there starts with what was learned elsewhere, even at a different
path or on another OS.

The registry knows a project by its facts (root commit, remotes), not by where it
is on this machine, so pull looks for local checkouts in these places only:

- the working directories your harness's session transcripts record (every folder
  you have opened in Claude Code here);
- folders you name with `--scan <DIR>` (repeatable), and their direct subfolders
  that are git checkouts. No deeper, and the disk is never crawled;
- the checkout an earlier pull wrote memory for, while it is still there and still
  the same repo, so a pull from any folder keeps it up to date.

Each checkout is matched to a project the same way its sessions are (see
[projects](../guides/projects.md)). Memory is written to the memory folder of the
checkout's main worktree, named by encoding its path the way Claude Code does, and
created when Claude Code has never opened the project here. Two checkouts of one
project at different paths each get the memory.

Pull never loses a change made on this machine. For each file it compares three
things: the file here, the registry's current version, and the version this machine
last synced (what it last pushed or pulled):

- **New on either side:** a file only the registry has is written; a file only
  this machine has is left for `memories push`.
- **Changed elsewhere only:** a file unchanged here since this machine last synced
  it is updated to the newer version, when that version was edited from the one
  this machine has (`memories push` tells the registry which version each file was
  edited from). The version it had stays in the registry. A version another
  machine made without ever having this one counts as changed on both sides.
- **Changed here only:** left as it is for the next `memories push`.
- **Changed on both sides:** this machine's file is kept, and the other machine's
  version is written beside it as `<name>.from-<machine>.md` (for example
  `notes/port.from-laptop.md`; the machine name keeps letters, digits, `-` and `_`,
  and `-2`, `-3` are added when a different copy already has the name). A pointer
  line to it goes at the top of `MEMORY.md`, so an agent reads it, and the pull
  reports `conflicted (here and on laptop)`. Nothing is merged by a model: merge
  it yourself, or ask an agent to, then delete the copy. Pulling again makes no
  second copy.
- **`MEMORY.md` changed on both sides:** merged line by line. Its lines are
  one-line pointers, so the result is every line this machine has, in its order,
  then each line from the other machine this one lacks. No line from either side
  is dropped. This rule applies to `MEMORY.md` only, by name; every other file
  conflicts as above. When the merged index is longer than Claude Code loads into
  a session (200 lines or 25 KB), the pull says so.
- **Deleted here, changed elsewhere since:** the change wins and the file comes
  back, with a message. Deleted here and not changed elsewhere: not brought back.
- **Deleted elsewhere, still here:** kept, and reported. Deleted on every machine:
  not written.
- **Moved to another project:** removed here when unchanged since last synced, kept
  and no longer backed up when changed here (see
  [`memories move`](#protostar-memories-move-id)).

The merge happens on the machine that pulls. The other machine receives the merged
file the next time this one pushes (the capture hooks push at the end of each
session) and it pulls.

Conflict copies stay on this machine. `memories push` never sends them, and their
pointer lines are left out of the `MEMORY.md` it sends, so another machine is never
handed a pointer to a file it does not have. A note of your own whose name has the
same shape (`x.from-name.md`, no dot in the name) is treated as a copy too.

Files are written through a temporary file and a move, never through a symbolic
link, and only inside the memory folder. Each file written is recorded as backed
up, so the next `memories push` does not send it back. The pull then tells the
registry which files each checkout now holds at its version (written, updated, or
already equal; not the ones it kept its own version of), so
[`memories list`](#protostar-memories-list) on another machine shows this one holding
them. That is skipped with a read-only access token, which may not write. Projects with memory but no
checkout here are named, the first few and then a count.

```console
$ protostar memories pull
Pulled memory for 1 project: 1 written, 1 updated, 1 conflicted.
  alpha: 1 written, 1 updated (/home/alice/.claude/projects/-home-alice-work-alpha/memory)
    MEMORY.md: changed here and on laptop; merged line by line, 1 line added.
    notes/port.md: conflicted (here and on laptop). Kept this machine's; laptop's is beside it as notes/port.from-laptop.md, listed in MEMORY.md. Merge it by hand, then delete the copy.
  Not on this machine: beta.
    Clone one, open it in your harness or name its folder with --scan, then pull again.
```

| Option | Description |
|---|---|
| `--scan <DIR>` | Also look for checkouts in this folder and its direct subfolders. Repeatable. |
| `--json` | Print one [JSON array](json-output.md#memory-changes): a record per checkout written to, then one per project not here. |

The exit code is `0` unless a memory folder could not be written. Conflicts and
skipped projects do not fail the pull.

### `protostar sessions show`

Read a backed-up session as a conversation, from any machine you are signed in on.
Give its id or its key from `protostar sessions list`, or enough of the start of the
key to name one session (case does not matter); a subagent's id or whole key works too. Prompts and
replies are shown in order. Each tool call is one line (the tool and what it acted
on), and so is each subagent, through the call that started it:

```console
$ protostar sessions show 7d3c9a52
List files and summarise README
github.com/example/demo-app · vm-dev-01 · claude-code · 2026-11-19 04:00 to 2026-11-19 04:01
7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d · 4.2 MB, stored as 980 KB
Skills used
  code-review                   2 uses  v3?  installed here
  user-stories                   1 use  v1?  not installed here
  old-helper                     1 use       deleted from the registry, not installed here
  b-fac:orchestrated-delivery    1 use       plugin
  ? the version in use then, inferred from when the skill's versions were pushed
  protostar skills pull user-stories installs it here.

You 04:00
  List the files here, then ask a helper to summarise README.md. My token is [redacted:github-token]

Assistant 04:00
  I'll list the files first.
  ▸ Bash ls -la
  ▸ Task subagent general-purpose: Summarise README
  There are two entries, README.md and src. The helper says the README describes a demo app.
```

Secrets the registry recognises (tokens, keys, passwords) are shown as
`[redacted:<type>]`. The backup itself keeps the original bytes.

**Skills used** lists the skills the session ran (its subagents' too), with how
many times. The version is the registry's guess, marked `?`: the newest version
pushed before the skill was last used, or by the session's own machine within two
minutes after (protostar backs a skill up just after it is used, and names the
machine it pushes from, so another machine's push in those minutes is not counted).
Each one is also marked when it applies:

- **installed here**: this machine has the skill where the session would load it.
- **not installed here**: this machine has no skill of that name where the
  session would load it. Your personal skills count (`~/.claude/skills`, or under
  `--harness-home`), and so do the project skills of the folder you run the command
  in (`<project>/.claude/skills`), but only when that folder is the session's
  project. Checking that asks the registry once, and only when a skill is found
  nowhere but there.
- **deleted from the registry**: the skill was deleted there since. A local copy
  can still be installed.
- **not in the registry**: it was never pushed, so it has no version.
- **plugin**: a plugin's skill (`plugin:skill`). Plugins are not checked, so
  these are never marked "not installed here".

When a skill the registry still has is not installed here, the list ends with the
`protostar skills pull` command that installs them all.

A skill renamed since the session is shown by its name now, followed by the name
the session used: `lint-js (was lint)`. "Installed here" looks for the name it
has now.

**Agents used** lists your own custom agents the session delegated to (its
subagents' too), with how many times, the version marked `?`, and whether the
agent matched is `personal` or `project` (a project agent of that name wins, as
Claude Code loads them). The version is the newest pushed by the time the session
ended, since protostar backs agents up when a session ends. Built-in agent types
(`general-purpose`, `Explore`, `Plan`) and plugin agents are never listed.
**deleted from the registry** marks an agent deleted since. An agent renamed since
is shown by its name now, followed by the name the session used:
`ef-migrator (was migrator)`, so the name shown is one `protostar agents pull` and
the MCP tool `get_agent` find. A name another agent took over after the session
(a deleted or renamed agent's name pushed again as a new agent) still reads as
**deleted from the registry**, never as the new agent. "Agents used: none of
yours" means the session delegated to none of your agents.

When the registry does not answer for these, the session is shown without that block. Listing the skills costs one
request, made while the conversation downloads.

Without `--full`, each tool call is one line: the tool and what it acted on. A
long path is cut from the start, so the file's name stays
(`▸ Edit .../src/cart/total.ts`), and anything else from the end. The last line
says how to see them in full.

With `--full`, each tool call's input and result follow it, and each subagent's
own conversation is nested, marked with a bar, right after the call that ran it.
An edit, a multi-edit or a write shows the file's whole path and the lines it took
out (`-`) and put in (`+`) instead of its input as JSON:

```console
$ protostar sessions show 27df036a --full
...
  ▸ Edit .../repos/clients/acme/checkout-service/acme-web/src/cart/total.ts
      /home/me/source/repos/clients/acme/checkout-service/acme-web/src/cart/total.ts
      -   return lines.reduce((sum, l) => sum + l.cents, 0);
      +   return lines.reduce((sum, l) => sum + Math.round(l.cents), 0);
    ◂ result
      The file /home/me/source/repos/clients/acme/checkout-service/acme-web/src/cart/total.ts has been updated.
```

Any other tool's input is shown as JSON:

```console
$ protostar sessions show 7d3c9a52 --full
...
  ▸ Task subagent general-purpose: Summarise README
      {
        "description": "Summarise README",
        "prompt": "Read README.md and summarise it in one line.",
        "subagent_type": "general-purpose"
      }
    ◂ result
      The README describes a demo app.
┌ Subagent general-purpose: Summarise README 7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d.agent-a1b2c3d4e5
│
│ Task 04:00
│   Read README.md and summarise it in one line.
...
└
```

A session is shown as it downloads, so even a very large one starts at once and
uses little memory. When standard output is a file or a pipe rather than a
terminal, the conversation is written as plain text: no colour, and long lines
are left whole instead of wrapped at 80 columns. An id that matches nothing says so and suggests
`protostar sessions list`. A prefix that matches several sessions lists them,
and you give more of the id. Either way the exit code is `1`. A prefix of 4
characters or more is looked up in one request; a shorter one is matched by
reading the session list a page at a time.

| Option | Description |
|---|---|
| `--registry <URL>` | Registry to use. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `-H, --harness <ID>` | Only look in this harness's sessions. |
| `--full` | Also show each tool call in full: its input and result (an edit or write as the lines it changed), and subagents' conversations where they ran. |
| `--harness-home <DIR>` | Look for this machine's skills under this harness config root instead of the default (`~/.claude`). |
| `--json` | Print a session record, then one JSON record per message (JSON Lines), instead of the conversation. See [JSON output](json-output.md#sessions-show). |

`ID` is the session's id or its key ([Ids](json-output.md#ids)). The id is the one
the registry gave the session (registry ADR 0009), `id` in `sessions list --json`
and first in the header here; it stays the same when the session is backed up from
another machine or its folder is linked to another project. The key is the
harness's, `key` in the JSON. After the key comes the session transcript's size and
what the registry's store keeps of it, compressed (`storedBytes` in the JSON). A Claude Code key is a UUID too, so a whole UUID is
tried as the registry's id first and as a key when it is no session's id. The start of a
key still works. `sessions delete` takes the same, and a whole id is enough for
`--yes`, as a whole key is. `sessions delete --json --yes` prints the session deleted as
[JSON](json-output.md#deletes).

## `protostar search <QUERY>`

Find a session or a memory file by what it says, across everything backed up from
every machine: "the session where we decided X", or "what did we learn about DNS
in any project". The registry does the searching. Each hit shows its kind, its
title (or the memory file's path), its project, machine and date, a session's
short id, the text around the match with the matched words highlighted, and the
command that opens it:

```console
$ protostar search '"parentUuid ordering"'
memory   replay.md
         github.com/example/demo-app · vm-dev-01 · 2026-11-20 01:08
         Replay Transcripts replay in parentUuid ordering, not file order
         protostar memories show 1e573111

session  Fix transcript replay order
         github.com/example/demo-app · vm-dev-01 · 2026-11-19 04:03 · 7d3c9a52
         token [redacted:github-token] to fetch the branch, then fix it. We
         decided on parentUuid ordering: each line follows the line its
         parentUui...
         protostar sessions show 7d3c9a52
```

A session opens with `protostar sessions show` and its short id, a memory file with
`memories show` and the first 8 characters of its id, and an agent with `agents show --id`. Hits come best match
first, then most recent; a session and its subagents each count once.

The query uses web search syntax: every word is required, `"quoted words"` must
appear as a phrase, `or` gives an alternative and `-word` leaves out what has it.
Words match by their English stem and ignore case. Quote the whole query for your
shell. Sessions are searched by what you typed, the assistant's replies and the
names of the tools it called (not tool inputs or results), and memory by each
file's current version.

Secrets the registry recognises are redacted before anything is searched, so a
token's value finds nothing and a snippet shows `[redacted:<type>]` in its place.

```console
$ protostar search kubernetes
No matches for 'kubernetes'.
```

No match exits `0`.

| Option | Description |
|---|---|
| `-k, --kind <KIND>` | Only `session` (sessions and their subagents) or `memory`, or `agent` to search your custom agents instead. Sessions and memory by default. |
| `-p, --project <ID\|NAME\|.>` | Only this project: its id, text in its name (text several projects share stops with them listed, as in `sessions list`), or `.` for the project this folder belongs to. |
| `-n, --limit <N>` | How many to show, from 1 to 100. Defaults to 20. |
| `--json` | Print one JSON array of hits instead of the list. See [JSON output](json-output.md#search). |
| `--registry <URL>` | Registry to use. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |

`--project .` resolves this folder the way a backup files its sessions (see
`protostar projects`), and prints which project that is first. A folder with
nothing backed up yet has no project, so it finds nothing.

```console
$ protostar search '"DNS records"' --kind memory --project homelab --json
[{"kind":"memory","id":"3f0c2a8e-6d4b-4e7a-9b1c-5a2e8d7f4c10","path":"dns.md","projectId":"ecb56db5-bb0f-41d1-8a7f-4b476620727c","project":"github.com/example/homelab","machineId":"178aa838-787d-4a5c-82e3-009c277ccec5","machineName":"vm-dev-01","date":"2026-11-20T07:08:23.134151+00:00","snippet":"«DNS»\n\n«DNS» «records» are added with the Technitium API, never by editing zone files"}]
```

## `protostar mcp`

Give coding agents the registry's MCP tools over standard input and output, signed in as this machine. Register it
with your agent rather than running it yourself. [`protostar setup`](#protostar-setup) does this for Claude Code; by
hand:

```console
$ claude mcp add --scope user protostar -- protostar mcp
```

When it starts, it connects to the registry:

- **A registry it can reach and use:** it forwards `tools/list` and `tools/call` to the registry's `/mcp`, so the
  agent gets every tool the registry serves: reading, creating, editing, renaming, moving and deleting skills, agents,
  memory, sessions, clusters, projects and configurations. A delete names the item in full in `confirm`. The tools and
  their descriptions are the registry's; `protostar mcp` adds none. The one thing it changes on the way is
  `project: "."`, which becomes the id of the project of the folder the agent runs in (the registry cannot see that
  folder). It signs in with the stored access token as it is, or with a browser sign-in's token for `/mcp`, which
  [`protostar auth login`](#protostar-auth-login) gets in the same browser visit. A sign-in from before that has none:
  the local tools run, and the server's instructions and standard error say to run `protostar auth login` again.
  Every request to `/mcp` from a browser sign-in names this machine in the
  `Protostar-Machine` header, so what the agent writes is this machine's, as a backup from here is, and not the
  sign-in's (**protostar-cli** under Connected apps). A machine not yet registered with the registry registers first;
  if it cannot, the header is left off and writes are the sign-in's as before. An access token sends no header: what it
  writes is already its own machine's. If the
  registry answers that it does not know the machine (`unknown-machine`, after it was removed there, say), the machine
  registers again, once, and the request is sent again: with the header when that worked, and otherwise without it, as
  is every later request until `protostar mcp` restarts.
- **A registry that is waking up:** one whose database pauses when idle takes 15 to 30 seconds to answer its first
  request, longer than a harness may wait for a server to start (Claude Code waits 30 seconds by default, `MCP_TIMEOUT`).
  So the server starts within 10 seconds whatever the registry does. A registry that has not answered by then is
  waited for behind it: its capabilities are asked for up to 15 seconds, and once more for 30 (also after a `503`).
  Meanwhile `tools/list` answers with the local read-only tools, and a tool call waits for the registry. Once it
  answers, calls are forwarded, and the server tells the agent its tool list changed, so the next `tools/list` is the
  registry's. A registry that refuses the connection is not waited for.
- **A registry it cannot reach or connect to:** it serves its own read-only tools, `search`, `list_sessions`,
  `get_session`, `get_session_skills`, `get_session_agents`, `get_memory` and `get_agent`. Everything they return is
  redacted by the registry, and one result is at most 80,000 characters, with long sessions paged. Against a registry
  older than 0.14.0 these tools run too, but each refuses with `registry_outdated`.

Either way it keeps standard output for the protocol alone, and a running agent keeps the tools it started with until
it restarts. See [Let your agents search your history](../guides/agents-search-history.md).

| Option | Description |
|---|---|
| `--registry <URL>` | Registry to use. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |

## `protostar projects`

See which [project](../guides/projects.md) a folder belongs to, and link or unlink
it. A project is what sessions and project skills are filed under, the same on
every machine. With no subcommand, `protostar projects` is `protostar projects show`.

These options are shared by `push`, `status` and `list` (`show` takes `--registry`
and `--harness`, since it reads only the registry):

| Option | Description |
|---|---|
| `--registry <URL>` | Registry to ask. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. |
| `-C, --dir <DIR>` | The folder to ask about. Defaults to the current directory. |

### `protostar projects show`

Show the folder's project and how it was recognised:

```console
$ protostar projects
Folder         /home/alice/src/demo-app
Project        demo-app
Origin         github.com/example/demo-app
Id             84ae7ab4-363a-4328-b80c-81c5f6495764
Recognised by  the repo's root commit 720d3077c24b
Git            root 720d3077c24b on refs/heads/main, origin
               https://github.com/example/demo-app.git
```

A folder no backup has reported yet shows `none yet: the first backup from here
creates it` as its id. When the registry suggests the folder may belong to
another project, the suggestions are listed with the `protostar projects link`
command for each; nothing is linked until you run it.

If the registry cannot be reached, or you are not signed in, it shows what can be
worked out on this machine (the identity it would use and the git facts), says
why, and exits `1`. Otherwise it exits `0`.

| Option | Description |
|---|---|
| `--json` | Print JSON instead of text, for agents and scripts: the local `facts`, the registry's `project`, and a `registryError` when the registry could not answer. |

### `protostar projects link <PROJECT>`

Link the folder, on this machine, to a project. `<PROJECT>` is the project's name
or id, as `protostar projects list` shows them (its whole origin works too). The
folder's sessions move with it, and any project skills that move too are listed
under **Skills moved**:

```console
$ cd ~/notes
$ protostar projects link demo-app
Linked this folder to demo-app. Its sessions moved with it.
Folder         /home/alice/notes
Project        demo-app
Origin         github.com/example/demo-app
Id             84ae7ab4-363a-4328-b80c-81c5f6495764
Recognised by  a link you made from this folder (`protostar projects unlink`
               removes it)
Skills moved   none
```

The folder's agent memory moves too:
every memory file when the folder had a project of its own, otherwise the files no
other folder holds. A file the project already has at the same path, typically
`MEMORY.md`, is merged into the project's file: both folders' versions are kept,
the copy changed last is the live content, and every machine's next
`protostar memories pull` gets the other as a parallel edit (a conflict copy beside
the file, or for `MEMORY.md` a line merge). The text itself is not merged, so the
index may need tidying by hand; `protostar memories move` moves a single note that
belongs to another project:

```console
$ protostar projects link protostar
Linked this folder to protostar. Its sessions moved with it.
...
Memory moved   ports.md
Memory merged  MEMORY.md
This file was already in protostar. Each now keeps both folders' versions in one
file, so nothing is lost. The copy changed last is the live content. Other
machines get the other copy on their next pull, beside the file or merged into
MEMORY.md.
  The text was not merged. Tidy it with `protostar memories edit <path>`.
  A note that belongs elsewhere moves with `protostar memories move <id> --to <project>`.
  MEMORY.md  f4948280-30a0-4716-a614-bcb2140cbdea
```

A project the registry does not know is an error (exit `1`). `--json` prints the link as one
[JSON object](json-output.md#projects-link-and-projects-unlink).

### `protostar projects list`

List your projects: each one's short name, then its origin (the remote or folder it
was seen from):

```console
$ protostar projects list
╭───────────┬─────────────────────────────╮
│ Name      │ Origin                      │
├───────────┼─────────────────────────────┤
│ demo-app  │ github.com/example/demo-app │
│ demo-fork │ github.com/someone/demo-app │
│ notes     │ notes                       │
╰───────────┴─────────────────────────────╯
Name a project by its name or id: `protostar projects link NAME`, `protostar projects rename NAME NEW-NAME`.
```

| Option | Description |
|---|---|
| `--registry <URL>` | Registry to ask. |
| `--json` | Print one JSON array of [project records](json-output.md#projects-list-and-projects-rename); an error goes to standard error as an error object. |

### `protostar projects rename <PROJECT> <NEW-NAME>`

Give a project another short name. `<PROJECT>` is its name or id. The new name is
1 to 64 letters, digits, `.`, `_` or `-`, starting with a letter or digit, and is
stored in lowercase. Backups never change a project's name, so it stays what you
chose:

```console
$ protostar projects rename demo-app-2 demo-fork
Renamed the project to demo-fork. Its old name is free now, and nothing redirects from it.
Project  demo-fork
Origin   github.com/someone/demo-app
Id       0b6f6c43-8a1d-4f9e-9d55-3c1f1f0e2a71
```

A name another of your projects has is refused (exit `1`), naming that project:

```console
$ protostar projects rename demo-fork demo-app
Another of your projects is named 'demo-app' (84ae7ab4-363a-4328-b80c-81c5f6495764). Rename that one first, or pick another name.
```

| Option | Description |
|---|---|
| `--registry <URL>` | Registry to use. |
| `--json` | Print [the rename](json-output.md#projects-list-and-projects-rename) as one JSON object: `outcome` and `project`; an error goes to standard error as an error object. |

### `protostar projects unlink`

Remove the folder's link, so it is recognised the usual way again:

```console
$ protostar projects unlink
Unlinked this folder. It now belongs to notes.
```

In a copy of a repo that shares its project with other copies (a fork, or a
second clone), with no link to remove, `unlink` gives this folder a project of its
own instead. Run `protostar projects unlink` again to rejoin. A folder that is not
linked and is already its own project is left alone (`Nothing changed.`).

An unlink moves no memory back: once merged, two folders' files cannot be told
apart again. The folder's next `protostar memories push` files what it holds under
the project it belongs to then.

Project skills you pulled into the folder while it was linked stay the linked
project's skills after an unlink while you leave them as they are: `skills list`
lists them under that project, `skills pull` keeps them up to date from it, and
`skills push` reports them unchanged. Once you change one here (or the linked
project no longer has it, or this folder's own project has a skill of that name),
it belongs to this folder's project instead: `skills list` shows it as only here,
and `skills push` backs it up as a new skill of this folder's project.

`unlink` (and a `link` that changes the folder's project) lists these skills and
what becomes of each, in place of **Skills moved** when none moved:

```console
$ protostar projects unlink
Unlinked this folder. It now belongs to notes.
Folder         /home/alice/notes
Project        notes
...
2 skills of project github.com/example/demo-app stay in this folder. They synced here as that project's and did not move with the folder:
  deploy  unchanged here, so it stays github.com/example/demo-app's skill and
          `protostar skills pull` keeps it up to date from there. If you change
          it here, the next backup (the capture hook, `protostar skills push` or
          `protostar setup`) backs it up as a new skill of notes instead.
  lint    changed here since it was pulled, so it now belongs to notes: the next
          backup (the capture hook, `protostar skills push` or `protostar
          setup`) backs it up there as a new skill.
```

Other cases say that this folder's project has its own skill of that name (run
`skills list` to compare them), that the linked project no longer has it,
or that it was deleted or renamed in the registry.

Project agents pulled while the folder was linked follow the same rule, with
`agents list`, `agents pull` and `agents push`, and are listed the same way
under the skills, as `1 agent of project ... stays in this folder`. An agent is
named exactly, so only an agent of exactly that name in this folder's project
counts as its own. When the capture hook later backs such a copy up
into this folder's project, its line names the project, and the line is also
written to `~/.protostar/capture.log` and shown as a note by `protostar status`.

`--json` prints the unlink as one [JSON object](json-output.md#projects-link-and-projects-unlink).

## `protostar auth`

Sign in to the registry, sign out, and manage access tokens. Bare `protostar auth` has nothing obvious to list, so it
prints this group's help and exits `0`; bare `protostar auth token` lists your access tokens.

### `protostar auth login`

Sign in via your browser, or with an access token on a machine the browser cannot come back to, and store the session.
Refused while `PROTOSTAR_TOKEN` is set, since that access token would be used instead of the sign-in.

| Option | Description |
|---|---|
| `--registry <URL>` | Registry to sign in to. Defaults to `PROTOSTAR_REGISTRY_URL`, then the saved default, then `https://localhost:7443`. Saved as the default once sign-in succeeds. |
| `--provider <NAME>` | Skip the registry's sign-in chooser and go straight to this provider (e.g. `github`). |
| `--no-browser` | Print the sign-in URL instead of opening a browser automatically. |
| `--timeout <SECONDS>` | How long to wait for the browser sign-in to complete (default `300`). |
| `--token <TOKEN>` | Sign this machine in with an [access token](configuration.md#access-tokens) instead of a browser. The value stays in your shell history and is shown to other users by `ps`; `--token-stdin` avoids both. |
| `--token-stdin` | As `--token`, reading the token from standard input, such as a pipe or a file. On a terminal it asks for the token and shows nothing of what is typed. |
| `--trust-certificate <KEY>` | Trust the registry's certificate, and remember its key, if the key has this fingerprint: `sha256/` and 44 characters, as the server prints it. For when there is no one to ask, and to accept a key that changed. See [A certificate no authority signed](#certificates). |
| `--machine-name <NAME>` | Name this machine in the registry once signed in, as [`machines rename`](#protostar-machines-rename-new) does. Defaults to the host name; with an access token in `PROTOSTAR_TOKEN`, the token's name. |
| `--json` | Print one object instead of text. Needs `--token` or `--token-stdin`: the browser sign-in needs a person, so `--json` without either is refused. See [JSON output](json-output.md#auth-login-and-auth-logout). |
| `--admin` | Sign in as the registry's administrator too, for [`protostar registry`](#protostar-registry): a second browser sign-in, kept apart from this machine's everyday one. Takes `--provider`, `--no-browser` and `--timeout` only. See [The administrator's sign-in](#the-administrators-sign-in). |

With `--token` or `--token-stdin` the registry is asked about the token first; a wrong, revoked or expired token, or a
registry that does not answer, saves nothing and says why. The token is stored in `credentials.json` as a browser
sign-in is, and this machine is the token's, named after this host in the registry unless `--machine-name` gives it another name.
The same token in `PROTOSTAR_TOKEN` names that one machine after the token instead, so a machine used both ways is
renamed by each; the sign-in line of `setup` and `auth status` says so when it happens. Give the same `--machine-name`
both ways to keep one name. When the browser sign-in starts on a machine
with no display, or in an SSH session, it prints the two commands of this route on one line.
See [Remote machines](../get-started/authenticate.md#remote-machines).

A browser sign-in signs in twice in the same browser visit, with nothing
more to click: once for the registry's HTTP API, and once with `resource=<registry>/mcp` for
[`protostar mcp`](#protostar-mcp), because the registry accepts a token issued for `/mcp` there and nowhere else. Both
are kept in `credentials.json`, and each is renewed with its own refresh token (the one for `/mcp` with the resource
named again). If the second one does not come back, the sign-in still succeeds, and `protostar mcp` serves its local
tools until you sign in again.

After a browser sign-in, a registry that has the [administration API](#protostar-registry) is asked whether your account
administers it. The first account made on a new registry does, so the first person to sign in is told so, with what to do
next:

```console
$ protostar auth login --registry https://registry.example.com
✓ Signed in to https://registry.example.com as ada.
You are this registry's administrator. Next:
  invite someone:      protostar registry invites create
  see who has joined:  protostar registry accounts
  everything else:     protostar registry --help
```

`setup` says the same under its sign-in step. Everyone else, and a registry too old to say, is told nothing about it.

#### A certificate no authority signed {#certificates}

A registry on a home network often has a certificate that no authority signed. When that is the only thing wrong with
it, `setup` and `auth login` show the fingerprint of its key and ask, with no as the default:

```console
$ protostar setup --registry https://192.168.1.50:7443
No authority this machine trusts signed the certificate of https://192.168.1.50:7443.
That is normal for a registry on a home network. Its key's fingerprint is:

  sha256/y4kFlAouTnVTZ5ktTzkCed73R5HrC08Lz7hIGl111Do=

Compare it with the one the server printed. If they differ, something else is answering: say no.
Your browser still warns at sign-in, because it does its own check. That is expected.
? Is it the same? Yes trusts this key for https://192.168.1.50:7443 from now on. [y/n] (n):
```

A yes is remembered for that registry alone: its scheme, host and port. Every command and hook then uses it, with nothing
to install and no `SSL_CERT_DIR`. The check is made before anything is sent.

- **A certificate renewed with the same key** is accepted without asking.
- **Another key** is refused by every command, and never asked about. If you changed it yourself, get the new fingerprint
  from the server, then run `setup` with `--trust-certificate`.
- **Another name, an expired certificate, or any other fault** is refused, whatever key is remembered.
- **With no one to ask** (no terminal, `--json`, `CI`, `--no-input`), and with `--yes`, nothing is trusted unless
  `--trust-certificate` gives the fingerprint.
- **Not used for anything else:** not GitHub, not telemetry (the [registry's relay](configuration.md#the-registrys-relay)
  included), and a redirect from such a registry is not followed.

A server that does not print its fingerprint has it in its certificate file. Run this on the server:

```bash
echo "sha256/$(openssl x509 -in tls.crt -pubkey -noout | openssl pkey -pubin -outform der | openssl dgst -sha256 -binary | base64)"
```

### `protostar auth status`

Show whether you are signed in to the registry, and where that registry came from
(`--registry`, `PROTOSTAR_REGISTRY_URL`, the saved default, or the built-in default).

With `PROTOSTAR_TOKEN` set, or a machine signed in with `auth login --token`, it names the access token in use, when it
expires and whether it is read-only, or says why the registry does not accept it. The token's value is never printed.

When the credentials file cannot be read, it says so, names the file, rather than report you signed out.

It exits `0` only when the registry accepted the sign-in. Not signed in, a sign-in or access token the registry refused,
a registry that did not answer, and a credentials file that cannot be read all exit `1`, so a script can test a sign-in
with `protostar auth status >/dev/null`. `--json` prints one object with the sign-in, named as in
[`protostar status --json`](#protostar-status); see [JSON output](json-output.md#auth-status).

When the registry's certificate is trusted by [its key](#certificates), a last line gives the fingerprint and the day it was
trusted.

### `protostar auth forget-certificate`

Forget the key trusted for the registry (`--registry`, or the one in use). From then on its certificate is checked as any
website's, and `setup` asks about it again. The sign-in is kept, and so is the key after `auth logout`. It works offline, and
exits `0` also when no key was remembered. `--json` prints one object; see
[JSON output](json-output.md#auth-forget-certificate).

### `protostar auth logout`

Remove the stored session for the registry, a stored access token included, and the
[administrator's sign-in](#the-administrators-sign-in) kept beside it. The saved default registry is kept. A
removed access token still works elsewhere until it expires or is revoked. `--json` prints one object; see
[JSON output](json-output.md#auth-login-and-auth-logout).

### `protostar auth token create`

Create an access token for a machine without a browser, such as a remote machine or a container. The value is printed
alone on standard output, this once; everything about it goes to standard error, so
`$(protostar auth token create --name ci)` is the value. Standard error also has the `auth login --registry URL --token
VALUE` command that signs another machine in with it, ready to paste, the one other place the value is shown. In a
container, set [`PROTOSTAR_TOKEN`](configuration.md#access-tokens) to it instead.

| Option | Description |
|---|---|
| `--name <NAME>` | Required. Letters, digits, `.`, `_` and `-`, at most 64. Everything that uses the token reports as one machine with this name. Only one working token can have a name. |
| `--read-only` | A token that can pull but never change anything: the registry refuses every write with it. |
| `--expires <TIME>` | How long it works, such as `30d`, `12h` or `45m` (default `90d`, at most `365d`). There are no tokens that never expire. |
| `--registry <URL>` | The registry to create it in. |
| `--json` | Print one object on standard output, the value included, and nothing on standard error. See [JSON output](json-output.md#auth-token). |

A new token with the name of a revoked or expired one is the same machine.

### `protostar auth token list`

List your access tokens: name, access, when each was created and when it expires. Revoked ones are left out, expired
ones are not. `--json` prints an array of objects with `id`, `name`, `readOnly`, `machineId`, `createdAt` and
`expiresAt`. Never their values.

### `protostar auth token revoke`

`protostar auth token revoke NAME` stops a token working, from its next request on. `--json` prints the token revoked
as one object; see [JSON output](json-output.md#auth-token).

The three `auth token` commands need a browser sign-in: they refuse to run while `PROTOSTAR_TOKEN` is set or the machine
is signed in with an access token, and the registry refuses them with any access token.

See [Authenticate to a registry](../get-started/authenticate.md).

## `protostar registry`

Administer the registry you are signed in to: who you are on it, invites, accounts, administrators and recovery links. It
needs a registry with the administration API (capability `administration`, the first release after 0.23.0); an older one is refused with
"This registry is too old for administering it from protostar. Update the registry." and nothing is sent.

The first account made on a new registry is its administrator (registry ADR 0020), so whoever connects first, with
`protostar setup` or `auth login`, can administer it at once. Bare `protostar registry` is `registry status`. Every command
takes `--registry <URL>` and `--json` ([JSON output](json-output.md#registry)).

### The administrator's sign-in

Every command but `registry status` needs the **administrator's sign-in**: a browser sign-in of its own, asking the
registry for the right to administer (the scope `registry:admin`, registry ADR 0021). The first such command on a machine
opens your browser for it (the registry's own sign-in in that browser usually lets it through with nothing to click), or
`protostar auth login --admin` makes it beforehand, which is the way on a machine with no browser (`--no-browser`). It is
kept in `credentials.json` beside your everyday sign-in, with the same protections, and is used only by these commands:
`sync`, the hooks, `protostar mcp` and everything else keep the everyday sign-in, which cannot administer. `auth logout`
removes both. A new `auth login` drops it, since it may be another account.

With `--json`, or where nothing may be asked (`--no-input`, `CI`), no browser is opened: a command that needs the sign-in
and has none kept fails with `admin_sign_in_needed`, and says to run `protostar auth login --admin`. An access token never
administers, from `PROTOSTAR_TOKEN` or `auth login --token`.

When your account is not an administrator's, the sign-in is refused and nothing is kept: "Your account is not an
administrator of REGISTRY". When it stops being one, the next command says the same and drops the kept sign-in.

### `protostar registry status`

Who you are signed in as, when you joined, and whether you administer the registry, with what to do next if you do and
whether this machine keeps the administrator's sign-in. It asks with your everyday sign-in, an access token included.
`registry whoami` is the same.

### `protostar registry invites create`

Make an invite: a link that lets one person make an account, within 7 days. `--admin` makes it an administrator's
account. The link is printed alone on standard output, this once; everything about it goes to standard error. It is a
secret that signs someone up: send it only to the person it is for, by a private channel. protostar writes it nowhere
else, not to a log, a span or a file, and the registry keeps only a hash of it.

### `protostar registry invites list`

The invites that can still be used and those of the last 30 days that cannot, newest first: the start of each one's id,
whether it is for an administrator, its state (`open`, `used by NAME`, `revoked`, `expired`), who made it and when it
expires. Never a link. The same as `protostar registry invites`.

### `protostar registry invites revoke <ID>`

Revoke an open invite by its id, or enough of its start to name one, as `invites list` shows it. Its link stops working.
One already used or revoked is `invite_over`.

### `protostar registry accounts list`

Every account, oldest first: its name, GitHub login, whether it administers the registry, and when it joined. A closed
account says so after its name. The same as `protostar registry accounts`. `--json` has each one's `id`, and `closedAt` for
a closed one.

### `protostar registry accounts close <ACCOUNT>` and `accounts reopen <ACCOUNT>`

Close an account when somebody leaves: every browser sign-in, access token, client sign-in and MCP client it has stops at
once, and nothing signs in to it again, by passkey, password, GitHub, recovery code or recovery link. Closing is not a
delete: its skills, sessions, memory and agents stay, and `accounts reopen` opens the same account again, for its person
to sign in as before. `ACCOUNT` is named as for `admins add`. The registry's last open administrator cannot be closed
(`last_administrator`): make someone else one first. A closed account is not among `protostar registry admins`, and a
recovery link for it is refused (`account_closed`). A registry older than closing accounts is `registry_incompatible`, and
nothing is sent.

### `protostar registry admins add <ACCOUNT>` and `admins remove <ACCOUNT>`

Make an account an administrator, or take that away, from its next request on, yours included. `ACCOUNT` is its name,
its GitHub login, its id, or the start of its id; a name two accounts have is refused with both ids (`ambiguous`). A
registry always keeps one administrator: removing the last is refused, and says to make someone else one first.
`protostar registry admins` lists the administrators.

### `protostar registry recovery-link <ACCOUNT>`

Make a link that signs in to someone's account once, within 24 hours, and asks them for a new passkey or password: for a
person who lost theirs. `--sign-out-everywhere` also ends every sign-in and access token the account has. The link is
printed alone on standard output, this once, and is a secret that opens their account: give it only to them. A newer
link replaces it. A registry that offers neither passkeys nor a password (GitHub only) makes none
(`recovery_not_offered`): GitHub recovers those accounts.

See [Administer your registry](../guides/administer-your-registry.md).

## `protostar capture`

:::note Invoked by hooks, not by you
`capture` is called automatically by the [hooks](../get-started/connect-your-harness.md)
protostar installs in your harness. It is hidden from `--help` for that reason and
is documented here only for completeness. You should not need to run it by hand.
:::

When Claude Code uses one of your skills, `capture` backs that skill up to the
registry if it changed since its last backup, the same way
[`skills push`](#protostar-skills-push-name) does for one skill. An unchanged skill
costs no network call. Plugin skills (`plugin:name`) are not backed up. When the
registry refuses the backup because the skill also changed there, the refusal is
logged once and remembered: later uses of the same content are not sent again, and
`skills list` shows the skill as changed here and in the registry.

On `Stop` (after each reply) and `SessionEnd`, `capture` starts a background
`protostar sessions push` for that session and returns at once, without waiting for
the upload. The same background push then backs up the memory of the session's
project (its own folder and its main worktree's), sending only files that changed. A `Stop` push is skipped when the session's last push started less
than 30 seconds ago; `SessionEnd` always pushes. The `SessionEnd` push also tells the
registry that the session ended, on the last chunk
it sends of the session and of each subagent, so the registry compacts their storage
straight away. When nothing new is left to send there is no chunk to carry it, so the
push tells the registry with one small request
instead; when another push of the session is still running, the `SessionEnd` push
leaves a mark and that push tells the registry once it finishes. The hook itself does not ask the
registry: the background push does. Every push sends chunks as zstd. Only one push of a transcript
runs at a time. A background push that fails (registry unreachable, not signed in)
marks its session in the local ledger; the next background push of any session
that reaches the registry also sends up to three marked sessions, oldest failure
first, and clears each mark once that session is fully backed up. Sessions that
were never backed up but never failed are left to `protostar sessions push`.
`SessionEnd` also compares your custom agents (personal ones, and the session
folder's project's) with what was last backed up, without contacting the registry.
When one changed, it starts a background `protostar agents push` for them; when none
did, nothing more happens. In the same way it compares this machine's Claude Code
setup with the one last backed up (a fingerprint kept in `~/.protostar/config-ledger.json`
by every `configs push` that reached the registry) and, only when it changed, starts a
background `protostar configs push`. A cluster never filters it: the snapshot is this
machine's own record, like its sessions. A folder the registry places in a project only
later is not noticed by the hook; the next `configs push` sends it. Other hook events
are acknowledged and ignored for now.

The hook never blocks or fails your session: it gives up after 15 seconds,
counted from when it starts reading the event from the harness, and always exits
`0`. A harness that never finishes sending the event gets a logged line saying so
and nothing backed up. It writes one line to the session transcript, and problems you
may need to act on (not signed in, registry unreachable, skill refused, a skill
backed up into a different project than it last synced in) are also appended to
`~/.protostar/capture.log`, by the hook or by the background push.

Each skill backup and each background push also appends one JSON line to
`~/.protostar/capture-records.jsonl`, which [`status`](#protostar-status) reads:
when it finished (`at`), the `kind` (`skills`, `sessions`, `memory`, `agents`, `configuration`), whether it
worked (`ok`), the `registry`, how many `items` it handled, the session `bytes`
sent, and for a failure the `reason` (`notSignedIn`, `sessionExpired`,
`registryUnreachable`, `refused`, `other`) and the `error` message. A skill backup
that worked but filed a copy in a project other than the one it last synced in
(after a `projects unlink`) also carries a `note`, the hook's line, which `status`
shows under the **Skills** row. An agent push fails when it meets a refusal for
the first time; a copy refused earlier and not sent again until it changes (a
stale edit, a same-name duplicate, a `name:` edit waiting for `agents rename`) does
not fail a later push that backed something else up, which is recorded as a
success with a `note` naming the copies still not backed up. Records hold no
transcript or memory content. A run that tried nothing (a throttled `Stop`, a
project with no memory, an ignored event) writes none. Writing a record is best
effort and takes no lock; at 256 KiB the file is renamed to
`capture-records.1.jsonl`, replacing the previous one, so the two stay under about
512 KiB.

| Option | Description |
|---|---|
| `--hook <EVENT>` | The harness event that triggered capture (e.g. `PostToolUse`, `SessionStart`). |
