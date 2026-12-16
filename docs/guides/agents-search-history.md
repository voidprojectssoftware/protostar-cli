---
sidebar_position: 4
title: Let your agents search your history
---

# Let your agents search your history

Your coding agent can search everything you have backed up, from every project
and machine, and read how past work was done: "find the session where we added
the EF Core migration and do it the same way", or "what did we learn about DNS
records in the homelab repo". `protostar mcp` gives the agent the registry's MCP
tools, signed in as this machine. Against a current registry those read and
change everything the registry keeps (skills, agents, memory, sessions, clusters,
projects and configurations); against an older one they only read your sessions,
memory and agents.

## Before you start

- Protostar is set up and signed in on this machine (`protostar setup`, or
  `protostar auth login`). The server uses that sign-in and the same registry the
  other commands use.
- Your sessions and memory are backed up (`protostar sessions push`,
  `protostar memories push`, or the capture hooks do it as you work).
- The registry is recent enough: it lists `search`, `redacted-read`,
  `session-skills` and `memory-redacted-read` in its capabilities, and for your
  custom agents, `agent-search` and `agent-content`. A tool that needs one the registry
  lacks says so instead of answering.

## Add the server to Claude Code

```console
$ claude mcp add --scope user protostar -- protostar mcp
Added stdio MCP server protostar with command: protostar mcp to user config
$ claude mcp list
protostar: protostar mcp - ✔ Connected
```

`--scope user` makes it available in every project. To use a registry other than
your default, pass it to the server:
`claude mcp add --scope user protostar -- protostar mcp --registry https://registry.example`.

Other MCP clients start it the same way: the command is `protostar mcp`, and it
speaks MCP over standard input and output.

## What it serves

When it starts, `protostar mcp` asks the registry what it can do.

**A registry that lists `mcp-endpoint`** serves MCP itself, at `/mcp`. Then
`protostar mcp` passes every request through to it, so your agent sees exactly
the tools the registry lists (`claude mcp list` shows them once connected), with
the registry's descriptions, and gets new ones as the registry gains them. Each
tool says whether it reads, changes or deletes. A delete removes one item, and
only when its `confirm` argument names it in full (the memory file's whole path,
the skill's `project/name`, the session's whole id); the matching `preview_delete_`
tool says first what would go.

The one argument it changes is `project: "."`: it becomes the id of the project
of the folder the agent runs in, which the registry cannot see. A folder nothing
was backed up from yet has no project, and the call says so.

It signs in as this machine. A stored access token is sent as it is. A browser
sign-in from `protostar auth login` holds a second token, for `/mcp` only, from
the same browser visit; a sign-in from an older protostar has none, and the
server then serves the local tools below and tells the agent (and standard error)
to run `protostar auth login` again. Restart the agent afterwards: it keeps the
tools it started with.

What the agent writes through a browser sign-in is recorded as this machine's
when the registry lists `mcp-machine`: each request names the machine in the
`Protostar-Machine` header, registering it with the registry first if it is
not yet. Against a registry without `mcp-machine`, or when the machine cannot
register, writes are filed under the sign-in (**protostar-cli** among the
connected apps in `protostar machines`) as before.

**An older registry, or one that is not answering when the agent starts,** gets
the local tools below, which only read.

## Without the CLI

On a machine without protostar, or for a client other than Claude Code, add the
registry's endpoint directly. With an access token
(`protostar auth token create --name NAME` on a machine that is signed in):

```console
$ claude mcp add --transport http protostar https://registry.example/mcp --header "Authorization: Bearer protostar_pat_..."
```

Or sign in with the browser as the registry's own MCP client:

```console
$ claude mcp add --transport http --client-id protostar-mcp protostar https://registry.example/mcp
```

Neither resolves `project: "."`: name the project instead.

## The local tools

These are the tools `protostar mcp` serves against a registry without `mcp-endpoint`.
The registry's own `search`, `list_sessions`, `get_session`, `get_session_skills`,
`get_session_agents`, `get_memory` and `get_agent` take the same arguments and
return the same fields.

