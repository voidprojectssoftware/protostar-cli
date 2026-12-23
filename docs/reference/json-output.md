---
sidebar_position: 4
title: JSON output for agents and scripts
---

# JSON output for agents and scripts

The `protostar sessions` commands, `protostar skills list`, `show`, `push`, `create`, `edit`, `pull`, `rename`, `dismiss` and `delete`, `protostar agents list`, `show`, `push`, `create`, `edit`, `pull`, `rename`, `dismiss` and `delete`, `protostar memories list`, `show`, `push`, `create`, `edit`, `move`, `pull` and `delete`, `protostar clusters list`, `show`, `create`, `rename`, `add`, `remove` and `delete`, `protostar configs push`, `create`, `edit`, `rename`, `pull` and `delete`, `protostar machines` and `machines rename`, `protostar projects link` and `unlink`,
`protostar setup`, `protostar sync`, `protostar search`, `protostar status`, `protostar auth status`, `auth login`, `auth logout`, `auth forget-certificate`, `auth token create`, `list` and `revoke`, `protostar registry` (with `invites`, `accounts`, `admins` and `recovery-link`), `protostar install`, `uninstall` and `install-hooks`, `protostar update`, `protostar changelog` and `protostar telemetry` (with `endpoint`, `off`, `on` and `test`) take `--json`. With it
they print structured records instead of tables, so a coding agent or a script can
act on the result without parsing text meant for people. `protostar mcp` returns
the same records to agents as [MCP tools](#the-mcp-tools). This page is the
contract: what goes where, the field names and types, the error codes and the exit
codes. The output without `--json` is unchanged.

| Command | Standard output with `--json` |
|---|---|
| `protostar sessions list` | One JSON array of [session records](#sessions-list). |
| `protostar sessions status` | One JSON array of [transcript records](#sessions-status). |
| `protostar sessions push` | One JSON array of [backup records](#sessions-push). |
| `protostar sessions show` | [JSON Lines](#sessions-show): a session record, then one record per message, one per line, as the session downloads. |
| `protostar sessions delete` | One JSON object, the [session deleted](#deletes). |
| `protostar skills list` | One JSON array of [skill records](#skills-list-and-agents-list). |
| `protostar agents list` | One JSON array of [agent records](#skills-list-and-agents-list). |
| `protostar skills show` | One JSON object, the [skill](#skills-show-and-agents-show). |
| `protostar agents show` | One JSON object, the [agent](#skills-show-and-agents-show). |
| `protostar memories list` | One JSON array of [memory file records](#memories-list). |
| `protostar memories show` | One JSON object, the [memory file](#memories-show). |
| `protostar projects list` | One JSON array of [project records](#projects-list-and-projects-rename). |
| `protostar projects rename` | One JSON object, the [rename](#projects-list-and-projects-rename). |
| `protostar projects link`, `projects unlink` | One JSON object, the [change](#projects-link-and-projects-unlink). |
| `protostar clusters list` | One JSON array of [cluster records](#cluster-list-and-cluster-show). |
| `protostar clusters show` | One JSON object, the [cluster](#cluster-list-and-cluster-show). |
| `protostar machines` | One JSON array of [machine records](#machines). |
| `protostar machines rename` | One JSON object, the [rename](#machines-rename). |
| `protostar clusters create`, `rename`, `add`, `remove` | One JSON object, the [cluster or what changed in it](#cluster-changes). |
| `protostar search` | One JSON array of [search hits](#search). |
| `protostar skills push` | One JSON array of [skill push records](#skills-push-and-agents-push). |
| `protostar agents push` | One JSON array of [agent push records](#skills-push-and-agents-push). |
| `protostar memories push` | One JSON array of [memory folder records](#memories-push). |
| `protostar memories create`, `edit`, `move` | One JSON object, [the file as stored](#memory-changes). |
| `protostar skills create`, `edit`, `rename`; `agents` the same | One JSON object, [what changed](#skill-and-agent-changes). |
| `protostar skills pull`, `dismiss`; `agents` the same | One JSON array of [pull records](#skill-and-agent-changes). |
| `protostar memories pull` | One JSON array of [pulled checkout records](#memory-changes). |
| `protostar configs push`, `create`, `edit`, `rename`, `pull` | One JSON object, [what was stored or written](#config-changes). |
| `protostar setup` | One JSON object, the [setup](#setup). |
| `protostar sync` | One JSON object, the [sync](#sync). |
| `protostar status` | One JSON object; see [`protostar status`](commands.md#protostar-status) and [below](#status). |
| `protostar auth status` | One JSON object, the [sign-in](#auth-status). |
| `protostar auth login`, `auth logout` | One JSON object, the [sign-in or sign-out](#auth-login-and-auth-logout). |
| `protostar auth token create`, `auth token revoke` | One JSON object, the [access token](#auth-token). |
| `protostar registry status` | One JSON object, [who you are](#registry). |
| `protostar registry invites list`, `accounts list`, `admins list` | One JSON array of [invite or account records](#registry). |
| `protostar registry invites create`, `invites revoke`, `accounts close`, `accounts reopen`, `admins add`, `admins remove`, `recovery-link` | One JSON object, [the invite, account or link](#registry). |
| `protostar install`, `uninstall` | One JSON object, what was [installed or removed](#install-and-uninstall). |
| `protostar install-hooks` | One JSON object, the [hooks in each harness](#install-hooks). |
| `protostar update` | One JSON object, the [update](#update). |
| `protostar changelog` | One JSON object, the [release notes](#changelog). |
| `protostar telemetry`, `telemetry endpoint`, `telemetry off`, `telemetry on` | One JSON object; see [`protostar telemetry`](commands.md#protostar-telemetry). |
| `protostar telemetry test` | One JSON object; see [`protostar telemetry test`](commands.md#protostar-telemetry-test). |
| `protostar skills delete`, `agents delete`, `clusters delete`, `configs delete`, `memories delete` | One JSON object, what was [deleted](#deletes). |

## The rules

- **Every outcome is exactly one JSON value on standard output.** Success is the
  command's documented shape, in the table above. A failure is the
  [error object](#errors), whatever went wrong: a refused command line (exit `2`),
  a sign-in that cannot be used, a registry that did not answer. A command whose
  documented object records a failure itself (`setup`, `sync`, `status`,
  `auth status`, `update`) prints that object, and a list that failed prints the
  error object with what this machine holds ([A list that failed](#a-list-that-failed)).
  So a script parses standard output once and branches on `.error.code`; there is
  no empty output to handle. The one exception is `sessions show`, which prints
  one record per line as the session downloads, and stops where it failed.
- **Standard output holds data and nothing else.** There are no colour codes,
  table borders, progress lines or messages on it, so it can be piped straight
  into `jq` or a JSON parser. Each command prints its result on one line.
- **Standard error is empty.** The error object is on standard output only, so a
  script that reads both, or merges them, meets it once. Anything else a command has
  to say is left out under `--json`. Until cli#337 standard error held the error
  object too, on one line, and a command whose own object records a failure (`setup`,
  `sync`, `update`, the pushes) added it there.
- **Nothing is asked.** `--json` never waits for an answer; a command that would ask
  takes `--yes` instead, as the [deletes](#deletes) and `update --version` do. To stop
  every other command from asking too, pass `--no-input` or set `CI=true` or
  `PROTOSTAR_NO_INPUT=1`; an access token in `PROTOSTAR_TOKEN` does the same (see
  [Configuration](configuration.md)).
- **Names are camelCase. Absent values are left out**, never written as `null`.
  Enum values are camelCase strings (`neverBackedUp`, `upToDate`). Sizes are
  bytes, as integers. Times are ISO 8601 with an offset
  (`2026-11-19T10:00:00+00:00`).
- **A list that failed is never an array.** See [A list that failed](#a-list-that-failed).
- **Check the exit code first.** See [In a script](#in-a-script).
- **Fields may be added** in later versions. Read the fields you need and ignore
  the rest. A field is not removed or renamed without a major version.

## In a script {#in-a-script}

A command's output has one shape when it worked and another when it did not: a list is an array on success and the
[error object](#a-list-that-failed) on failure, and `setup` and `sync` print their own object either way, with
`ok: false` and, for `setup`, `error`. So branch on the exit code first, then read `.error.code` when it is not `0`:

```bash
if out=$(protostar skills list --json); then
  jq -r '.[].name' <<<"$out"
else
  echo "protostar failed: $(jq -r '.error.code // "see the steps"' <<<"$out")" >&2
fi
```

One `jq` filter that reads both shapes, for a pipeline with no `if`:

```bash
protostar skills list --json | jq -r 'if type == "array" then .[].name else "error: \(.error.code)" end'
```

`setup --json` is an object either way. Its `error` is there only when `ok` is `false`:

```bash
protostar setup --yes --json | jq -r 'if .ok then "set up" else .error.code end'
```

## Ids

A session or subagent has two names, and a record gives each its own field.

`id` is the id the registry gave the transcript (registry ADR 0009). It stays the
same when the session is backed up from another machine or its folder moves to
another project, and it is never reused. A record only has it when the registry
gave it: a transcript on this machine that the registry does not hold, and a
`sessions status` or `sessions push` record, have none.

`key` is the harness's own key for the transcript. For Claude Code that is the
session id (a UUID, the transcript's file name), and for a subagent
`<session id>.agent-<agent id>`. The harness writes it and the registry stores it
as given, so it is the same on every machine, and it is what the table's Key column
shows the first 8 characters of. `harness` beside it completes it; where a command
takes a key, `--harness` narrows it if two harnesses ever do share one.

`sessions show` and `sessions delete` take either. Since a Claude Code key is a
UUID too, a whole UUID is tried as the registry's id first, and as a key when it
is no transcript's id. The start of a key also works.

Before `transcript-ids`, `id` was the key and there was no registry id. A script
that read `id` as the key now reads `key`.

## `sessions list`

One record per session, newest activity first. Each is the registry's record of
the session, `id` first.

| Field | Type | Meaning |
|---|---|---|
| `id` | string (UUID) | The registry's [id](#ids) for the session. Absent for a session the registry does not hold. |
| `harness` | string | The harness that wrote it, for example `claude-code`. |
| `key` | string | The harness's [key](#ids) for the session. |
| `kind` | string | `session`. |
| `title` | string | The harness's title, or the first prompt when it has none. |
| `firstPrompt` | string | The first prompt, shortened to 200 characters. |
| `projectId` | string (UUID) | The project, the same on every machine. |
| `project` | string | The project's name, for example `github.com/example/demo-app`. |
| `projectSubpath` | string | The folder within the repo, when the session ran in a subfolder. |
| `workingDirectory` | string | The folder it ran in, on the machine it ran on. |
| `gitBranch` | string | The branch it was on. |
| `machineId` | string (UUID) | The machine it came from. |
| `machineName` | string | That machine's name. |
| `sourcePath` | string | The transcript file on that machine. |
| `startedAt`, `lastActivityAt` | time | Its first and latest timestamps. |
| `userMessages`, `assistantMessages` | integer | Prompts typed and replies. |
| `length` | integer | Bytes backed up, uncompressed. |
| `storedBytes` | integer | What those bytes take in the registry's store, compressed. |
| `subagentCount` | integer | Subagent transcripts backed up for it. |
| `provenance` | object | Where it came from, as its latest backup recorded it: a [provenance](#provenance) object, without `source`. Absent when the registry has none. |
| `pending` | object | Only for a session on this machine not fully backed up: `bytes` still to send, `inRegistry` (whether the registry holds part of it), `fromFile` (the registry has none of it, so the row was made from the file and has no title or counts), `path`, `changedAt`. |

When the registry cannot be asked (not signed in, unreachable), this machine's
pending sessions are listed as a [failed list](#a-list-that-failed): the error
object, with them in `local`.

## `sessions status`

One record per transcript on this machine, sessions and subagents, most recently
changed first. As in the table, only pending transcripts (and ones the registry
holds differently) are listed unless you pass `--all`.

| Field | Type | Meaning |
|---|---|---|
| `key` | string | The transcript's [key](#ids). |
| `harness` | string | The harness. |
| `kind` | string | `session` or `subagent`. |
| `parentKey` | string | For a subagent, the `key` of its session. |
| `path` | string | The file. |
| `state` | string | `backedUp`, `neverBackedUp`, `newContent`, `rewritten` (goes again in full), `backupFailed` (a hook's backup failed; a later hook retries), `missing`, `short` or `diverged` (the last three only with `--verify`), or `deleted` (its session was deleted from the registry, by `sessions delete` or as a backup or `--verify` found; never sent again). |
| `size` | integer | Bytes on disk. |
| `bytesBackedUp` | integer | Bytes this machine has sent. |
| `bytesPending` | integer | Bytes still to send. |
| `lastModifiedAt` | time | When the file last changed. |
| `lastBackedUpAt` | time | When the registry last accepted it. |
| `backupFailedAt` | time | When a hook's backup of its session last failed. |
| `verified` | object | Only with `--verify`: `check` (`confirmed`, `missing`, `short`, `diverged`, `deleted`), and the registry's `revision` and `length`. |

The exit code is `0` when everything is backed up and `1` while anything is
pending, as without `--json`. Pending is not an error, so it writes no error
object.

## `sessions push`

One record per transcript the push looked at. There is no progress display with
`--json`.

| Field | Type | Meaning |
|---|---|---|
| `key`, `harness`, `kind`, `parentKey`, `path` | | As in [`sessions status`](#sessions-status). |
| `result` | string | `upToDate`, `uploaded`, `partial` (time ran out), `skipped` or `failed`. |
| `bytesSent` | integer | Bytes sent by this push. |
| `bytesPending` | integer | Bytes the registry still does not have. |
| `rewritten` | boolean | The file was rewritten, so a new revision was started. |
| `message` | string | Why it was skipped or failed. |
| `verified` | object | Only with `--verify`; as in `sessions status`. |

## `sessions show`

[JSON Lines](https://jsonlines.org/): one JSON object per line. The first is the
[session record](#the-session-record); then one per message, in the order they
happened, written as the transcript downloads. A session can be
hundreds of megabytes, so it is never one giant array: read it line by line
(`jq -c 'select(.type == "prompt")'` works on it as it is). The text is redacted
by the registry: secrets appear as `[redacted:<type>]`.

Without `--full` the records are prompts, replies and tool calls (without their
input). `--full` adds each tool call's `input`, every tool result, and each
subagent's messages between a `subagentStart` and a `subagentEnd` record, right
after the result of the call that ran it.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `prompt`, `reply`, `toolCall`, `toolResult`, `subagentStart` or `subagentEnd` (or `session` for the first record). |
| `transcriptId` | string (UUID) | The registry's [id](#ids) for the transcript the message is in: the session's, or a subagent's for what ran inside it. |
| `transcriptKey` | string | That transcript's [key](#ids). |
| `harness` | string | The harness. |
| `at` | time | The message's timestamp. |
| `text` | string | For `prompt`, `reply` and `toolResult`: the text. |
| `tool` | string | For `toolCall`: the tool, for example `Bash`. |
| `toolUseId` | string | For `toolCall` and `toolResult`: the call's id, which links a result to its call. |
| `summary` | string | For `toolCall`: what it acted on, on one line (a command, path, pattern or description). |
| `input` | object | For `toolCall`, only with `--full`: the call's full input. |
| `agentType`, `description` | string | For a `toolCall` that starts a subagent, and for `subagentStart`. |
| `isError` | boolean | For `toolResult`: the tool reported an error. |
| `agentId` | string | For a `toolResult` of a call that ran a subagent (a `toolCall` that starts one): its agent id. Never on any other result, even one whose text names an agent id. |
| `linked` | boolean | For `subagentStart`: matched to the call that ran it. An unmatched subagent comes after the session's own messages. |
| `sidechain` | boolean | A subagent message written into the session's own file (older Claude Code). Only with `--full`. |

Lines of the transcript that are not part of the conversation (system notes,
summaries, titles, the model's thinking, and types protostar does not know) are
skipped.

If the download fails part way, the records already printed stand and a
`registry_unreachable` error object follows as the last line, with exit code `1`.

### The session record

The first line, `type` `session`, describes the session and the skills and custom agents it used.
It comes before the first message (once the download has started), so read it
with `head -n 1`, or skip it with `select(.type != "session")`.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `session`. |
| `transcriptId`, `transcriptKey`, `harness` | string | As in the message records. |
| `session` | object | The [`sessions list` record](#sessions-list) of the session. |
| `skills` | array | The skills it used, its subagents' included, earliest first used first. Absent when the request for them failed. Empty when it used none. |
| `agents` | array | Your custom agents it delegated to, its subagents' included, earliest first used first. Never a built-in or plugin agent type. Absent when the request for them failed. Empty when it used none of yours. |

Each skill has the fields `get_session_skills` gives (see [The MCP tools](#the-mcp-tools)):
`name` (a plugin's skill as `plugin:skill`), `uses`, `firstUsedAt`, `lastUsedAt`,
`skillId` and `version` when it matched one of your registry skills,
`versionInferred` (`true` when `version` is present: it is inferred from when
versions were pushed), `deleted` (since deleted from the registry) and
`currentName` (the skill's name now, which differs from `name` once it was
renamed; absent when it matched none). It adds:

| Field | Type | Meaning |
|---|---|---|
| `installedHere` | boolean | A skill of its current name (`currentName`, else `name`) is installed on this machine: a personal skill, or a project skill of the folder the command ran in when that folder is the session's project. Absent for a plugin's skill, which is not looked for, and when the skills on this machine (or the folder's project) could not be read. |

Each agent has the registry's fields: `name`, `uses`, `firstUsedAt`,
`lastUsedAt`, `agentId` (absent once deleted), `projectId` (absent for a
personal agent), `version` with `versionInferred: true` (the newest version
pushed by the time the session ended; absent when none was), `deleted` and
`currentName` (the agent's name now, which differs from `name` once it was
renamed; absent once deleted). A name another
agent took over after the session reads as `deleted: true`, never as that agent.

## `memories list`

One record per memory file, by project name and then path, followed by one per memory
folder on this machine that was skipped. `type` tells them apart.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `file`, or `skippedFolder` for a folder that could not be matched to a project of its own. |
| `id` | string (UUID) | The file's id in the registry, which never changes and which `memories show --id` takes. Absent for a file only on this machine. |
| `projectId` | string (UUID) | The project. Absent when the registry has no such project yet or was not asked. |
| `project` | string | The project's name, or its folder's name when the registry was not asked. |
| `path` | string | The file's path in the project's memory folder, which `memories show` takes. |
| `versions` | integer | How many versions the registry keeps, numbered from 1, or after the erased ones for a file created again after an erase. Absent when it has none of the file or was not asked. |
| `updatedAt` | time | When the registry last recorded a change to the file on any machine. Absent as for `versions`. |
| `writtenAt` | time | When the file's newest version was written: on the machine that sent it, when the registry lists `memory-written-at` and that machine said so, else when the registry received it. A pull never moves it, as it moves `updatedAt`. Absent as for `versions`, and from a registry that does not say. |
| `deletedAt` | time | When the file was deleted from the registry for every machine (`memories delete`). Absent while it is not. Such a file is listed only while this machine has a copy. |
| `erased` | boolean | `true` when every version was erased (`memories delete --all-versions`), else absent. |
| `copies` | array | One object per machine and checkout: see below. |
| `kind` | string | Only for `skippedFolder`: `unknown` when the folder's project could not be found (a recorded checkout that is gone, or any unplaced folder from a registry without stand-ins), `shared` for a worktree's folder whose checkout's memory is backed up from its main worktree's folder, so nothing in it is lost. |
| `folder`, `reason` | string | Only for `skippedFolder`: the harness's name for the folder, and why it was skipped. |

Each copy has:

| Field | Type | Meaning |
|---|---|---|
| `machineId` | string (UUID) | The machine. |
| `machineName` | string | Its name. Absent once it is no longer registered. |
| `thisMachine` | boolean | `true` for the machine the command ran on, else absent. |
| `folder` | string | The checkout on that machine. |
| `version` | integer | The version it last sent, or for a file on this machine last synced. Absent when it never was. |
| `deletedAt` | time | When the registry was told the file was deleted there. Absent while it is present. |
| `state` | string | Only for a file on this machine: `backedUp`, `new`, `changed`, `deletedHere` (and the registry not told yet), `tooLarge`, `conflictCopy`, `missing` (synced once, but the registry does not hold that version), or `movedAway` (moved to another project while changed here, so kept and not backed up). |

When the registry cannot be asked, this machine's files are listed as a
[failed list](#a-list-that-failed): the error object, with them in `local`. A state
other than `backedUp` is not an error.

## `skills list` and `agents list` {#skills-list-and-agents-list}

One record per skill or agent, in the order of the table. A record compared with the
registry carries `state` and the versions. A record read from this machine alone,
with `--local` or because the registry could not be asked, has neither.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `skill` or `agent`. |
| `name` | string | The skill's or agent's name, which the other commands take. |
| `id` | string (UUID) | The registry's id for it (registry ADR 0009), which `--id` takes and a rename or a move to another project keeps. Absent when it is not in the registry, or the registry was not asked. |
| `harness` | string | The harness the copy here belongs to. Absent when the registry was not asked. |
| `scope` | string | `global` (a personal skill, as the text output calls it; the value stays for scripts) or `project` for a skill, `personal` or `project` for an agent. |
| `project` | string | The project's name, for a project item. Absent when the registry was not asked. |
| `state` | string | `upToDate`, `notInstalled`, `updateAvailable`, `localChanges`, `changedBoth`, `localOnly`, `removedInRegistry`, `conflict` or `otherProject`, as the table's This machine column says them. |
| `registryVersion` | integer | The registry's current version. Absent when it has none. |
| `localVersion` | integer | The registry version this machine last synced. Absent when unknown. |
| `path` | string | The copy on this machine: a skill's folder, an agent's file. Absent when it is not here. |
| `file` | string | Agents only: the file's path relative to the agents folder. |
| `description` | string | The description, from the registry or, when it was not asked, from the copy here. |
| `note` | string | Why it is a conflict, whose it is, or what happened to it in the registry. |
| `provenance` | object | Where the registry's current version came from: a [provenance](#provenance) object. Absent when the registry has none. |

When the registry cannot be asked, this machine's items are listed as a
[failed list](#a-list-that-failed): the error object, with them in `local`, each
record read from this machine alone.

## `skills push` and `agents push` {#skills-push-and-agents-push}

One record per skill or agent file on this machine that the push looked at, in the
order of the table. There is no progress display.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `skill` or `agent`. |
| `name` | string | The name. Absent for an agent file with no `name:` line. |
| `scope` | string | `global` or `project` for a skill, `personal` or `project` for an agent. |
| `projectId`, `project` | string | The project the registry filed a project item under. |
| `path` | string | The skill's folder or the agent's file on this machine. |
| `file` | string | Agents only: the file's path relative to the agents folder. |
| `result` | string | `created`, `unchanged`, `refused`, `skipped` (an identical one went), `conflict` (a different one of the same name went), `stale` (changed here and in the registry), `removed` (deleted or renamed in the registry), `offDefaultBranch` or `failed`. |
| `version` | integer | The registry's current version after the push; for `stale`, the registry's; for `removed`, its last. |
| `renamedTo` | string | For `removed` by a rename, the name it has now. |
| `message` | string | Why it was refused, skipped, stale, removed or failed, or a note on a success. |

When the push could not start (not signed in, a read-only access token
(`read_only_token`), no such skill), standard output is the error object, which
says why. When it ran but anything other than `created`, `unchanged`, `skipped` or
`offDefaultBranch` happened, the array is printed and its records say which. The exit
code is `1` in both cases.

## `memories push`

One record per memory folder the push looked at, then one `skippedFolder` record,
as in [`memories list`](#memories-list), per folder it could not place.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `folder`, or `skippedFolder`. |
| `folder` | string | The harness's name for the folder. |
| `directory` | string | The checkout the memory belongs to. |
| `project` | string | The registry's name for the project. Absent when nothing was sent. |
| `uploaded`, `deleted`, `upToDate` | integer | Files sent, files recorded as deleted, files that needed nothing. |
| `oversized` | array | Files too large to back up: `path` and `size`. |
| `conflicts` | array | Conflict copies a pull left here to merge by hand; never backed up. |
| `erased` | array | Files the registry refused because every version of them was erased. |
| `placed` | boolean | `true` when this push moved a folder backed up under a stand-in to `project`. |
| `error` | string | Why the folder was not (fully) backed up. |

Failures are as for [`skills push`](#skills-push-and-agents-push): the exit code is `1`
when a folder has an `error`.

## `skills` and `agents`: `create`, `edit`, `rename`, `pull` and `dismiss` {#skill-and-agent-changes}

Each works for agents as for skills: `type` is `agent` instead of `skill`. Nothing a file holds is printed.

`create` and `edit` take the file with `--from` under `--json`, since no editor is opened; without it the command line
is refused (`invalid_usage`). `create` prints the new skill as [`skills push`](#skills-push-and-agents-push) prints
one it pushed, with `notInCluster`, the cluster this machine keeps to, which a new personal skill is not added to. A
name in use, or deleted or renamed away, is `refused`. A file written but not backed up is the error, with `path`,
where it is.

`edit` prints `type`, `name`, `id`, `projectId` and `project` when known, `outcome` (`edited`, or `unchanged` when
nothing was sent), `version` (the registry's now, or the one downloaded when unchanged), `copies`, this machine's
copies brought level after the edit as [`sync`](#sync) prints a pulled skill, and `copyError` when they could not be.
A copy here with changes never pushed is `refused` with `unpushedChanges` (their paths). A changed `name:` line or a file
that cannot be read back is `invalid_argument`; a registry that moved on while you edited is `refused` with
`currentVersion`. When the edit was not sent, the error's `draft` is where it is kept.

`rename` prints `type`, `name` (the new one), `previousName`, `id`, `projectId`, `project`, `renamed` (`false` when it
already had that name), for a skill `push` (`version` of the `SKILL.md` that names it so, or `error`: then the exit code
is `1`), and `copies`: each `path`, `previousPath` when it moved, `renamed` (its name line says the new name), for an
agent `unpushedChanges`, and `note` when something was left as it was. The registry's refusal is `refused`; for an
agent, so is a copy with changes never pushed, with `unpushedChanges`.

`pull` and `dismiss` print one record per skill as [`sync`](#sync) prints a pulled one: `type`, `name`, `harness`,
`project`, `result`, `version`, `path`, `message` and `dismissed`. The exit code is the text's: `1` when a skill
failed or was a conflict. A name that matches nothing is `not_found`, and errors that stop the run are as for
[`skills list`](#skills-list-and-agents-list).

## `memories create`, `edit`, `move` and `pull` {#memory-changes}

`memories create` and `memories edit` print the file as stored. Under `--json` no editor is opened, so both need
`--from`; without it the command line is refused (`invalid_usage`).

| Field | Type | Meaning |
|---|---|---|
| `outcome` | string | `created`, `saved`, `alreadyStored` (the registry already had this content, now current), or `unchanged` (nothing changed, or a new file was left empty, so nothing was sent). |
| `path` | string | The file's path in the project's memory folder. |
| `id` | string (UUID) | The file's id, from a registry that gives it. |
| `project` | string | The registry's name for the project. |
| `version` | integer | The version stored. Absent when nothing was sent. |
| `updated` | array | This machine's copies brought level with the registry, as full paths. Absent when nothing was sent. |
| `notUpdated` | array | Copies left as they were: `file` and `reason`. The next `memories pull` brings them level. |

A copy here with changes not backed up is `refused`, with `blocked` (those copies); an edit the registry moved past,
and a create of a path the registry has, are `refused` with `version`, the registry's. Content that cannot be read or is
too large is `invalid_argument`. `not_found` and `ambiguous_project` are as for [`memories show`](#memories-show). When
the content was not stored, the error's `draft` is where it is kept.

`memories move` prints `outcome` (`moved` or `merged`), `id` (the file's id now: after a merge, the file it went into),
`projectId`, `project` and `path` where it is now, `from` (`projectId`, `project`, `path`) where it was, and, after a
merge, `mergedFrom`, the id moved, which now reads that file. A path the project already has is `refused`, with
`takenBy`, the id of the file there; give `--merge` or `--path`. A file or project the registry does not know is
`refused`.

`memories pull` prints a record per checkout it wrote to, as [`sync`](#sync) prints a pulled memory folder (`type`
`folder`, `project`, `directory`, `written`, `updated`, `upToDate`, `notes`, `error`), then one `notHere` record per
project with memory and no checkout here: `projectId`, `project` and `files`. Failures are as for
[`memories push`](#memories-push): the exit code is `1` when a checkout has an `error`.

## `sync`

One object, printed when the sync has run its steps. A sync that stopped before them
(not signed in, the registry unreachable, no harness, the cluster unusable) prints
the error object instead, on both outputs.

| Field | Type | Meaning |
|---|---|---|
| `ok` | boolean | Nothing failed, nothing was refused, and nothing needs a decision: exit code `0`. |
| `registry` | string | The registry synced with. |
| `pullOnly` | boolean | `true` when the access token in use is read-only, so nothing was pushed. |
| `cluster` | string | The cluster the sync kept to; absent when it synced everything. |
| `forgotCluster` | string | The cluster `--all` made this machine forget. |
| `steps` | array | `checkouts` when sync ran in a folder that is not a checkout and found checkouts below it (`found`: `project` and `directory` of each, as in [`setup`](#setup)), then `skills`, `agents` and `memory`, in that order, then `clusterConfiguration` when the cluster carries one, then `configuration`, the backup of this machine's setup; see below. |
| `decisions` | array | What only you can settle: a pull record of each skill and agent (`changedBoth`, `localChanges`, `removedInRegistry`, `conflict`), and for memory `{"type":"memoryConflict","directory":...,"copy":...}`, the copy to merge and delete. For the cluster's configuration, `{"type":"configurationNotApplied","configuration":...,"changes":N}` when it would change this machine and `--yes` was not given, and `{"type":"configurationConflict","configuration":...,"entries":N}` for entries changed both here and in it (`protostar configs pull NAME --force` settles them). |
| `kept` | array | With a read-only access token: a pull record of each skill and agent with local changes, kept as they are. Not a decision. |
| `notBackedUp` | array | Skills and agents the push refused, one sentence each. |
| `new` | array | The skills and agents another machine added since this machine last synced (empty on its first sync): `type` (`skill`, `agent`), `name`, `project` (`null` for a personal one), `machine` (the one that pushed it; `null` when the registry does not say), `version` (the registry version a pull would install), `declined` (`true` when the item was left in the registry because you said no to that version on an earlier sync: with `--json` nothing is asked, so what was not declined before is installed, and its `pulled` records say how that went) and `declinedBefore` (`true` for the same items: the no came from an earlier run, kept in `~/.protostar/declined.json`, and stands until the registry has a later version or `skills pull NAME` or `agents pull NAME` installs it). |

The `clusterConfiguration` step has `step`, `outcome`, `skip` (`declined` never appears with `--json`, which asks nothing; `noClaudeCommand` when the only entries left need Claude Code's `claude` command, which is not a failure), `configuration` (its name), `version` (the one planned), `written` (the keys applied here) and `problems` when it could not be planned. With `--json` nothing is previewed or asked: `--yes` applies, and without it nothing is written.

The `configuration` step has `step`, `outcome` (`done` for a new version, `alreadyDone`, `skipped`, `failed`), `skip`
when skipped (`noHarness`, `readOnlyToken`; in `setup`, also `noTerminal`, and `noClaudeCommand` when the only entries of `--settings-from` left need Claude Code's `claude` command), `snapshot` when it ran (`machine`, `version`, `created`
for a new version, `sent`, `unchanged` when the setup matched its last backup and nothing was asked of the registry,
`entries`, `heldBack`, a count of values kept on this machine) and `problems` when it could not be backed up.

Each step has `step`, `outcome` (`done`, `alreadyDone`, `needsDecision`, `skipped`,
`failed`), `skip` when skipped (`noHarness`), `pushed` (the
records of [`skills push`](#skills-push-and-agents-push), `agents push` or
[`memories push`](#memories-push); absent when nothing was pushed), `pulled` and
`problems` (why the push or pull could not run, as sentences). A pulled skill or
agent has `type`, `name`, `harness`, `project`, `result` (`installed`, `updated`,
`upToDate`, `localChanges`, `changedBoth`, `removedInRegistry`, `followedRename`,
`conflict`, `otherProject`, `offDefaultBranch`, `failed`), `version`, `path`,
`message` and `dismissed`. A pulled memory folder has `type` (`folder`), `project`,
`directory`, `written`, `updated`, `upToDate`, `notes` (`path`, `kind`, `machines`,
`detail`) and `error`.

The exit code is `0` when `ok`, otherwise `1`. A step that failed or something not
backed up is in the steps; there is no separate error object. Until cli#337 the error
object `incomplete` followed on standard error.

## `setup`

One object, printed when setup has run its steps. An invalid registry URL prints the error object `invalid_registry`
instead, on both outputs. Nothing is asked, so setup goes ahead only with `--yes`, which also backs up the sessions,
applies the cluster's configuration and writes the settings `--settings-from` names. Without `--yes`, setup signs in,
puts its plan in the object and writes nothing else: `ok` is `false`, `steps` holds the sign-in alone, `error.code` is
`needs_yes`, and the exit code is `1` (cli#352; until then it went ahead). A plan with nothing to write goes ahead
without `--yes`. Another machine's settings are applied only when `--settings-from` names it.

| Field | Type | Meaning |
|---|---|---|
| `ok` | boolean | No step failed and there was a harness to set up: exit code `0`. |
| `registry` | string | The registry set up with. |
| `steps` | array | One record per step, in the order they ran; see below. |
| `decisions`, `kept`, `new` | array | As in [`sync`](#sync). |
| `error` | object | Only when `ok` is `false`: `code` and `message`, as in the [error object](#errors). The sign-in's code when it failed (`invalid_token`, `registry_unreachable`, `registry_incompatible`, `session_expired`, `not_signed_in`, `access_token_in_use` for `--token` while `PROTOSTAR_TOKEN` is set), otherwise `needs_yes` when setup had something to write and no `--yes` (it wrote nothing after the sign-in), `incomplete` when a step failed, or `unknown_harness` when there is no harness. Until cli#346 a failed setup had no `error`. |
| `plan` | object | What setup was about to write before it wrote anything, as its plan shows it without `--json`: `writes` (each with `kind`, `skill`, `agent` or `memory`, `directory`, `project` or `null` for personal ones, `new` and `updated`), `hooks` (the settings files the capture hooks go into) and `settingsFrom` (`machine`, `version`, `changes`, and `problem` when the machine's settings could not be compared; `null` without `--settings-from`). `null` when setup stopped before it. |

Every step has `step` (`signIn`, `hooks`, `cluster`, `checkouts`, `skills`, `agents`, `memory`, `clusterConfiguration`,
`configuration`, `mcp`, `sessions`; `cluster` and `checkouts` only when there is something to say, `clusterConfiguration`
only with a cluster that carries one), `outcome` (`done`, `alreadyDone`, `needsDecision`, `skipped`, `failed`), `skip`
when it was skipped (`notSignedIn`, `registryUnreachable`, `noHarness`, `noTerminal`, `noClaudeCommand`,
`readOnlyToken`, `noCluster`, `noCheckouts`) and `message`, what the step says without `--json`, in plain words. The
`skills`, `agents`, `memory` and `clusterConfiguration` steps have the fields they have in [`sync`](#sync). The others add:

| Step | Fields |
|---|---|
| `signIn` | `login`, and `accessToken` (`name`, `readOnly`) when an access token is in use. |
| `hooks` | `harnesses`: `harness`, `change` (`added`, `updated`, `unchanged`), `settings` (the file) and `error`. |
| `cluster` | `cluster`, its name. |
| `checkouts` | `found`: `project` and `directory` of each checkout found. |
| `configuration` | `backedUp` (`version`, `created`, and `unchanged` when it matched its last backup so nothing was sent) when this machine's setup was backed up, `settingsFrom` (`machine`, `applied`) with `--settings-from`, `otherMachines` and `configurations` (names). |
| `mcp` | `command`, the command to run yourself, when `claude` was not found or failed. |
| `sessions` | `pending`: `sessions`, `transcripts` and `bytes` not backed up before the step. |

`setup --json` never offers another machine's settings: nothing is asked, so they come only with `--settings-from`.

The exit code is the one without `--json`: `1` when a step failed or there is no harness (`ok` is `false`, and the
steps say which), otherwise `0`.

## `status` {#status}

One object, described in full under [`protostar status`](commands.md#protostar-status). In `backups`, the entry whose
`kind` is `configuration` (the Setup row) says what came down onto this machine's setup as well as what went up:

| Field | Type | Meaning |
|---|---|---|
| `lastSuccessAt` | string | When this machine's setup was last backed up from here. Left out when it never was. |
| `appliedFrom` | string | The machine, or named configuration, whose settings were last applied here by `configs pull`, setup's offer or `sync`. Left out when none were. |
| `appliedFromKind` | string | `machine` or `configuration`. Left out with `appliedFrom`. |
| `appliedAt` | string | When they were applied (ISO 8601). Left out with `appliedFrom`. |

These come from this machine's config ledger alone, so `status --offline --json` has them too.

## `auth status` {#auth-status}

One object: `ok`, `registry`, `registrySource` and `signIn`, with the names and
values of [`protostar status --json`](commands.md#protostar-status): `signIn.state` is
`signedIn`, `signedOut`, `rejected` (expired, revoked, or an access token the
registry does not accept), `unreachable` or `unreadable`, with `login`, `problem` for
`unreadable`, and `accessToken` (`name`, `readOnly`, `expiresAt`, `problem`, `source`)
when an access token is in use. The exit code is `0` only for `signedIn`, otherwise `1`,
with no error object: the state is the answer. An unusable registry URL is the
error object `invalid_registry`. When the registry's certificate is trusted by
[its key](commands.md#certificates), `certificate` has that key's `fingerprint` and
`trustedAt`; it is left out otherwise. A key that changed is the error object `certificate_refused`.

## `auth forget-certificate` {#auth-forget-certificate}

One object: `registry`, `outcome` (`forgotten`, or `notRemembered` when there was no key, still exit `0`), and for
`forgotten` the `certificate` it was, as `auth status` prints it.

## `auth login` and `auth logout` {#auth-login-and-auth-logout}

`auth login --json` signs in with an access token only, given with `--token` or `--token-stdin`: the browser sign-in
needs a person, so `--json` without either is refused (`invalid_usage`, exit `2`). It prints:

| Field | Type | Meaning |
|---|---|---|
| `registry` | string | The registry signed in to. |
| `login` | string | The user the token acts as. |
| `machine` | string | This machine's name in the registry: the host's, or the one `--machine-name` gave it. |
| `accessToken` | object | `name`, `readOnly` and `expiresAt`. The value is never printed. |

A token the registry does not take, or a value that is no access token, is `invalid_token`; a registry that did not
answer, or a URL that is no registry, `registry_unreachable`; one that speaks another API major, `registry_incompatible`; one older than 0.14.0, `registry_outdated`;
`PROTOSTAR_TOKEN` set, `access_token_in_use`; a sign-in that could not be saved, `credentials_unusable`. Nothing is
saved in each case. With `--machine-name`, a rename that failed after the sign-in was saved is the error object
with that failure's code, such as `read_only_token` or `registry_unreachable`: the sign-in stays.

`auth logout --json` prints `registry`, `outcome` (`signedOut`, or `notSignedIn` when nothing was stored, still exit
`0`), `accessToken` (`true` when the sign-in removed was an access token, which works elsewhere until it expires) and
`environmentToken` (`true` when `PROTOSTAR_TOKEN` is set, so its token stays in use). A credentials file that could not
be read, or from which the sign-in could not be removed, is `credentials_unusable`.

## `auth token create` and `auth token revoke` {#auth-token}

Each prints the token as `auth token list --json` does: `id`, `name`, `readOnly`, `machineId`, `createdAt` and
`expiresAt`. `create` adds `value`, the token itself, shown this once, and `registry`; with `--json` standard error is
empty, where without it the value is alone on standard output and the rest on standard error. A token name you have
none of is `refused` for `revoke`, as is anything else the registry refuses. Both need a browser sign-in:
`access_token_in_use` otherwise, and the sign-in and registry errors every command has.

## `registry` {#registry}

An **account** record is `id`, `name`, `gitHubLogin` (left out for an account without GitHub), `isAdministrator`,
`joinedAt` and, for a closed account, `closedAt`, as the registry's `GET /v1/accounts` gives it. `accounts list` prints
every one, oldest first; `admins list` the open ones with `isAdministrator` true; `accounts close`, `accounts reopen`,
`admins add` and `admins remove` the account as it is after the change.

`registry status` prints `registry`, `version` (the registry's), `account` (an account record) and `administratorSignIn`
(`true` when this machine keeps the administrator's sign-in for it).

An **invite** record is `id`, `forAdministrator`, `createdAt`, `createdBy` (left out for one made on the server),
`expiresAt`, `state` (`open`, `used`, `revoked` or `expired`) and, once used, `usedBy`. Never a link. `invites list` prints them,
newest first; `invites revoke` the invite revoked, its `state` `revoked`.

`invites create` prints `id`, `forAdministrator`, `expiresAt`, `link` and `registry`. `recovery-link` prints `accountId`,
`account` (its name), `link`, `expiresAt` and, with `--sign-out-everywhere`, `signedOut` (`accessTokens`,
`clientSignIns`, `clientTokens`: how many were ended). Each `link` is a secret that signs someone in once, shown this
once: a script that asked for it must not log it.

Besides the sign-in and registry errors every command has:

| Code | Meaning |
|---|---|
| `not_an_administrator` | Your account does not administer the registry, at the administrator's sign-in or since: any administrator's sign-in kept is dropped. Also when the browser signed in as another account than this machine's. |
| `admin_sign_in_needed` | The command needs the [administrator's sign-in](commands.md#the-administrators-sign-in), none is kept, and with `--json` (or `--no-input`) no browser is opened. Run `protostar auth login --admin`. |
| `last_administrator` | `admins remove` or `accounts close` named the last administrator; a registry always keeps one. |
| `account_closed` | `recovery-link` named a closed account, which nothing signs in to. Run `accounts reopen` first. |
| `invite_over` | `invites revoke` named an invite used or revoked already. |
| `recovery_not_offered` | The registry offers neither passkeys nor a password, so it makes no recovery link. |
| `not_found` | No account has that name, login or id; no invite's id starts with that. |
| `ambiguous` | The name is more than one account's (the error adds `candidates`, account records), or the id's start more than one invite's. Give the id. |
| `access_token_in_use` | An access token is in use, from `PROTOSTAR_TOKEN` or `auth login --token`, and one never administers. |
| `registry_incompatible` | Also: the registry has no administration API ("This registry is too old for administering it from protostar."), or, for `accounts close` and `accounts reopen`, is too old for closing accounts ("This registry is too old for closing accounts."). |

## `install` and `uninstall` {#install-and-uninstall}

`install --json` prints:

| Field | Type | Meaning |
|---|---|---|
| `outcome` | string | `installed`, or `alreadyInstalled` when it ran from the binary it would have copied over. |
| `path` | string | The installed binary. |
| `version` | string | This protostar's version. |
| `frameworkDependent` | boolean | `true` when the whole build output was copied, which needs the .NET runtime. |
| `onPath` | boolean | Its folder is on `PATH`, or was added to it. |
| `pathHint` | string | What to run to put it on `PATH`, when that is left to you. |
| `hooks` | object | The capture hooks, as [`install-hooks`](#install-hooks) prints them. Left out with `--no-hooks`. |

`uninstall --json` prints `outcome` (`removed`, or `notInstalled` when there was no binary, still exit `0`), `dir`,
`keptFolder` (`true` when the folder holds other files, so it and its `PATH` entry stay), `finishesOnExit` (`true` on
Windows when the running binary deletes itself as the process exits) and `hooks`. A hook that could not be removed never
fails the uninstall: its `error` says why.

A binary that could not be copied or removed, or no folder to install to, is `install_failed`. `install` exits `1` when
a harness's hooks failed, as without `--json`.

## `install-hooks` {#install-hooks}

`install-hooks --json` asks nothing: every harness found is used, as with `--yes`, unless `--harness` names some. It
prints `harnesses`, one record per harness acted on, with `dryRun: true` added under `--dry-run`:

| Field | Type | Meaning |
|---|---|---|
| `harness` | string | The harness id, such as `claude-code`. |
| `change` | string | `added` (a new settings file), `updated`, `removed` (with `--remove`) or `unchanged`. |
| `settings` | string | The settings file. |
| `error` | string | Why this harness failed, instead of `change` and `settings`. The exit code is `1`. |

A `--harness` that names no harness, or one without capture hooks, is `unknown_harness`. Under `install` and `uninstall`,
a run that stopped like that is `hooks.error`, with `code` and `message`.

## `update`

One object about what `protostar update`, or `update --check`, did.

| Field | Type | Meaning |
|---|---|---|
| `outcome` | string | `updated`, `alreadyNewest`, `alreadyInstalled` (the `--version` asked for is this one), `available` (only with `--check`), `refused` (this protostar cannot update itself here), `failed` or `stopped`. |
| `channel` | string | `stable` or `edge`: the one chosen, or that of the `--version` asked for, else this version's, as [`changelog`](#changelog) says it. |
| `from` | string | The version that ran. |
| `to` | string | The newest version on the channel, or the `--version` asked for, when it was found out. |
| `path` | string | The binary that was, or would have been, replaced. |
| `problem` | string | Why it was refused or failed. |
| `installer` | string | The install one-liner to use instead, when that is the way on; with `--version`, for that version. |

`refused`, `failed` and `stopped` are the object above, with the exit code of
`cannot_update`, `update_failed` and `interrupted` (see [Exit codes](#exit-codes)). `--version` with `--json` needs `--yes` (or `--check`), since nothing can be
asked; without it the command line is refused (`invalid_usage`). See [Exit codes](#exit-codes) for `update`'s own.

## `skills show` and `agents show` {#skills-show-and-agents-show}

One JSON object. From the registry its text is redacted; with `--local` it is this
machine's file as it is.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `skill` or `agent`. |
| `id` | string (UUID) | Read from the registry: its id, as in [`skills list`](#skills-list-and-agents-list). Absent with `--local`. |
| `name` | string | The name. |
| `scope` | string | `global` (a personal skill, as the text output calls it; the value stays for scripts) or `project` for a skill, `personal` or `project` for an agent. |
| `project` | string | The project's name, for a project item read from the registry. |
| `version` | integer | The version shown. Absent with `--local`. |
| `redacted` | boolean | `true` when read from the registry, else absent. |
| `path` | string | With `--local`: the skill's folder or the agent's file. |
| `file` | string | Agents only: the path relative to the agents folder. |
| `description` | string | Agents only: the description. |
| `content` | string | Agents only: the file's text. |
| `files` | array | Skills only: one object per file, `SKILL.md` first by path order, with `path`, `size` in bytes, and `content` as text, or `binary: true` and no content for a file that is not text. |
| `provenance` | object | Read from the registry: where this version came from, a [provenance](#provenance) object. Absent with `--local`, and when the registry has none. |

## `memories show`

| Field | Type | Meaning |
|---|---|---|
| `id`, `projectId`, `project`, `path` | string | As in [`memories list`](#memories-list). `id` is the file's own: when `--id` named an id absorbed into another file, this is that file's. |
| `version` | integer | The version shown. |
| `current` | boolean | Whether it is the file's current version. |
| `machineId`, `machineName` | string | The machine that first sent this version. `machineName` is absent once it is no longer registered. |
| `deletedEverywhere` | boolean | `true` when every machine that had the file deleted it, else absent. |
| `content` | string | The file's text, with secrets redacted by the registry. |
| `provenance` | object | Where this version came from, a [provenance](#provenance) object. Absent when the registry has none. |
| `writtenAt` | time | When this version was written on the machine that sent it (its file's modification time there), or when the registry received it when that machine did not say. A pull never moves it. Absent from a registry without `memory-written-at`. |

## `skills history` and `agents history` {#skills-history-and-agents-history}

One object: `id`, `kind` (`skill` or `agent`), `name`, `projectId`, `projectName`, `deleted`, `deletedAt` and `versions`,
newest first, **one entry per version** (registry#215). A rename or delete is not an entry of its own: it is in the
`events` of the version it happened at.

| Field | Type | Meaning |
|---|---|---|
| `deleted` | boolean | `true` when the name was deleted, so `versions` is what the registry kept: no times, machines or content. |
| `deletedAt` | string | When it was deleted; absent for a live one. |
| `versions[].change` | string | What the version did: `created`, `edited`, or `renamed` for the version a rename stored to set the item's own `name:` line. |
| `versions[].version` | integer | Its number. |
| `versions[].at` | string | When it was pushed; absent for a deleted item's version. |
| `versions[].contentHash` | string | Its content hash. |
| `versions[].machine` | object | `id`, and `name` when it is one of your registered machines. |
| `versions[].from`, `versions[].to` | string | For `renamed`, the old and new names. |
| `versions[].contentAvailable` | boolean | Whether it can still be read by its number. |
| `versions[].provenance` | object | Where it came from, a [provenance](#provenance) object. |
| `versions[].events` | array | What happened while it was current, oldest first, each `{change, at, from, to}`: a `renamed` that stored no version, and on a deleted item's last version the `deleted`. Empty or absent for none. |

Recorded change: before registry#215 a rename and a delete were entries of their own in `versions`, `renamed` or `deleted`
with the number of the version current then and no `contentHash`. The CLI now folds those into `events` whatever the
registry, so the shape is the same against an older one.

## Provenance {#provenance}

Where one version came from, as the registry recorded it when it was pushed (registry ADR 0012). `skills list`,
`agents list`, `skills show`, `agents show`, `memories show`, `sessions list`, `sessions show`, `configs list`, `configs show` and the `history` commands' versions carry it. Every
field is `null` when unknown: a version pushed before the registry kept this has only `machineId`, and a push from an
older protostar has only the machine's name and system as the machine registered itself.

| Field | Type | Meaning |
|---|---|---|
| `machineId` | string (UUID) | The machine that sent it. |
| `machineName` | string | That machine's name at the time, which a later rename does not change. |
| `operatingSystem` | string | `windows`, `macos` or `linux`. |
| `operatingSystemVersion` | string | Its release: `11 26100` on Windows, `ubuntu 24.04` on Linux, `15.2` on macOS. |
| `architecture` | string | `x64`, `arm64`, and so on. |
| `cliVersion` | string | The protostar that pushed it. |
| `harness`, `harnessVersion` | string | The harness the version belongs to (`claude-code`) and its version where protostar could tell it without running it. |
| `source` | string | The folder or file pushed, home folder as `~`: this user's, and any `/home/<name>`, `/Users/<name>`, `/root`, `<drive>:\Users\<name>` or WSL `/mnt/<drive>/Users/<name>` it starts with. Never on a session, whose path is its own. |

## `clusters list` and `clusters show` {#cluster-list-and-cluster-show}

`list` prints an array of clusters by name, and `show` prints one.

| Field | Type | Meaning |
|---|---|---|
| `id` | string (UUID) | The cluster. A rename keeps it. |
| `name` | string | Its name. |
| `createdAt` | time | When it was created. |
| `skills`, `agents` | array | The personal skills and personal agents in it: `id` and current `name` for each. |
| `projects` | array | The projects in it, in the same form. Each brings its own skills, agents and memory, which are not listed here. |
| `configurations` | array | The named configuration it carries, at most one, in the same form. `sync` applies it after a preview. |

## `machines`

One record per machine that registered with the registry, most recently seen first:

| Field | Type | Meaning |
|---|---|---|
| `id` | string (UUID) | The machine, as `sessions list --machine` takes it. |
| `name`, `operatingSystem` | string | As the machine registered itself, or as `machines rename` named it since. |
| `registeredAt`, `lastSeenAt` | time | When it first registered, and when it last sent a backup (a session or its settings); `registeredAt` until it sends one. A re-registration or rename does not move it. |
| `thisMachine` | boolean | Whether it is the machine the command ran on. |
| `kind` | string | `computer`, or `mcp-client` for a connected app: an MCP client signed in to the registry's `/mcp` with write access, which the registry registers as a machine (`operatingSystem` `mcp-client`) so its writes are attributed. The table lists those apart (cli#331). |
| `sessions` | object | `count`, the sessions the registry holds from it (at most 200), `more` (`true` when there are at least 200) and `lastActivityAt`, the newest one's, when it has any. |
| `snapshot` | object | Its setup snapshot: `version`, `entries` and `pushedAt`. Left out when it has none. |
| `memory` | object | `files`, the memory files it backed up (sent a version of) and still holds, `projects`, how many projects they are in, and `pulled`, the files it holds only because it pulled them. Before cli#309 `files` counted pulled files too. |

A part the registry does not offer, or did not answer, is left out, so a missing `sessions` or `memory` means unknown,
not none.

## `machines rename` {#machines-rename}

One object: `outcome` (`renamed`, or `unchanged` when the machine had the name already), `id`, `name` (the new one),
`previousName` (left out for this machine before its first registration) and `thisMachine`. A `--machine` that matches
no machine is `not_found`, and one that matches several is `ambiguous`; each adds `candidates` to the error, with `id`
and `name` (every machine for no match, the ones it could mean for several). A read-only access token is
`read_only_token`, and nothing is sent.

## `clusters create`, `rename`, `add` and `remove` {#cluster-changes}

`clusters create` prints the cluster as [`clusters show`](#cluster-list-and-cluster-show) does; `clusters rename` the
same under its new name, with `previousName`. `clusters add` and `clusters remove` print:

| Field | Type | Meaning |
|---|---|---|
| `cluster` | object | The cluster afterwards, as `clusters show` prints it. |
| `changed` | array | The items added or removed, each `kind` (`skill`, `agent`, `project`, `configuration`; left out when the item was named without one and the registry did not say) and `name`. |
| `unchanged` | array | The items already in it, or not in it to remove, the same way. |
| `created` | boolean | `true` when `add` made the cluster first, as you had none of that name. |

An item the registry refused changes nothing, and is the error object with `item` (`kind`, `name`, as typed): a name
that fits more than one item is `ambiguous`, with `candidates` (`kind`, `id`, `name`); a second configuration is
`refused`, with `configuration` (`id`, `name`), the one the cluster carries; anything else is `refused`. A cluster you
have none of (`rename`, `remove`) is `not_found`; a name taken or not allowed is `refused`.

## `configs list` and `configs show` {#config-list-and-config-show}

`list` prints `{"snapshots": [...]}`, one record per machine's snapshot:

| Field | Type | Meaning |
|---|---|---|
| `id` | string (UUID) | The snapshot's own id (registry ADR 0009), not the machine's; `--id` takes it. A delete ends it, and the next push starts a snapshot with a new one. |
| `machineId` | string (UUID) | The machine. |
| `machineName`, `operatingSystem` | string | As the machine registered itself. |
| `harness` | string | `claude-code`. |
| `version` | number | The current version. |
| `entries` | number | How many entries it has. |
| `size` | number | Its size in bytes, files included. |
| `documentHash` | string | SHA-256 of the canonical document, uppercase hex. The same entries always have the same hash. |
| `pushedAt` | time | When the current version was pushed. |
| `provenance` | object | Where the current version came from, a [provenance](#provenance) object. Absent when the registry has none. |
| `thisMachine` | boolean | Whether it is this machine's. |

`list` adds `"configurations": [...]`, one record per configuration:
`id`, `name`, `harness`, `version`, `entries`, `size`, `documentHash` and `pushedAt`, as for a snapshot.

`show` prints one version: `id` (the snapshot's), `machineId`, `machineName`, `operatingSystem`, `harness`, `version`, `documentHash`,
`pushedAt`, `provenance` (where this version came from, a [provenance](#provenance) object; absent from a registry that does not say), `redacted` (always `true`) and `document`. The document is the registry's format 1:

```json
{"format":1,"harness":"claude-code","entries":[
 {"key":"file/hooks/format.sh","kind":"file","sha256":"…","size":310,"executable":true,"content":"IyEvYmluL3No…"},
 {"key":"hooks/PostToolUse/Edit|Write","kind":"hook","value":[{"type":"command","command":"~/.claude/hooks/format.sh"}]},
 {"key":"mcp/github","kind":"mcp-server","value":{"command":"npx","env":{"GITHUB_TOKEN":{"heldBack":true}}}},
 {"key":"settings/env/EDITOR","kind":"env","heldBack":true},
 {"key":"settings/model","kind":"setting","value":"opus"}]}
```

Entries are sorted by `key`. `kind` is `setting`, `env`, `hook`, `mcp-server` or `file`. A held-back value is
`{"heldBack": true}`, with `secretType` when a pattern found it; a held-back file has `heldBack` and `secretType` and no
`content`. A file's `content` is base64. A name that fits no machine is `not_found`, and one that fits several is
`ambiguous_id`; both add `candidates`, records as `list` prints them.

`show NAME` prints a named configuration's version: `id`, `name`, `harness`, `version`, `documentHash`, `pushedAt`,
`source`, `redacted` (always `true`) and `document`, in the same format. `source` is the machine snapshot it was
copied from (`machineId`, `machineName`, `operatingSystem`, `version`), and is left out for a version written as a document.
A name the registry has no configuration by is `not_found`. The document, with `content` as base64, is what
`configs create --from` and `configs edit --from` take.

## `configs push`, `create`, `edit`, `rename` and `pull` {#config-changes}

`configs push` prints the backup of this machine's setup:

| Field | Type | Meaning |
|---|---|---|
| `machine` | string | This machine's name. |
| `version` | integer | The snapshot's version now. |
| `created` | boolean | A new version was stored. |
| `sent` | boolean | A document went to the registry; `false` when it already held this one. |
| `entries` | integer | How many entries the snapshot has. |
| `heldBack` | array | Each value kept on this machine and sent by name only: `key` and `reason`. |
| `notes` | array | What the harness left out, and why, as sentences. |
| `skipped` | array | Folders whose local-scope MCP servers were not backed up: `folder`, `servers`, `reason`. |

`configs create` and `configs edit` print `outcome` (`created`; for an edit, `saved`, or `unchanged` when it changed
nothing or the registry already had it), `name`, `version`, `entries`, `heldBack` as above, and `from`, the machine a
create copied. `configs edit --json` needs `--from`, since no editor is opened. A document that cannot be sent is
`invalid_argument`; values the registry never stores are `refused`, with `secrets` (each `key` and `type`); an edit based
on a version the registry has moved past is `refused`, with `currentVersion` and `draft`, the file your edit is kept in.
A name the registry already has is `refused`.

`configs rename` prints `name` (the new one) and `previousName`.

`configs pull --json` needs `--yes`: nothing is previewed or asked, and everything chosen is written, the entries tied to
the other machine included, as `--yes` writes them. It prints:

| Field | Type | Meaning |
|---|---|---|
| `source` | string | The configuration, or the machine, pulled from. |
| `version` | integer | Its version. |
| `written` | array | Each entry written: `key`, `step` (`add`, `change`, `remove`, `conflict` with `--force`) and `commands` it ran. |
| `notApplied` | array | Each entry not written: `key`, `problem`, `optional` (`true` when only Claude Code's `claude` command is missing, which is not a failure) and `commands` to apply it by hand. |
| `conflicts` | integer | Conflicts left as they are here, without `--force`. |
| `missingSecrets` | array | Keys of held-back values this machine has no value for; set them with `configs secrets`. |
| `ledgerWritten` | boolean | `false` when the pull could not be recorded, so the next one cannot tell what this one wrote. |
| `backup` | object | The backup of this machine's setup that followed: `version` and `created`, or `error`. Left out when nothing was written, or with a read-only access token. |

The exit code is the one without `--json`: `1` when an entry that is not optional failed, or conflicts were left.
Errors are those of [`configs show`](#config-list-and-config-show): `not_found`, `ambiguous_id` with `candidates`, `refused`,
and the sign-in and registry errors. A read-only access token is `read_only_token` for `push`, `create`, `edit` and
`rename`.

## `configs diff` {#config-diff}

The registry's comparison, as it answers it:

| Field | Type | Meaning |
|---|---|---|
| `harness` | string | `claude-code`. |
| `left`, `right` | object | The sides, in the order given: `machineId`, `machineName`, `operatingSystem`, `version` and `configuration`. `version` is `null` for this machine as it is now, which was not stored; its `machineName` is `this machine` when it never registered (a read-only token's). For a named configuration, `configuration` is its name, `machineId` and `machineName` are `null`, and `operatingSystem` is that of the machine it was copied from, or `unknown`. |
| `equal` | number | How many entries both sides have with the same value. They are not listed. |
| `entries` | array | Every other entry, sorted by `key`. |

Each entry:

| Field | Type | Meaning |
|---|---|---|
| `key`, `kind` | string | As in `configs show`. |
| `change` | string | `only-left`, `only-right` or `changed`. |
| `left`, `right` | object or `null` | The entry on each side as `configs show` prints it, without a file's `content`; `null` on the side that lacks it. Redacted. |
| `textDiff` | string or `null` | For a file that is UTF-8 text of at most 64 KiB on both sides, a unified diff from left to right. |
| `machineSpecific` | array | `{"side": "left" or "right", "reason": "..."}` for each value tied to its machine compared with the other side. |

Held-back values compare by name: `{"heldBack": true}` on both sides is equal. A machine that fits no snapshot is
`not_found` and one that fits several is `ambiguous_id`, with `candidates`, as for `configs show`.

## `configs secrets` {#config-secrets}

One object with the held-back values this machine lacks, by name. It never holds a value. Exit code `0`; a script
decides from `missing` whether a person has to run `protostar configs secrets` in a terminal.

```json
{"missing":[{"key":"mcp/github/env/GITHUB_TOKEN","place":"mcpEnv","name":"GITHUB_TOKEN","entry":"mcp/github","server":"github","source":"laptop"}],
 "cannotFill":[{"key":"file/hooks/deploy.sh","secretType":"github-token","source":"laptop"}]}
```

`missing`, sorted by `key`:

| Field | Type | Meaning |
|---|---|---|
| `key` | string | The value: `settings/env/NAME`, or the server's entry key with `/env/NAME` or `/headers/NAME`. |
| `place` | string | `settingsEnv`, `mcpEnv` or `mcpHeader`. |
| `name` | string | The variable's or header's name. |
| `entry` | string | The entry it belongs to, as in `configs show`. |
| `server` | string | For an MCP value, the server's name. |
| `folder` | string | For a local-scope server, the checkout on this machine it is configured in. |
| `source` | string | The machine whose pull held it back. |

`cannotFill`: values a secret pattern found (a script held back whole, a token in a setting), whose entry this machine
lacks: `key`, `secretType` (when the pattern is known) and `source`. Without Claude Code on this machine, the error
object is `unknown_harness`.

## `search`

One record per hit, best match first. Every field but the snippet comes from the
registry's own records, and the title and snippet are redacted by the registry.

| Field | Type | Meaning |
|---|---|---|
| `kind` | string | `session` (a session or a subagent), `memory` or `agent`, as `--kind` takes them. |
| `id` | string (UUID) | The registry's [id](#ids) for what matched: a session's or subagent's, which `sessions show` takes, a memory file's, or an agent's. |
| `key` | string | For a session, its [key](#ids). |
| `harness` | string | For a session, the harness. |
| `parentKey` | string | For a subagent, the key of its session. |
| `title` | string | For a session, its title or first prompt. |
| `path` | string | For memory, the file's path in the project's memory folder, for example `dns.md`. |
| `name` | string | For an agent, its name, which MCP `get_agent` takes. |
| `version` | number | For an agent, its current version, the one matched. |
| `description` | string | For an agent, its description. |
| `projectId` | string (UUID) | The project. Absent for a session not filed under one yet, or a personal agent. |
| `project` | string | The project's name. |
| `machineId` | string (UUID) | For a session, the machine it came from; for memory, the machine that sent the version matched. Absent for an agent. |
| `machineName` | string | That machine's name. |
| `date` | time | For a session, its latest activity; for memory, when the version matched was written (on the machine that sent it, from a registry with `memory-written-at`, else when the registry received it), never when a machine pulled it; for an agent, when its current version was pushed. |
| `snippet` | string | The text around the match, with each matched word between `«` and `»`. It can hold line breaks. |

No match is an empty array, `[]`, with exit code `0`. A registry that answers `404`
for search is `registry_incompatible`.

## `changelog`

One object: the release notes built into this protostar.

| Field | Type | Meaning |
|---|---|---|
| `version` | string | The protostar that printed it. Absent when its version is not one a release could have. |
| `since` | string | The `--since` version, when one was given. |
| `releases` | array | Newest first: this version's release (for an edge build, the newest it contains), or with `--since` every release after that version up to this one. Empty when there are none. |
| `releases[].version` | string | The release, such as `0.10.0`. |
| `releases[].date` | string | The date in its heading, `YYYY-MM-DD`. |
| `releases[].changes` | array | Objects with `group` (`Features`, `Bug Fixes`, as the changelog groups them), `scope` (the part of protostar, when the change names one) and `text` (the change, without links). |
| `changelog` | string | The address of the full changelog on GitHub. |
| `unreleased` | array | An edge build's changes since the newest release it contains, as `releases[].changes`. Absent for a release, a local build and with `--since`. |

`protostar update` reads this from the version it installed, so these fields are a
contract between versions.

## `projects list` and `projects rename` {#projects-list-and-projects-rename}

`projects list` prints one record per project, sorted by name:

| Field | Type | Meaning |
|---|---|---|
| `id` | string (UUID) | The project's id. |
| `name` | string | Its short name, unique among your projects, which `projects rename` changes. |
| `origin` | string | The remote or folder it was seen from, for display. |
| `createdAt` | time | When the registry first saw it. |
| `folders` | array | Each folder on each machine its sessions came from: `machineId`, `machine`, `folder`, `lastBackedUpAt`, and `linked` (`true` for a folder linked with `projects link`). |

`projects rename` prints `outcome` (`renamed`, or `unchanged` when it already had
the name) and `project`, a record as above. A name another of your projects has,
a name that breaks the rule, or a project the registry does not know is the error
`refused`, whose message is the registry's (a taken name names the project that
has it). With a read-only access token nothing is sent: the error is
`read_only_token`.

## `projects link` and `projects unlink` {#projects-link-and-projects-unlink}

One object: the registry's `outcome` (`linked`, `unlinked`, `separated` when a folder that shared its project got
one of its own, or `nothingToUnlink`), `project` (where the folder belongs now, as `projects --json` prints it),
`movedSkills` and `movedAgents` (names), `movedMemory` and `mergedMemory` (each `id` and `path`), then `folder`, the
folder asked about. `leftBehind` is there when the folder holds project skills or agents that stay the earlier
project's: `from` (that project's name), and `skills` and `agents`, each `name` and `fate` (`stillLinked`,
`changedHere`, `folderHasOwn`, `goneFromProject`, `removed`, or `unknown` when the registry did not list them). A
project the registry does not know, or a link it refused, is `registry_unreachable` with its message, as without
`--json`; the sign-in errors are as for every command.

## Deletes {#deletes}

`skills delete`, `agents delete`, `clusters delete`, `configs delete`, `sessions delete`
and `memories delete` take `--json` with `--yes`: nothing is asked, and a delete
cannot be undone, so `--json` without `--yes` is refused before anything runs
(`invalid_usage`, exit `2`). Each prints one object for what it deleted, starting with its `type`:

| Command | The object |
|---|---|
| `skills delete`, `agents delete` | `type` (`skill` or `agent`), `name`, `id`, `projectId` and `project` for a project item, and `copies`: this machine's copies, each with `path`, `removed` (`true` only with `--local`), `unpushedChanges` (`true` for one with changes never pushed, which is always kept) and `error` when it could not be removed. |
| `clusters delete` | `type` `cluster`, then the cluster as `clusters show --json` printed it before the delete. |
| `configs delete NAME` | `type` `configuration`, then the configuration's record from `configs list --json`. |
| `configs delete --machine M` | `type` `snapshot`, then the snapshot's record from `configs list --json`. |
| `sessions delete` | `type` `session`, then the session's record from `sessions list --json`, and `subagents`, how many subagent transcripts went with it. |
| `memories delete` | `type` `memory`, `path`, `project`, `outcome` (`deleted`, `erased`, `alreadyDeleted` or `alreadyErased`), `versions` (kept, or erased) and `copiesHere`, this machine's copies, which a delete never touches. |

The exit code is `0`, or `1` when a copy `--local` should have removed could not be
(its `error` says why). A delete that could not run is the error object: `not_found`,
`ambiguous` (a skill or agent name that means more than one; give `--id`), `refused`
(the registry refused it, or a subagent, which goes only with its session),
`invalid_argument` (`sessions delete --yes` with a short id), and the sign-in and
registry errors every command has.

## Errors

When a command fails, standard output holds one object, and standard error is empty:

```json
{"error":{"code":"not_signed_in","message":"Not signed in to https://registry.example. Run `protostar setup` to sign in and set this machine up."}}
```

`code` is stable: branch on it. `message` is for people and may change. Some
codes add fields of their own, listed below.

| Code | Meaning | Commands |
|---|---|---|
| `invalid_registry` | The registry URL (from `--registry`, the environment or the saved default) is not usable. | all |
| `unknown_harness` | `--harness` names no harness that keeps sessions, or for `install-hooks` none with capture hooks. | `sessions`, `install-hooks` |
| `invalid_endpoint` | The telemetry endpoint given is not an absolute `http` or `https` URL. Nothing was saved. | `telemetry endpoint` |
| `invalid_header` | A `--header` is not `NAME=VALUE` with a valid name and a value without line breaks. Nothing was saved. | `telemetry endpoint` |
| `config_unusable` | `config.json` could not be read as JSON or could not be written. Nothing was saved. | `telemetry endpoint`, `off`, `on` |
| `telemetry_off` | No usable endpoint or registry relay is configured, `OTEL_SDK_DISABLED` is true, or `protostar telemetry off` was run, so no test span was sent. | `telemetry test` |
| `not_signed_in` | No sign-in is stored for the registry. Run `protostar auth login`. | `sessions list`, `show`, `push`, `status --verify`; `memories list`, `show`; `clusters list`, `show`; `search` |
| `session_expired` | The browser sign-in expired and could not be refreshed. Run `protostar auth login`. Also when the credentials file could not be read; the message says why. | as above |
| `invalid_token` | The access token in use cannot be used: the registry refused it (expired, revoked, unknown, which it does not tell apart), or `PROTOSTAR_TOKEN` holds something that is not a protostar access token at all (one starts with `protostar_pat_`), such as a truncated or mistyped value. For a token in `PROTOSTAR_TOKEN` or one stored by `auth login --token`. The message says how to get a new one. Until cli#326 a token the registry refused was `session_expired`. | every command that has `session_expired` |
| `registry_unreachable` | The registry did not answer, or refused or failed the request. | as above |
| `registry_incompatible` | The registry speaks an API major this protostar does not (every command that asks the registry refuses it before it writes anything, whatever the sign-in; cli#394; see [Troubleshooting](troubleshooting.md#registry-incompatible)), or answered `404` on a route it should have (the message reads "This registry is too old for …"; see [Troubleshooting](troubleshooting.md#registry-too-old)). | every command that asks the registry, and the MCP tools |
| `registry_outdated` | The registry is older than 0.14.0, the oldest this protostar uses (cli#372): a release before 0.14.0, or any registry that does not list a capability every 0.14.0 registry lists. Nothing was written. The message names both versions and how to update the registry. See [Troubleshooting](troubleshooting.md#registry-outdated). | every command that asks the registry, and the MCP tools |
| `certificate_refused` | The registry's certificate, or its key, is not one this machine trusts, and nothing was sent. For `setup` and `auth login`: no authority signed it and `--trust-certificate` was not given, or it is expired, for another name, or has another key than the one given; `setup` then prints this object alone, with no steps. For any command: a registry whose key is remembered sent another key, or a certificate with another fault. The message has the fingerprints. See [A certificate no authority signed](commands.md#certificates). | every command that asks the registry, and the MCP tools |
| `read_only_token` | The access token in use is read-only, so there is no push. The message names the fix: create one with write access where you are signed in through the browser, `protostar auth token create --name NAME`. | `sessions push`, `skills push`, `agents push`, `memories push`, `projects rename` |
| `access_token_in_use` | `PROTOSTAR_TOKEN` is set, or the machine is signed in with an access token, and an access token cannot manage access tokens. For `setup`, `--token` or `--token-stdin` was given while `PROTOSTAR_TOKEN` is set, which would still be used; for `auth login`, `PROTOSTAR_TOKEN` is set, so a sign-in would not be used. | `auth token list`, `create`, `revoke`, `auth login`, `setup` |
| `credentials_unusable` | The credentials file could not be read, or written: a sign-in not saved, or not removed. The message names the file. | `auth login`, `auth logout` |
| `install_failed` | The binary could not be copied or removed, or there is no folder to install to (no home folder and no `--dir`). | `install`, `uninstall` |
| `refused` | The registry refused or failed the request; the message says why. | `auth token list`, `create`, `revoke`; `clusters list`, `show`; `projects rename`; the [deletes](#deletes) |
| `ambiguous` | A skill or agent name means more than one; the message names them. Give `--id`. For `machines rename --machine` and `clusters add`, the name fits more than one machine or item; the error adds `candidates`. | `skills`, `agents` commands that take a name; `machines rename`; `clusters add` |
| `not_found` | For `machines rename --machine`, no machine matches (the error adds `candidates`). No transcript has that id, and no session id starts with it. Run `protostar sessions list`. For `memories show` and `get_memory`, no project with memory matches (the error adds `projects`, those that have memory), or it has no file at that path (or no such version). For `get_agent`, you have no agent of that name (in that project), or no such version. For `clusters show`, you have no cluster of that name. | `sessions show`; `memories show`; `clusters show`; MCP `get_session`, `get_session_skills`, `get_memory`, `get_agent` |
| `ambiguous_id` | More than one session id starts with the id given. The error adds `candidates`: up to 10 objects with `id` (when the registry gives it), `key`, `harness`, `title` and `lastActivityAt`. Give more of the id. | `sessions show`; MCP `get_session`, `get_session_skills`, `get_session_agents` |
| `invalid_argument` | A tool argument is out of range or malformed, such as `limit` 500. | MCP tools |
| `ambiguous_project` | The project name matches more than one project with memory. The error adds `projects`: objects with `projectId`, `project` (its short name), `origin` and `files`. Give its whole name or id. | `memories show`; MCP `get_memory` |
| `ambiguous_agent` | More than one of your agents has that name (a personal and a project agent, or several projects). The error adds `agents`: objects with `name`, `projectId`, `project` and `version`. Give `project`. | MCP `get_agent` |
| `needs_yes` | Not printed on its own. `setup` puts it in its object's `error` when it had something to write, nothing could be asked, and `--yes` was not given: it signed in, showed its plan in `plan`, and wrote nothing else. Run it again with `--yes`. Until cli#352 setup went ahead. | `setup` |
| `incomplete`, `interrupted` | Not printed on its own. A push or sync that ran prints its records, which say what failed or was left part way, with exit code `1` (`130` for Ctrl+C). `setup` puts `incomplete` in its object's `error` when a step other than the sign-in failed. Until cli#337 these followed on standard error. | `setup` |
| `cannot_update` | This protostar cannot update itself where it is: a development build, no release binary for the platform, or a folder you cannot write to. | `update` |
| `update_failed` | The update went wrong on the way; the old version is in place. | `update` |
| `invalid_usage` | The command line was refused before anything ran: an unknown command or option, a misplaced option, a missing argument, or an invalid value such as `search --kind other`. Exit code `2`. | every command, when `--json` is anywhere on the command line |
| `failed` | Something no command expected went wrong; the message says what. | every command |

A refused command line exits `2`. With `--json` anywhere on the command line, wherever
it was meant to go, it is the error object `invalid_usage`, on standard output, as for
any failure. Without `--json` the text for people goes to standard error and standard
output is empty, and so does every other error or warning line (cli#354). Until cli#326 standard output was empty with `--json` too, and until
cli#337 standard error held the error object as well.

## A list that failed {#a-list-that-failed}

`skills list`, `agents list`, `memories list` and `sessions list` read this machine
and the registry. When the registry cannot be asked (not signed in, a bad access
token, unreachable, too old), standard output is not the usual array, so a script
that ignores the exit code cannot take what this machine holds for the whole list.
It is the error object, with this machine's records beside `error` as `local`:

```json
{"error":{"code":"registry_unreachable","message":"Could not reach https://registry.example ..."},"local":[{"type":"skill","name":"commit-message","scope":"global","path":"/home/me/.claude/skills/commit-message"}]}
```

The exit code is `1`. `local` is empty when this machine has none. A failure before anything was
read, such as an unusable `--registry`, prints the error object alone, as any failure does. Read the
list with `jq '.local'` when part of it will do, and `.error.code` to know why it is
part. Before cli#308 these commands printed the array, with `"complete": false` on each
record.

## Exit codes

`protostar --help` lists them too, in short.

| Code | Meaning |
|---|---|
| `0` | Success. For `sessions status`, everything is backed up. For `auth status`, signed in. For `update --check`, this is the newest version. |
| `1` | An error (with an error object), or for `sessions status`, `protostar status`, `auth status` and `sync`, something pending, not signed in, or needing a decision (no error object). |
| `2` | The command line was refused (`invalid_usage`): an unknown command or option, a misplaced option, a missing argument, or an invalid value such as `search --kind other`. Until this change it was `255`. `protostar capture`, which only harness hooks run, exits `1` instead, because Claude Code reads a hook's `2` as "block". |
| `3` | `update` and `update --check`: this protostar cannot update itself, or check for one, where it is (`cannot_update`): a development build, or a folder you cannot write to. |
| `100` | `update --check`: there is a newer version. As `dnf check-update` has it: not `0`, so a script can act on it, and not `1`, which is a failure to check. |
| `130` | `sessions push` was stopped with Ctrl+C (`interrupted`). |

Check the error object, not only the exit code, to tell a failure from pending
work.

## The MCP tools

`protostar mcp` serves the same records to agents as MCP tools (see
[Let your agents search your history](../guides/agents-search-history.md)). Each
result is one JSON object in the tool result's text: `search` gives `{"hits":[...]}`
of [search hits](#search), `list_sessions` gives `{"sessions":[...]}` of
[session records](#sessions-list), `get_session` gives `session` (a session
record), `offset`, `messages` ([`sessions show` records](#sessions-show), each
with `index`, and `truncated: true` on one with a field cut at 4,000 characters)
and `nextOffset` when there are more, `get_session_skills` gives `session` (a
session record) and `skills` (each with `name`, `uses`, `firstUsedAt`,
`lastUsedAt`, `skillId`, `version`, `versionInferred` and `deleted`, as the
registry reports them), and `get_memory` gives `projectId`,
`project`, `files` (each with `id`, `path`, `version`, `machineId`, `machineName`,
`writtenAt` (when that version was written on the machine that sent it, from a
registry that lists `memory-written-at`), `deletedEverywhere` when set, `content`, and `truncated` when cut) and `omitted`
(paths that did not fit), and `get_agent` gives `name`, `projectId`, `project`,
`version`, `description`, `path`, `pushedAt`, `content` (the whole file) and
`truncated` when cut. A failed call is a tool error whose text is the
[error object](#errors).
