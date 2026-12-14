# 0002. One verb set for every resource type

- **Status:** proposed 2026-12-12. Question 1, deleting a session, was decided by the owner on 2026-12-13 and is
  built (protostar-cli#166). Question 2, whether deleting memory erases its versions, is still open (see the end).
- **Date:** 2026-12-12
- **Issue:** protostar-cli#156, for epic protostar-cli#153 (E8). Informs protostar-cli#34 (E4, harness
  configuration) and protostar-cli#159 (clusters).

## Context

The owner wants "crud interactions with every resource type that we have in the system", and wants the CLI to stay
small. The commands grew one module at a time and do not line up. Checked against `Program.cs` and the settings
classes at 2bcc15b:

| Resource | Commands today | Correction to the list in the issue |
|---|---|---|
| skills | `push`, `remote`, `pull`, `rename`, `delete`, `dismiss` | There is no `list`. Bare `protostar skills` lists this machine's skills, offline. |
| agents | `push`, `remote`, `pull`, `rename`, `delete`, `dismiss` | There is no `list`, and bare `protostar agents` only prints help. |
| memory | `push`, `status`, `pull` | None. |
| sessions | `push`, `status`, `list`, `show` | None. |

`remote` is already a list of both sides: it includes items that are "only here (not backed up)". `sessions list`
does the same, under the other name. `--json` exists on the sessions commands, `search`, `status` and
`project show`, and on nothing for skills, agents or memory. `protostar sync` (#152, PR #157) is treated as existing.

Protostar does not merge memory or decide how it is used (owner, #153). Nothing here adds a merge.

## Decision

**Every resource uses the same verbs with the same meaning, and a resource leaves a verb out only for a stated
reason.** There are eight shared verbs, plus `dismiss` and `status`, which stay where they are and do not spread.

Four rules hold everywhere:

1. **`push`, `pull` and `sync` move items between this machine and the registry. `create`, `edit`, `rename` and
   `delete` change the registry.** After the first three, this machine's copy follows by `pull`'s rules, so an
   unpushed local change is never overwritten.
2. **`delete` never deletes a local file.** The registry remembers the delete, so no push brings the item back by
   accident.
3. **A name means what it means to `push` today:** a skill's or agent's name, a memory file's path in its project, a
   session's id or a unique start of it, a configuration's name (or `--machine M` for a machine's snapshot), a cluster's name.
4. **Only `delete`, `config pull` and a `sync` that would change configuration ask first.** Scripts answer with `--yes`.
   (The third was added by cli#215, as registry ADR 0004 decided: a cluster that carries a configuration applies it on
   `sync` and `setup` after the same preview `config pull` shows.)

### The verb table

"Both" means it reads or changes the registry and this machine. "Planned" means the resource does not exist yet.

| Verb | `skills` | `agents` | `memory` | `sessions` | `config` (planned, E4) | `cluster` (planned, E9) |
|---|---|---|---|---|---|---|
| `list` | `skills list`: both. Replaces `remote` | `agents list`: both. Replaces `remote` | `memory list`: both. New | `sessions list`: both. Exists | `config list`: registry, one snapshot per machine and the named configurations | `cluster list`: registry |
| `show` | `skills show NAME`: registry. New | `agents show NAME`: registry. New | `memory show PATH`: registry. New | `sessions show ID`: registry. Exists | `config show NAME` or `--machine M`: registry | `cluster show NAME`: registry |
| `create` | `skills create NAME`: both. New | `agents create NAME`: both. New | `memory create PATH`: both. New | Absent (a) | `config create NAME`: registry, from `--from-machine M` or `--from FILE` (story 4.8); absent for a snapshot (b) | `cluster create NAME`: registry |
| `edit` | `skills edit NAME`: both. New | `agents edit NAME`: both. New | `memory edit PATH`: both. New | Absent (a) | `config edit NAME`: registry (story 4.8); absent for a snapshot (b) | Absent (c) |
| `rename` | `skills rename OLD NEW`: both. Exists | `agents rename OLD NEW`: both. Exists | Absent (d) | Absent (a) | `config rename OLD NEW`: registry (story 4.8); absent for a snapshot (b) | `cluster rename OLD NEW`: registry |
| `delete` | `skills delete NAME`: registry. Exists | `agents delete NAME`: registry. Exists | `memory delete PATH`: registry. New, see question 2 | `sessions delete ID`: registry. New, decided (question 1) | `config delete NAME` or `--machine M`: registry | `cluster delete NAME`: registry, never its members |
| `push` | `skills push`: local to registry. Exists | `agents push`: local to registry. Exists | `memory push`: local to registry. Exists | `sessions push`: local to registry. Exists | `config push`: local to registry (story 4.1) | Absent (e) |
| `pull` | `skills pull`: registry to local. Exists | `agents pull`: registry to local. Exists | `memory pull`: registry to local. Exists | Absent (f) | `config pull NAME` or `--machine M`: registry to local (stories 4.3, 4.8) | Absent (e) |
| `dismiss` | `skills dismiss NAME`: local. Exists | `agents dismiss NAME`: local. Exists | Absent (g) | Absent (g) | Absent (g) | Absent (g) |
| `status` | Absent (h) | Absent (h) | `memory status`: local. Exists | `sessions status`: local, and the registry with `--verify`. Exists | Absent (h) | Absent (h) |

Why each one is absent:

- **(a) A session is a record of what happened.** The harness writes it, and a hand-made or changed one would no
  longer be evidence. Its title comes from the transcript.
- **(b) A snapshot is a copy of one machine's real files.** Change the files and push. It is named by its machine.
  A named configuration (story 4.8, registry ADR 0004) belongs to no machine, so it has `create`, `edit` and
  `rename`: a bare name is always a configuration and a machine is always `--machine`, so neither reserves names
  from the other.
- **(c) A cluster has no file to open.** `cluster add` and `cluster remove` change its members.
- **(d) A memory file's path belongs to the harness,** and other notes and `MEMORY.md` point at it. Create the new
  file and delete the old one.
- **(e) A cluster exists only in the registry.** `protostar sync NAME` brings its members here.
- **(f) No one has asked to put a transcript back into a harness.** `sessions show` and the MCP tools read it from any
  machine.
- **(g) `dismiss` settles one question:** what to do with a skill or agent copy whose registry item is gone. Memory
  keeps such a copy without asking. The others have no synced local copy to settle.
- **(h) `list` shows each item's state,** and `protostar status` covers the machine. The two existing `status`
  commands stay because they work offline and exit `1` while anything is pending.

Verbs that belong to one resource are allowed only for something the shared set cannot say: `cluster add` and
`remove`, and `config diff` and `config secrets` from the E4 spec. E4's "apply" is `config pull`, with the preview and
confirmation that story 4.3 asks for. `sync` cannot preview, so it would report configuration as needing a decision.
The E4 spike (#148) can overturn either point.

Not covered: projects (`show`, `link` and `unlink` act on a folder, not on stored content) and access tokens
(credentials, #158).

### `list` and `remote`

`list` is the one listing verb. It shows registry items and items only on this machine, each with its state here,
which is what `remote` prints today. Signed out or offline, it lists what is here, says why the rest is missing and
exits `1`, as `sessions list` does. `list --local` on skills, agents and memory reads only this machine, offline, and
exits `0`.

`memory list` covers every project and shows which machines hold each file and at which version. It never compares or
combines their content. `--project <ID|NAME|.>` narrows it, with the meaning `search` gives it. `memory show`,
`create`, `edit` and `delete` take the same option and default to this folder's project, so a project does not need
to be checked out here.

### `show`

`show` prints the registry's current version, or `--version N` where a resource has versions. Secrets are redacted by
the registry, as in `sessions show`, and a registry that cannot redact that resource is refused. Use `pull` to get the
stored bytes.

### `create` and `edit` for files

A skill, an agent and a memory note are files, so both verbs open a text editor: `$VISUAL`, then `$EDITOR`. With
neither set, the command says so and changes nothing. `--from FILE` takes the content from a file, or from standard
input with `-`, and opens no editor. Without a terminal, `--from` is required.

**`create NAME`** starts from the smallest valid file (front matter with the name and a description to fill in, or an
empty note) and pushes it as "based on no version". For a skill or agent it refuses the same names `push --as` does: one
in use here or in the registry, or one deleted or renamed away. A memory path in use is refused too. A deleted one can
be created again and continues its version numbers.

**`edit NAME`** works on the registry's version, not on the local file:

1. If this machine's copy has unpushed changes, stop and say to push or drop them first, as `agents rename` does.
2. Download the stored bytes to a temporary file. Never the redacted text, which would save `[redacted:...]` over a
   real value.
3. Open the editor. An unchanged file ends here, with nothing sent.
4. Push with the downloaded version as its base, under the same checks as any push. If the registry moved on
   meanwhile, it refuses. The edited file is kept, its path is printed, and nothing is overwritten. `edit` has no
   `--force`.
5. This machine's unedited copy follows, by `pull`'s rules.

`skills edit` opens `SKILL.md`, or another file of the skill with `--file PATH`. Every other file is carried over
unchanged. A changed `name:` line is refused and points at `rename`. A project skill or agent is created or edited from
a checkout of its project, as `rename` works today. Memory commands never touch `MEMORY.md` on their own: `create` says
the index does not list the new file, and `memory edit MEMORY.md` changes it.

### `--json`

Every `list`, `show` and `status` takes `--json`, under the contract in
[JSON output](../../reference/json-output.md). The commands that have it today keep it, `sessions push` included. No
other command that changes something gets it: a script uses the exit code, then reads the result with
`show --json`.

### Confirmation

`delete` asks on every resource, and `config pull` asks after its preview, as does a `sync` or `setup` whose cluster
carries a configuration that would change this machine. Nothing else in the table asks.

- `-y` or `--yes` answers yes. This is how scripts skip the question, and it is the only way.
- Without a terminal and without `--yes`, the command changes nothing and exits `1`, as `skills delete` does today.
- `--force` never answers a confirmation. It keeps its one meaning, choosing a side in a conflict.
- A question names the item, its project, how many versions go, and what stays on this machine.

## Migration

No command is removed, and scripts written for the old names keep working.

| Old | New | What happens to the old one |
|---|---|---|
| `skills remote`, `agents remote` | `skills list`, `agents list` | Same command and options, names and `--version N` included. Left out of `--help`, with no warning printed. |
| `--global-only` (skills) | `--personal-only`, as agents have | Both accepted on every skills command. |
| `skills` with no subcommand | `skills list --local` | Unchanged. The other resources do not gain a default command. |

The one change under an old name is that `remote`, signed out or offline, lists this machine's items before it exits
`1`. Messages and docs that say `remote` move to `list` in the same change.

## Consequences

- Nine new commands across skills, agents and memory (`show`, `create` and `edit` for each), plus `memory list` and
  `memory delete`, two renames, and no new kind of verb to learn. `sessions delete` was decided as question 1
  recommends and is built (protostar-cli#166).
- **Registry work comes first for some of it.** Memory needs a write that names a project by id, belongs to no
  machine's folder, and refuses a stale base: today's push needs folder facts and accepts parallel edits. It also needs
  a delete marker on the file itself, because deletion is now recorded per machine. Skills need a redacted read. Agents
  and memory already have one. Each gets a capability, and the CLI refuses an older registry by name.
- The memory delete marker must survive a machine that lost its ledger and sends the old content again. Today, sending
  a deleted file again makes it present.
- `--project` still means a folder on skills and agents, and an id or name elsewhere. Changing it would break scripts,
  so it stays.
- ~~The MCP server stays read-only (ADR 0001). None of the changing verbs becomes a tool.~~ Replaced by registry ADR 0007
  (protostar-cli#226): the registry's `/mcp` serves the changing verbs as tools (writes, and deletes that name the item
  in full in `confirm`), read-only by token rather than by construction, and `protostar mcp` forwards to it.
- Output follows the style guide from #155 once it exists. It did not when this was written, so this record fixes
  no layout.

## Open owner questions

**1. May `protostar sessions delete ID` permanently delete a backed-up session?**

*Decided 2026-12-13, as recommended below.* The owner: "Yes, sessions can be deleted for good. It should require some
sort of confirmation." Built in protostar-cli#166 and the registry's `session-delete` capability.

It would be the first permanent deletion of session history. Skills and agents can already be deleted with all their
versions, but a session's registry copy is often the only one left once the harness or the machine is gone.
Registry ADR 0001 left deletion undecided.

*Recommended: yes, narrowly.* The main reason to delete a session is that it holds something that should not be kept,
so a hidden copy would miss the point.

- One session per command. No filters and no "delete everything older than".
- The question shows the title, project, machine, dates, size and number of subagent transcripts, says it cannot be
  undone, and says whether a local transcript exists.
- `--yes` works only with the full id, so a script cannot delete by a short prefix.
- The registry removes the session, its subagents, its search entries and its stored content. It keeps only the id, so
  the hooks, `sessions push` and `sessions push --verify` do not upload it again. Without that marker they would: the
  CLI treats a session missing from the registry as lost and sends it again.
- The local transcript stays. Backups of the registry made earlier still hold the session, and the command says so.

The cost is that a mistake is final once no local transcript is left. The alternatives are no delete at all, where
removing a secret means working on the database by hand, or a trash period, which is safer but keeps the content
after you asked for it to go.

**2. Does `protostar memory delete PATH` keep the old versions?**

*Decided 2026-12-13 (protostar-cli#164).* The owner: "Yes, for memory delete. We can keep old versions. But we should
make it ability to delete all versions." So there are two forms:

- `protostar memory delete PATH` keeps the versions, as recommended below. Its question says the versions and anything
  secret in them stay, and points at the second form.
- `protostar memory delete PATH --all-versions` erases every version for good: their content, their search entries and
  the machines' copies in the registry. Only a marker stays (the path, the version numbers used and a hash of each erased
  content), so no machine uploads the file again: a push of the path, or of any erased content, is refused. Its
  question says it cannot be undone. This is the route for a secret written into a note.

Both ask every time, take `--yes`, and delete no machine's local file; both questions say so. A deleted file comes back
with new content, from a push, `memory edit` or `memory create`; content it already had does not bring it back, from a
machine with or without a ledger. An erased file comes back only by `memory create`, numbered after the erased
versions, so no machine that remembers an old number takes the new file for it.

*Recommended: yes, keep them.* That is the rule memory push already follows: a deletion is a marker and the registry
never drops the file. `list` and `pull` stop offering it, `show --version N` still reads it, and a later edit on any
machine brings it back. The cost is that a secret written into a note stays in the registry after the delete, and the
command has to say so. The alternative is to erase every version, as `skills delete` does. That gives one meaning of
`delete` everywhere, at the price of a second kind of permanent loss.


## Options considered

- **Keep both `list` (this machine) and `remote` (registry).** Rejected: two verbs for one question, and
  `sessions list` already answers it for both sides.
- **`edit` opens the local file.** Rejected: any editor does that today and `push` sends it. It also cannot reach an
  item that is not on this machine, which is the case memory needs.
- **No `create`, only `edit` on a new name.** One verb fewer, but a mistyped name would silently start a new item, and
  clusters need `create` anyway.
- **Generic commands (`protostar delete skill NAME`).** Rejected: every existing command would move.