| Tool | Arguments | What it returns |
|---|---|---|
| `search` | `query`, and optionally `kind` (`session` or `memory`, or `agent` to search your custom agents instead), `project` (an id, text in its name, or `.` for the project of the folder the agent runs in) and `limit` (1 to 100, default 20) | Hits, best first: each with `kind`, `id` (the registry's id for the session, memory file or agent), a session's `key` and `title` or memory `path`, `project`, `machineName`, `date` and a `snippet` with the matches between « and ». The same as `protostar search --json`. With `kind: agent`, each hit is one of your custom agents (Claude Code subagent definitions) by what its file says, with `name`, `version`, `description` and `project`, for `get_agent`. Agents are only searched when asked for. |
| `list_sessions` | Optionally `project`, `machine` (a machine id), `since` (an ISO 8601 date or time) and `limit` (1 to 100, default 25) | Backed-up sessions, newest activity first, as `protostar sessions list --json` prints them. Sessions not backed up yet are not listed. |
| `get_session` | `id` (a whole id or enough of its start), and optionally `full` and `offset` | The session's record and its messages in order: prompts, replies and tool calls, each with an `index`. With `full`, also tool inputs and results, and each subagent's conversation where it ran. The records are those of `protostar sessions show --json`. |
| `get_session_skills` | `id` (a whole id or enough of its start) | The session's record and the skills it and its subagents used, earliest first: `name`, `uses`, `firstUsedAt`, `lastUsedAt`, and the registry skill it matched (`skillId`) with `version` and `versionInferred: true`. A transcript records only a skill's name, so the registry infers the version as the newest one pushed by the time the session used it; with none pushed by then, `version` is absent. A plugin skill (`plugin:skill`) matches no registry skill. `deleted: true` marks a skill since deleted. |
| `get_session_agents` | `id` (a whole id or enough of its start) | The session's record and your custom agents it and its subagents delegated to, earliest first: `name` (as the session called it), `currentName` (the agent's name now, the one `get_agent` takes; it differs once the agent was renamed), `uses`, `firstUsedAt`, `lastUsedAt`, `agentId`, `projectId` (absent for a personal agent) and `version` with `versionInferred: true`, inferred as the newest version pushed by the time the session ended. Built-in and plugin agent types are never listed. `deleted: true` marks an agent since deleted, or a name another agent took over after the session. Needs a registry that lists `session-agents`. |
| `get_memory` | `project` (an id or text in its name), and optionally `path`; or `id` alone, a file's id | The project's memory files as the registry has them now: `id`, `path`, `version`, the machine that wrote it, `writtenAt` (when it was written on that machine, from a registry that lists `memory-written-at`) and its `content`. With `id`, the one file it names wherever it is filed now (needs `memory-file-ids`). |
| `get_agent` | `name`, and optionally `project` (an id or text in its name), `personal` (`true` for the personal agent) and `version` | One of your custom agents as the registry has it: `name`, `projectId`, `project`, `version`, `description`, `path` (in the agents folder), `pushedAt` and `content`, the whole Markdown file. When the name is both a personal and a project agent, or in several projects, pass `personal: true` for the personal one (in `~/.claude/agents`) or `project` for a project one; `personal` and `project` are not given together. Without either, the error `ambiguous_agent` lists the candidates, each with the `arguments` that read it (`{"name": ..., "personal": true}` or `{"name": ..., "project": "<projectId>"}`). Installing an agent stays a CLI action. |

A typical exchange: the agent calls `search` with "EF Core migration", takes the
`id` of the session hit, calls `get_session` with it to read the prompts,
replies and tool calls in order, and `get_session_skills` to see which skills it
used, so it can repeat the approach with the same ones. To delegate the way it
did before, it calls `get_session_agents` with the same `id` to see which of your
agents the session used, then `get_agent` with each one's `currentName` (and
`personal: true`, or `project` set to its `projectId`, when the name is in more
than one scope) to read the agent's definition. To find an agent for new work, it
calls `search` with `kind: agent` and what the work needs (for example "review
migrations"), then `get_agent` with the hit's `name`.

## Secrets stay redacted

Everything a tool returns was redacted by the registry first. A token, key or
password the registry recognises reads as `[redacted:<type>]`, for example
`[redacted:github-token]`, in search snippets, in transcripts and in memory. The
server refuses to read sessions or memory from a registry that cannot redact them.

## How much one call returns

An agent's context is finite, so one result is at most 80,000 characters of JSON
(about 20,000 tokens, under Claude Code's default limit for one tool result).

- **A long session comes in pages.** When `get_session` returns `nextOffset`, call
  it again with `offset` set to that value for the next messages. A text longer
  than 4,000 characters (a long reply, tool result or tool input) is cut, and its
  message has `truncated: true`.
- **A large memory folder** returns as many files as fit, in path order, and names
  the rest under `omitted`; read those one at a time with `path`.

## When a call fails

A failed call is a tool error, never a crash: the server keeps running. Through
the registry's endpoint, the error text is the registry's problem (`type`,
`title`, `status`), the same `type` the HTTP API returns; `protostar mcp` adds
`folder-project-unknown` (for `project: "."` in a folder with no project yet) and
`registry-unreachable`.

From the local tools, the error text is the same object `--json` writes, with the
same codes, so an agent can branch on `code`:

```json
{"error":{"code":"not_signed_in","message":"Not signed in to https://registry.example. Run `protostar setup` to sign in and set this machine up."}}
```

The codes are listed in [JSON output](../reference/json-output.md#errors). The
tools add `invalid_argument` (an argument out of range, such as `limit` 500) and
`ambiguous_project` (a `get_memory` project name that matches more than one
project; the error lists them under `projects`).
