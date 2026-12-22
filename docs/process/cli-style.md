# CLI style

How `protostar` output looks and reads. Read it before adding or changing anything a person sees in a
terminal. The colours and symbols live in `src/Protostar.Cli/Theme.cs`, the mark in `Mark.cs`. Use those,
never a literal colour name.

The aim is output you can scan: what happened, what needs you, what to type. Decoration that does none of
those is bloat.

## Palette

| `Theme` | Colour | Use it for |
|---|---|---|
| `Accent` | Brand violet `#875fd7`; plain magenta where there are only 16 colours | Names (projects, harnesses, people) and commands to copy |
| `Ok` | The terminal's green | Done, up to date |
| `Warn` | Amber `#af5f00`; plain yellow with 16 colours | Skipped, kept, needs a decision |
| `Fail` | The terminal's red | Failed, refused |
| `Muted` | The terminal's grey | Paths, URLs, notes in parentheses |

The website's violet (`#b79cf5`) is too pale to read on a white terminal. This one is the same hue, darker, at
about 4.5:1 on both black and white, as is the amber. Colour is never the only signal: the words must say
the same thing without it.

## Symbols

One at the start of a step line, a closing line and a plan's headline and question, nowhere else.

| `Theme` | Symbol | ASCII | Means |
|---|---|---|---|
| `Done` | `✓` | `+` | Done, or nothing to do |
| `Decision` | `?` | `?` | Only you can choose |
| `Warning` | `!` | `!` | Skipped or left out |
| `Failed` | `✗` | `x` | Failed |
| `Star` | `✦` | `*` | A milestone: something real happened, and nothing is left to you (see Voice). Also the headline of a plan (see Plans). In the accent |
| `NothingYet` | `-` | `-` | Not available yet, or not meant to happen here, such as a backup with a read-only access token |

They appear only on a terminal with colour on. Piped output, hook runs and `NO_COLOR` get none, and `--json`
and `mcp` have neither symbols nor colour. The ASCII column is used when the terminal's encoding is not
Unicode, on the Linux console, and on Windows outside Windows Terminal and editors that set
`TERM_PROGRAM`, because conhost's fonts lack the glyphs.

## The mark

`Mark.Print` draws the Void Projects constellation from a new random seed, sixteen columns by eight rows, with a
few short lines of text beside it: seven to nine stars, one of them brighter, joined by thin violet lines, and a
few faint stars where there is room. It has no frame; do not add one.

Bare `protostar` puts beside it the version, the tagline (`CliInfo.Tagline`, broken to fit by `Mark.Fit`) and the one
command to run next: `protostar setup --registry URL` on a machine with no sign-in, which is the first-run welcome and
names how to point at a registry (council wave 6), otherwise `protostar sync`. Text beside the mark fits in `Mark.TextWidth` columns.

