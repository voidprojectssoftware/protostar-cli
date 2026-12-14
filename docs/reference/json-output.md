---
sidebar_position: 4
title: JSON output for agents and scripts
---

# JSON output for agents and scripts

The `protostar sessions` commands, `protostar skills list` and `show`, `protostar agents list` and `show`, `protostar memories list` and `show`, `protostar clusters list` and `show`,
`protostar search`, `protostar status` and `protostar changelog` take `--json`. With it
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
| `protostar skills list` | One JSON array of [skill records](#skills-list-and-agents-list). |
| `protostar agents list` | One JSON array of [agent records](#skills-list-and-agents-list). |
| `protostar skills show` | One JSON object, the [skill](#skills-show-and-agents-show). |
| `protostar agents show` | One JSON object, the [agent](#skills-show-and-agents-show). |
| `protostar memories list` | One JSON array of [memory file records](#memory-list). |
| `protostar memories show` | One JSON object, the [memory file](#memory-show). |
| `protostar clusters list` | One JSON array of [cluster records](#cluster-list-and-cluster-show). |
| `protostar clusters show` | One JSON object, the [cluster](#cluster-list-and-cluster-show). |
| `protostar search` | One JSON array of [search hits](#search). |
| `protostar status` | One JSON object; see [`protostar status`](commands.md#protostar-status). |
| `protostar changelog` | One JSON object, the [release notes](#changelog). |

## The rules

- **Standard output holds data and nothing else.** There are no colour codes,
  table borders, progress lines or messages on it, so it can be piped straight
  into `jq` or a JSON parser. Each command prints its result on one line, except
  `sessions show`, which prints one record per line.
- **Standard error holds at most one error object**, on one line, when the
  command could not do all it was asked (see [Errors](#errors)). Anything else a
  command has to say is left out under `--json`.
- **Names are camelCase. Absent values are left out**, never written as `null`.
  Enum values are camelCase strings (`neverBackedUp`, `upToDate`). Sizes are
  bytes, as integers. Times are ISO 8601 with an offset
  (`2026-11-19T10:00:00+00:00`).
- **Fields may be added** in later versions. Read the fields you need and ignore
  the rest. A field is not removed or renamed without a major version.

## Ids

Every record names its transcript with `id`, and `harness` beside it.

`id` is the harness's own key for the transcript. For Claude Code that is the
session id (a UUID, the transcript's file name), and for a subagent
`<session id>.agent-<agent id>`. The harness writes it, and the registry stores it
as given, so the same session has the same `id` on every machine: an id taken from
`sessions list` on a laptop names the same session on a build VM.

The registry's full identity for a transcript is `harness` plus `id`. The `id`
alone is used because harness keys are UUIDs, so in practice it never collides
across harnesses, and it is the value people see and type (the table's Id column
shows its first 8 characters). Where a command takes an id, `--harness` narrows it
if two harnesses ever do share a key.

## `sessions list`

One record per session, newest activity first. Each is the registry's record of
the session with `id` added first. The registry's fields are the ones
`sessions list --json` has always printed, so `key` (the same value as `id`) and
`parentKey` stay.

| Field | Type | Meaning |
|---|---|---|
| `id` | string | The session's [id](#ids). |
| `harness` | string | The harness that wrote it, for example `claude-code`. |
| `key` | string | The same as `id`, kept for scripts written before `id`. |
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
| `length` | integer | Bytes stored. |
| `subagentCount` | integer | Subagent transcripts backed up for it. |
| `pending` | object | Only for a session on this machine not fully backed up: `bytes` still to send, `inRegistry` (whether the registry holds part of it), `fromFile` (the registry has none of it, so the row was made from the file and has no title or counts), `path`, `changedAt`. |

When the registry cannot be asked (not signed in, unreachable), the array still
lists this machine's pending sessions, the error object goes to standard error,
and the exit code is `1`.

## `sessions status`

One record per transcript on this machine, sessions and subagents, most recently
changed first. As in the table, only pending transcripts (and ones the registry
holds differently) are listed unless you pass `--all`.

| Field | Type | Meaning |
|---|---|---|
| `id` | string | The transcript's [id](#ids). |
| `harness` | string | The harness. |
| `kind` | string | `session` or `subagent`. |
| `parentId` | string | For a subagent, the `id` of its session. |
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
| `id`, `harness`, `kind`, `parentId`, `path` | | As in [`sessions status`](#sessions-status). |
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
| `transcriptId` | string | The [id](#ids) of the transcript the message is in: the session's, or a subagent's for what ran inside it. |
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
`registry_unreachable` error object follows on standard error, with exit code `1`.

### The session record

The first line, `type` `session`, describes the session and the skills and custom agents it used.
It comes before the first message (once the download has started), so read it
with `head -n 1`, or skip it with `select(.type != "session")`.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `session`. |
| `transcriptId`, `harness` | string | As in the message records. |
| `session` | object | The [`sessions list` record](#sessions-list) of the session. |
| `skills` | array | The skills it used, its subagents' included, earliest first used first. Absent when the registry cannot list them: it does not list `session-skills`, or the request failed. Empty when it used none. |
| `agents` | array | Your custom agents it delegated to, its subagents' included, earliest first used first. Never a built-in or plugin agent type. Absent when the registry cannot list them: it does not list `session-agents`, or the request failed. Empty when it used none of yours. |

Each skill has the fields `get_session_skills` gives (see [The MCP tools](#the-mcp-tools)):
`name` (a plugin's skill as `plugin:skill`), `uses`, `firstUsedAt`, `lastUsedAt`,
`skillId` and `version` when it matched one of your registry skills,
`versionInferred` (`true` when `version` is present: it is inferred from when
versions were pushed), `deleted` (since deleted from the registry) and
`currentName` (the skill's name now, which differs from `name` once it was
renamed; absent when it matched none, or from a registry too old to say). It adds:

| Field | Type | Meaning |
|---|---|---|
| `installedHere` | boolean | A skill of its current name (`currentName`, else `name`) is installed on this machine: a personal skill, or a project skill of the folder the command ran in when that folder is the session's project. Absent for a plugin's skill, which is not looked for, and when the skills on this machine (or the folder's project) could not be read. |

Each agent has the registry's fields: `name`, `uses`, `firstUsedAt`,
`lastUsedAt`, `agentId` (absent once deleted), `projectId` (absent for a
personal agent), `version` with `versionInferred: true` (the newest version
pushed by the time the session ended; absent when none was), `deleted` and
`currentName` (the agent's name now, which differs from `name` once it was
renamed; absent once deleted, or from a registry too old to say). A name another
agent took over after the session reads as `deleted: true`, never as that agent.

## `memories list`

One record per memory file, by project name and then path, followed by one per memory
folder on this machine that was skipped. `type` tells them apart.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `file`, or `skippedFolder` for a folder that could not be matched to a project of its own. |
| `id` | string (UUID) | The file's id in the registry, which never changes and which `memories show --id` takes. Absent for a file only on this machine, and from a registry without `memory-file-ids`. |
| `projectId` | string (UUID) | The project. Absent when the registry has no such project yet or was not asked. |
| `project` | string | The project's name, or its folder's name when the registry was not asked. |
| `path` | string | The file's path in the project's memory folder, which `memories show` takes. |
| `versions` | integer | How many versions the registry keeps, numbered from 1, or after the erased ones for a file created again after an erase. Absent when it has none of the file or was not asked. |
| `updatedAt` | time | When the registry last recorded a change to the file on any machine. Absent as for `versions`. |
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
| `state` | string | Only for a file on this machine: `backedUp`, `new`, `changed`, `deletedHere` (and the registry not told yet), `tooLarge`, `conflictCopy`, or `missing` (synced once, but the registry does not hold that version). |

When the registry cannot be asked, the array still lists this machine's files, the
error object goes to standard error, and the exit code is `1`. A state other than
`backedUp` is not an error.

## `skills list` and `agents list` {#skills-list-and-agents-list}

One record per skill or agent, in the order of the table. A record compared with the
registry carries `state` and the versions. A record read from this machine alone,
with `--local` or because the registry could not be asked, has neither.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `skill` or `agent`. |
| `name` | string | The skill's or agent's name, which the other commands take. |
| `harness` | string | The harness the copy here belongs to. Absent when the registry was not asked. |
| `scope` | string | `global` or `project` for a skill, `personal` or `project` for an agent. |
| `project` | string | The project's name, for a project item. Absent when the registry was not asked. |
| `state` | string | `upToDate`, `notInstalled`, `updateAvailable`, `localChanges`, `changedBoth`, `localOnly`, `removedInRegistry`, `conflict` or `otherProject`, as the table's This machine column says them. |
| `registryVersion` | integer | The registry's current version. Absent when it has none. |
| `localVersion` | integer | The registry version this machine last synced. Absent when unknown. |
| `path` | string | The copy on this machine: a skill's folder, an agent's file. Absent when it is not here. |
| `file` | string | Agents only: the file's path relative to the agents folder. |
| `description` | string | The description, from the registry or, when it was not asked, from the copy here. |
| `note` | string | Why it is a conflict, whose it is, or what happened to it in the registry. |

When the registry cannot be asked, the array still lists this machine's items, the
error object goes to standard error, and the exit code is `1`.

## `skills show` and `agents show` {#skills-show-and-agents-show}

One JSON object. From the registry its text is redacted; with `--local` it is this
machine's file as it is.

| Field | Type | Meaning |
|---|---|---|
| `type` | string | `skill` or `agent`. |
| `name` | string | The name. |
| `scope` | string | `global` or `project` for a skill, `personal` or `project` for an agent. |
| `project` | string | The project's name, for a project item read from the registry. |
| `version` | integer | The version shown. Absent with `--local`. |
| `redacted` | boolean | `true` when read from the registry, else absent. |
| `path` | string | With `--local`: the skill's folder or the agent's file. |
| `file` | string | Agents only: the path relative to the agents folder. |
| `description` | string | Agents only: the description. |
| `content` | string | Agents only: the file's text. |
| `files` | array | Skills only: one object per file, `SKILL.md` first by path order, with `path`, `size` in bytes, and `content` as text, or `binary: true` and no content for a file that is not text. |

## `memories show`

| Field | Type | Meaning |
|---|---|---|
| `id`, `projectId`, `project`, `path` | string | As in [`memories list`](#memory-list). `id` is the file's own: when `--id` named an id absorbed into another file, this is that file's. |
| `version` | integer | The version shown. |
| `current` | boolean | Whether it is the file's current version. |
| `machineId`, `machineName` | string | The machine that first sent this version. `machineName` is absent once it is no longer registered. |
| `deletedEverywhere` | boolean | `true` when every machine that had the file deleted it, else absent. |
| `content` | string | The file's text, with secrets redacted by the registry. |

## `clusters list` and `clusters show` {#cluster-list-and-cluster-show}

`list` prints an array of clusters by name, and `show` prints one.

| Field | Type | Meaning |
|---|---|---|
| `id` | string (UUID) | The cluster. A rename keeps it. |
| `name` | string | Its name. |
| `createdAt` | time | When it was created. |
| `skills`, `agents` | array | The personal skills and personal agents in it: `id` and current `name` for each. |
| `projects` | array | The projects in it, in the same form. Each brings its own skills, agents and memory, which are not listed here. |

## `configs list` and `configs show` {#config-list-and-config-show}

`list` prints `{"snapshots": [...]}`, one record per machine's snapshot:

| Field | Type | Meaning |
|---|---|---|
| `machineId` | string (UUID) | The machine. |
| `machineName`, `operatingSystem` | string | As the machine registered itself. |
| `harness` | string | `claude-code`. |
| `version` | number | The current version. |
| `entries` | number | How many entries it has. |
| `size` | number | Its size in bytes, files included. |
| `documentHash` | string | SHA-256 of the canonical document, uppercase hex. The same entries always have the same hash. |
| `pushedAt` | time | When the current version was pushed. |
| `thisMachine` | boolean | Whether it is this machine's. |

With a registry that has named configurations, `list` adds `"configurations": [...]`, one record per configuration:
`id`, `name`, `harness`, `version`, `entries`, `size`, `documentHash` and `pushedAt`, as for a snapshot. The key
is missing when the registry has none to list because it is too old for them.

`show` prints one version: `machineId`, `machineName`, `operatingSystem`, `harness`, `version`, `documentHash`,
`pushedAt`, `redacted` (always `true`) and `document`. The document is the registry's format 1:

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
lacks: `key`, `secretType` (when the pattern is known) and `source`. Without Claude Code on this machine, standard error
holds `unknown_harness`.

## `search`

One record per hit, best match first. Every field but the snippet comes from the
registry's own records, and the title and snippet are redacted by the registry.

| Field | Type | Meaning |
|---|---|---|
| `kind` | string | `session` (a session or a subagent), `memory` or `agent`, as `--kind` takes them. |
| `id` | string | For a session, its [id](#ids), which `sessions show` takes. Memory has no `id`: `projectId` and `path` name it. |
| `harness` | string | For a session, the harness. |
| `parentId` | string | For a subagent, the `id` of its session. |
| `title` | string | For a session, its title or first prompt. |
| `path` | string | For memory, the file's path in the project's memory folder, for example `dns.md`. |
| `name` | string | For an agent, its name, which MCP `get_agent` takes. |
| `version` | number | For an agent, its current version, the one matched. |
| `description` | string | For an agent, its description. |
| `projectId` | string (UUID) | The project. Absent for a session not filed under one yet, or a personal agent. |
| `project` | string | The project's name. |
| `machineId` | string (UUID) | For a session, the machine it came from; for memory, the machine that sent the version matched. Absent for an agent. |
| `machineName` | string | That machine's name. |
| `date` | time | For a session, its latest activity; for memory, when the file last changed; for an agent, when its current version was pushed. |
| `snippet` | string | The text around the match, with each matched word between `«` and `»`. It can hold line breaks. |

No match is an empty array, `[]`, with exit code `0`. A registry that does not
offer search (it does not list `search` in its `/v1/meta` capabilities, or answers
`404`) is `registry_incompatible`.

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

`protostar update` reads this from the version it installed, so these fields are a
contract between versions.

## Errors

When a command fails, standard error holds one object:

```json
{"error":{"code":"not_signed_in","message":"Not logged in to https://registry.example. Run `protostar auth login` first."}}
```

`code` is stable: branch on it. `message` is for people and may change. Some
codes add fields of their own, listed below.

| Code | Meaning | Commands |
|---|---|---|
| `invalid_registry` | The registry URL (from `--registry`, the environment or the saved default) is not usable. | all |
| `unknown_harness` | `--harness` names no harness that keeps sessions. | `sessions` |
| `not_signed_in` | No sign-in is stored for the registry. Run `protostar auth login`. | `sessions list`, `show`, `push`, `status --verify`; `memories list`, `show`; `clusters list`, `show`; `search` |
| `session_expired` | The sign-in expired and could not be refreshed. Run `protostar auth login`. Also when the access token in `PROTOSTAR_TOKEN` cannot be used, or the credentials file could not be read; the message says why. | as above |
| `registry_unreachable` | The registry did not answer, or refused or failed the request. | as above |
| `registry_incompatible` | The registry speaks an API version this protostar does not, or is too old to offer the feature: it does not list the capability in `/v1/meta` (the message reads "This registry is too old for …"), or, listing none, answered `404`. The sessions commands need `sessions`, `status --verify` also `transcript-lookup`, `memories list` needs `memory`, `search` needs `search`. The cluster commands need `clusters` and refuse a registry that lists none. `memories show` refuses a registry that does not list `memory-redacted-read`, even one that lists none. The MCP tools refuse a registry that does not list theirs, even one that lists none: `get_session` needs `redacted-read`, `get_session_skills` needs `session-skills`, `get_memory` needs `memory-redacted-read`, `get_agent` needs `agent-content`, and `search --kind agent` (or MCP `search` with `kind: agent`) needs `agent-search`. See [Troubleshooting](troubleshooting.md#registry-too-old). | as above |
| `read_only_token` | The access token in use is read-only, so there is no push. | `sessions push` |
| `access_token_in_use` | `PROTOSTAR_TOKEN` is set, or the machine is signed in with an access token, and an access token cannot manage access tokens. | `auth token list` |
| `refused` | The registry refused or failed the request; the message says why. | `auth token list`; `clusters list`, `show` |
| `not_found` | No transcript has that id, and no session id starts with it. Run `protostar sessions list`. For `memories show` and `get_memory`, no project with memory matches (the error adds `projects`, those that have memory), or it has no file at that path (or no such version). For `get_agent`, you have no agent of that name (in that project), or no such version. For `clusters show`, you have no cluster of that name. | `sessions show`; `memories show`; `clusters show`; MCP `get_session`, `get_session_skills`, `get_memory`, `get_agent` |
| `ambiguous_id` | More than one session id starts with the id given. The error adds `candidates`: up to 10 objects with `id`, `harness`, `title` and `lastActivityAt`. Give more of the id. | `sessions show`; MCP `get_session`, `get_session_skills`, `get_session_agents` |
| `invalid_argument` | A tool argument is out of range or malformed, such as `limit` 500. | MCP tools |
| `ambiguous_project` | The project name matches more than one project with memory. The error adds `projects`: objects with `projectId`, `project` and `files`. Give the id. | `memories show`; MCP `get_memory` |
| `ambiguous_agent` | More than one of your agents has that name (a personal and a project agent, or several projects). The error adds `agents`: objects with `name`, `projectId`, `project` and `version`. Give `project`. | MCP `get_agent` |
| `incomplete` | The push ran, but some transcripts failed or were left part way; their records say which. | `sessions push` |
| `interrupted` | Stopped with Ctrl+C. Nothing is lost; push again to carry on. | `sessions push` |

A misplaced or unknown option is refused before the command runs, as text on
standard error with exit code `255`, whether or not `--json` is given.

## Exit codes

| Code | Meaning |
|---|---|
| `0` | Success. For `sessions status`, everything is backed up. |
| `1` | An error (with an error object), or for `sessions status` and `protostar status`, something pending or needing attention (no error object). |
| `130` | `sessions push` was stopped with Ctrl+C (`interrupted`). |
| `255` | The command line was refused (an unknown or misplaced option, or an invalid value such as `search --kind other`). |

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
`project`, `files` (each with `path`, `version`, `machineId`, `machineName`,
`deletedEverywhere` when set, `content`, and `truncated` when cut) and `omitted`
(paths that did not fit), and `get_agent` gives `name`, `projectId`, `project`,
`version`, `description`, `path`, `pushedAt`, `content` (the whole file) and
`truncated` when cut. A failed call is a tool error whose text is the
[error object](#errors).