It appears in four places: bare `protostar`, `protostar --version`, the end of a `setup` in which nothing
failed, needs a decision or was skipped (other than what `NothingYet` marks), and the page the browser shows after a
sign-in that came back (the owner asked for this one, cli#405). Do not add a fifth. In the terminal it follows the
rules for symbols, and a terminal narrower than 72 columns, or than the mark and its longest line (`Mark.Needs`), gets the text alone. `--version` anywhere but a terminal
prints the bare version and nothing else, because scripts read it.

The sign-in page (`Auth/SignInPage.cs`) is what the loopback listener serves to the browser at `/callback`: the
CLI's lines in a dark terminal panel, in `Theme`'s colours, the mark beside them on success only. It draws the mark with
`Mark.Draw` from a new seed and turns that markup into HTML spans with `MarkupHtml`, so there is one drawing. A failed
sign-in gets `✗ Sign-in failed.` and no mark, as a failed `setup` does. The page is self-contained (inline CSS, no
script, font or image, and a `Content-Security-Policy` that allows only inline style), passes WCAG AA on its black
panel, and never shows anything from the callback URL.

Tests draw it with a fixed seed through `Mark.Draw`.

## Layout

- **A step is one line:** `Skills: done. Pushed: 1 backed up. Pulled: 2 installed.` Items that changed
  follow, one per line, indented two spaces.
- **Leave out zeros.** `Theme.Counts` does. When nothing moved, say so in a few words: `Nothing to push or pull.`
- **Say each thing once.** When a summary follows, as in `sync`, the steps say what moved and the summary says
  what is left to the user. Name a few items, then count the rest and give the command that lists them.
- **Every decision keeps its command,** one per line, with what it does after it.
- **Commands and paths are never wrapped.** Print a line that has one with `Theme.Line`. Plain sentences may use
  `AnsiConsole.MarkupLine`, which wraps at spaces. A word wider than the line is never split, by any line of text:
  `Program` installs `WholeWordsConsole`, so a path in a sentence moves to a line of its own, keeps its indent, and runs
  past the edge whole rather than breaking mid-word (council wave 5). `sessions show` wraps the same way.
- **A bare group does the obvious read-only thing** (`BareGroups`): `protostar agents` lists, as `protostar skills` does.
  A group with nothing obvious to list (`auth`) prints its help. Both exit 0.
- **End with one closing line** that says where things stand. A milestone ends with its block instead (see Voice).
- **Errors and warnings go to standard error, the rest to standard output** (council wave 6), so a script that reads
  standard output gets only data. `Program` installs `ErrorLines`, the one place the stream is chosen: a line of text
  whose first visible text is in `Theme.Fail` or `Theme.Warn` goes to standard error. Start an error or warning line that
  way, as the symbols already do: `{Theme.Failed}[{Theme.Fail}]Not sent:[/] ...`, or on a pipe `[{Theme.Fail}]...[/]`. The
  lines right after it that carry it on, indented or opening muted or with a command in the accent, go with it. A
  question (`Theme.Decision`) and a table, even with a red cell, stay on standard output. `--json` writes standard output
  itself and is not affected.
- Tables are for lists of items with the same fields. Build every one with `CliTable` (see Tables).

## Tables

Every table is a `CliTable` (`src/Protostar.Cli/CliTable.cs`), never a bare Spectre `Table`: Spectre fits a table to
the width by wrapping every cell, a letter at a time, so ids came out split over two lines (#255). The policy lives
there, in one place, and the unit tests in `CliTableTests` hold it.

- **How wide:** `COLUMNS` when it is set, on a terminal or not. Output that is not a terminal and has no `COLUMNS`
  gets 160 columns, not Spectre's 80: a script, a log or an agent (Claude Code captures every command it runs) does
  not wrap, and 160 holds the widest list, `sessions list`, with full titles and projects, leaving out at most
  the harness. A terminal keeps its own width.
  `Program.cs` sets it once, for all output.
- **No cell wraps.** Each column says how it gives way:
  - `Whole` (the default): names, ids, versions, dates, counts and short states. Never shortened or split.
  - `Text`: titles and descriptions, cut at the end with `…`. Give it a `max` so a long one does not take a wide
    terminal.
  - `Path`: paths, and names read from their end such as a project, cut at the start from a separator:
    `…/acme-web/.claude/skills/x`. Write the home folder as `~` with `CliTable.FromHome`. `CliCell.Path` makes one
    cell of another column a path.
- **When it does not fit:** text and path columns that have a `drop` rank are shortened to their `min` first, lowest
  rank first. Then the column with the lowest rank is left out, and the layout starts again. Once nothing is left to
  leave out, the other text and path columns are shortened, the widest first. A table that still does not fit is drawn
  wider than the output rather than splitting an id. Give a drop rank to what can be done without (a harness that is
  always the same, a size, a count), and none to what identifies a row or what the command is for.
  A text or path column with no drop rank can give way earlier with `shortenAfter`: once every column ranked up to that
  is left out, it is shortened to its `min` before the next is left out. `sessions list` cuts the title and the project
  that way so an 80-column terminal keeps the machine (council wave 4), while the harness still goes before a title is cut.
- **Ids stay out of list tables.** A UUID under every name doubled each row and read as noise (council wave 3). A list
  shows them with `--ids`, and `--json` always has them.
- **Explanations go under the table.** A cell says what, in a few words: `other project ¹`. `table.Note(text)` returns
  that marker and prints the note, numbered, under the table, one line each, never wrapped, since a note may hold a
  command to copy. The same note on several rows is printed once, and a note only a left-out column used is left out
  with it. Where the terminal has no glyphs for it
  (`Theme.Glyphs`, as for the symbols), the marker is `[1]`.
- `--json` output never goes through `CliTable` and is not affected.

## Help

The root help opens with the tagline and `Start here: protostar setup`, above the usage (`GroupedHelp.Tagline` and
`StartHere`). Subcommand help has neither.

Spectre draws `--help`; `Theme.Help` gives it the palette, set once in `Program.cs`. `GroupedHelp` draws one part of
it: the root's commands, under headings (`GET STARTED:`, `YOUR RESOURCES:`, `FIND:`, `THIS INSTALL:`) named in
`Program.cs`. A new top-level command goes into one of them; one left out shows under `OTHER:`. Subcommand help is
Spectre's own flat list. Each root command is one line: its `HelpEntry` summary in `Program.cs`, a few words; its own help
keeps the full description (council wave 6: "with fewer words"). The root help ends with one line naming
`protostar --help --all`, which adds `ENVIRONMENT:`, the variables protostar reads, and `EXIT CODES:`, each in a few words
(`GroupedHelp.ExitCodes`); the whole contract is in `docs/reference/json-output.md`.

- **Every option is one line at 100 columns,** about 50 characters. What it means at more length goes in a section under
  the options, `HelpSections` in `Commands/`, keyed by the command's path (`setup`, `skills create`), and the option names
  it: `Go ahead without asking. See GOING AHEAD below.` `HelpLengthTests` draws every command's help at 100 columns and
  fails on an option that wraps, and holds the root help to a ceiling of lines.

- **Resource commands are plural** (`skills`, `memories`, `projects`), as in the registry's API. Each keeps its singular
  as a hidden alias (`WithAlias`), which works exactly the same and is never removed. Messages and docs use the plural.

- **Headings** (`USAGE:`, `OPTIONS:`) are bold.
- **Commands and examples,** what you type, are `Accent`.
- **Placeholders** for a value (`<NAME>`, `[OPTIONS]`, `<DIR>`) are `Muted`.
- **Option names** keep the terminal's colour, since Spectre has no style for them, and descriptions are plain.
- **Descriptions keep their full stops.** Most have more than one sentence, so write each as sentences, ending with one.
- **No mark,** not even at the root: it has its four places. Hidden commands (`IsHidden()`) stay out.
- Spectre wraps help at the terminal's width, so it reads at 80 columns. Piped and `NO_COLOR` help is plain text, and
  headings are bold only where output is `Theme.Decorated`, because `NO_COLOR` drops colours but not bold.

## Plans

Before a command writes or deletes something a person may not expect, it says what it is about to do. Every such place
draws it with `PlanView` (`src/Protostar.Cli/PlanView.cs`): setup's plan, the question about what another machine added,
the settings preview of `configs pull` (and setup's offer and `--settings-from`), and every delete that asks. Council
testers found files in their checkouts before they had seen that setup would put them there (wave 4).

```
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

- **A short headline with the star.** One sentence, the facts first: what is about to change, or "This deletes the skill
  x from the registry." Bold, after `Theme.Star`'s glyph.
- **Groups, each with a heading,** one per kind of place: from the registry, into a checkout (named), Claude Code, settings.
  A group with nothing in it is left out. `depth: 1` sets a group under the one before (a pull's entries under the
  settings they come from).
- **Each line is a count, then where it goes.** "5 skills", not five names; the destination beside it, muted and lined up,
  written with `PlanView.Path`: the home folder as `~`, a long path cut at its start. Details (a diff, what an entry is
  tied to) go under their line, indented further.
- **Settings in words.** A settings entry is a line of its own, named for people with its value summarised
  (`EntryWords`): `model  opus`, `permissions  7 allow, 3 deny`, `MCP server linear  http, https://…`, `CLAUDE.md  494 bytes`.
  Never raw JSON: testers read `{"deny":[...],"allow":[...]}` as noise (council wave 6). The summary never hides a change:
  every entry written keeps its line, and every held-back value is named. `--verbose` shows keys and full values.
- **Muted notes last:** what the plan leaves alone, and how to change that.
- **One question, last,** with `Theme.Decision`'s `?`, and the answers in the palette. Yes by default for a plan the person
  started (setup, new items); no by default for a delete or another machine's settings. Ask only through `PlanView.Ask`,
  only when there is someone to ask (`Terminal.CanAsk`), never with `--yes` or `--json`.
- **Something offered is a line that is off, never a second question.** Setup lists the one other machine's settings as
  "Also bring settings from old-laptop: off", with their preview, and the question says what each answer means on its own
  line: `Go ahead? y yes · s also bring old-laptop's settings · n stop [y/s/n] (y)` (`PlanView.Ask(question, also)`,
  `SetupPresenter.OfferQuestion`). Council wave 6: with the meaning only above a long preview, Jun "had no idea what `s`
  meant until I scrolled up". Council wave 5: a second question after the plan waited in a
  container, and Priya needed another command for her settings three waves running.
- **Without a question, the plan still prints,** so a log shows what was intended, and ends where the question would be with
  whether it goes ahead: "Going ahead: --yes was given." With no one to ask, only `--yes` goes ahead: setup ends its plan
  "Not going ahead without --yes." and its run with what was not written and the command that goes ahead (cli#352), as
  `configs pull` and the deletes do. A plan that writes nothing is not shown at all.
- **Decoration follows the symbols' rules.** On a terminal with colour, a muted rail (`│`) runs from the star to the
  question; with ASCII only, `*` and `|`. Piped or with `NO_COLOR` the same lines print indented, with no star, rail or
  styles, so the words line up the same.
- `--json` never shows a plan: `setup --json` puts it in the object as `plan`.

## Waiting

A command that talks to the registry says what it is waiting for, on one line of standard error:

```
✦ Looking for skills on https://registry.example
✦ Looking for skills on https://registry.example. Still waiting, 14 s
```

`Waiting` does all of it. Wrap the call in the command, not in the service:

```csharp
var result = await Waiting.ForAsync($"Looking for skills on {Waiting.Registry(settings.Registry)}", () => _pull.CompareAsync(request, cancellation));
```

- **Say what is happening and name the registry:** "Looking for", "Pulling", "Backing up", in the present tense, without
  a full stop. After ten seconds the line adds the time by itself.
- **It shows only when something is slow,** after 300 ms, and is gone before the result prints. Never add a "done" line.
- **Several steps:** `Waiting.Start`, then `Say` for each step, with a count when one is known, as `sync` does.
- **Print or ask in the middle only under `Waiting.Pause()`:** a finished step, a question, a progress bar, or a child
  process that shares the terminal. Otherwise the line is drawn over it.
- **It never shows** when output or errors are redirected, with `--json`, `NO_COLOR` or `TERM=dumb`. Hooks, `capture` and
  `mcp` do not use it. There is nothing to check in the command.
- **Every request has a timeout.** When one runs out, `RegistryEndpoint.NoteTimeout` records it and the command ends with
  what to try next.

The session backup is the one progress bar, because it alone knows how many bytes are left.

- **Never a bare time on a progress line.** `00:13:23` beside a bar reads as time spent: the owner took a 14-minute
  backup for a 10-hour one (#246). Say what it is, in words, with `TimeLeftColumn`: `about 13 min left`,
  `less than a minute left`, and nothing before there is a rate. It rounds to minutes because the estimate jumps.

## Asking

Every question goes through `Terminal` (`src/Protostar.Cli/Infrastructure/Terminal.cs`), and nothing else calls
`AnsiConsole.Confirm`, `AnsiConsole.Prompt` or reads `Console.IsInputRedirected`: `TerminalArchitectureTests` reads the
IL and fails the build on one that does (cli#321, cli#337).

- **`Terminal.CanAsk`** is whether there is a person to ask: nothing said not to, standard output is a terminal, and a
  person answers on standard input or on the terminal itself. A question on a piped standard output is read by a script,
  so never there. With standard input a pipe (`--token-stdin`), the answer is read from `/dev/tty` (`CONIN$` on Windows),
  as ssh and sudo do; where that cannot be opened (CI, cron), there is no one to ask. Check it before showing what a
  question is about, and never ask with `--yes` or `--json`.
- **`Terminal.CanType`** is whether a typed value or an editor can be had: `CanAsk`, with standard input the terminal
  itself. A secret or an editor never reads the terminal behind a pipe.
- **`--no-input`, `CI=true`, `PROTOSTAR_NO_INPUT=1` or an access token in `PROTOSTAR_TOKEN` say never to ask**
  (`Terminal.NoInput`), even on a terminal: a container started with `docker -t` has one, and waited at a question until
  it was killed (council waves 4 and 5). The token is how a container signs in, so it says the same. `--no-input` is
  global: `Program` takes it off the command line, so no command declares it.
- **`Terminal.Confirm(question, safeDefault)`** asks a yes or no. Give it the answer that changes nothing, or least:
  when it cannot ask, it takes that answer and says so on one line, `Back up now? No: the default, as --no-input was
  given.` A question with no safe default, such as a delete, checks `CanAsk` first and stops with what to pass instead.
- **`Terminal.WhyNotAsked`** ends that sentence: `Not deleted: confirmation is needed and {why}. Pass --yes to delete
  without asking.` It names the option or variable, or says there is no terminal to ask on.
- **`PlanView.Ask(question, yesByDefault)`** asks under a plan through `Terminal.Confirm`, so it never waits either: without a
  person to ask it prints the plan, then `Go ahead? Yes: the default, as CI is set.`
- **`Terminal.Choose(question, answers, default)`** asks for one of a few letters, only after `CanAsk`: a plan's third
  answer (`PlanView.Ask(question, also)`).
- **`Terminal.Prompt(prompt)`** shows any other prompt, only after `CanType`: a typed value has no default to take.
- **`Terminal.Secret(prompt)`** reads a secret typed after the prompt with nothing shown, only after `CanType`:
  `--token-stdin` with standard input the terminal (`TokenInput`, cli#352). A secret is never read from the terminal
  behind a pipe.
- **`Terminal.InputRedirected`** is standard input as data (`--token-stdin`, a hook's payload), never whether to ask.

## Words

- Short, plain sentences, in the present or past tense. Say "this machine", "the registry", "checkout".
- Put a command that sits inside a sentence in backticks.
- Something the user chose, such as a read-only access token, is not a warning. Say what it means once, and still
  say the run succeeded.
- "Already done", not "up to date, no changes were necessary".
- The space vocabulary is for things that need a name anyway: **registry**, **cluster**, **constellation**
  for the mark. Never rename an established command, or make a message harder to understand, for the theme.

## Voice

Crisp and confident, with a little warmth. Protostar sounds like a colleague who did the job and tells you how it
went: short sentences, the facts first, then what to type next. Not jokey or chatty, no exclamation marks, no emoji.
The warmth is in being clear about what you now have, not in adjectives.

- **Sentences are short.** One idea each, about 15 words or fewer, and a line a person reads in one glance. Split a
  long one rather than joining clauses with semicolons.
- **Lead with the result.** "1 skill came down", not "The pull operation completed, installing 1 skill".
- **Every message ends with where things stand or what to type next.** Testers named this as what keeps them
  moving; keep it in every new message.
- **Count, do not list,** in a closing line: "2 skills and 1 agent came down." The step lines above already named them.

### When to celebrate

A milestone is a run in which something real happened and nothing failed, was left out or needs a decision. Today:
`sync` that moved something, `setup` that changed something (beside the mark, with what is on the machine now and what
was left), and `skills pull` and `agents pull` that installed or updated something. It ends with `Theme.Milestone`: the
star (`Theme.Star`, the brightest frame of `Waiting.Star`, in the accent), a bold line of what changed, in counts, then
one indented next step:

```
✦ This machine is level with the registry: 2 skills and 1 agent came down.
  New Claude Code sessions here pick them up.
```

- **It replaces the closing line, never adds to it.** A celebration that makes output longer is noise.
- **Nothing moved is not a milestone.** "Nothing to do." keeps `✓`. So does anything that failed or needs you: those
  keep their own closing line, which says what is left.
- **The next step is one thing,** the most useful one: where what went up goes next (`protostar sync` on the other
  machines), or that new Claude Code sessions pick up what came down.
- **Terminal only, in decoration.** The star and colour follow the rules for symbols, so a pipe, a hook, `NO_COLOR` and
  `--json` get the plain words or nothing new: the words replace the old closing line there too, and `--json` output
  never changes for the voice. `capture` and `mcp` never celebrate.
- The mark is for the four places above; a milestone gets the star, not the mark.

### Words to use

| Say | Not |
|---|---|
| signed in, sign in, signed out | logged in, log in (the commands keep their names, `auth login` and `auth logout`) |
| personal (a skill or agent of your own, in the harness's folder) | global, user-level |
| project (with its name: `project (acme-web)`), in a `Scope` column | `Project: global` |
| came down, went up, in a closing count | was synchronized successfully |

`--json` values are a contract and do not follow this table: a skill's `scope` stays `global`.

