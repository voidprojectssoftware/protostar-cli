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

One at the start of a step line and of a closing line, nowhere else.

| `Theme` | Symbol | ASCII | Means |
|---|---|---|---|
| `Done` | `✓` | `+` | Done, or nothing to do |
| `Decision` | `?` | `?` | Only you can choose |
| `Warning` | `!` | `!` | Skipped or left out |
| `Failed` | `✗` | `x` | Failed |
| `NothingYet` | `-` | `-` | Not available yet, or not meant to happen here, such as a backup with a read-only access token |

They appear only on a terminal with colour on. Piped output, hook runs and `NO_COLOR` get none, and `--json`
and `mcp` have neither symbols nor colour. The ASCII column is used when the terminal's encoding is not
Unicode, on the Linux console, and on Windows outside Windows Terminal and editors that set
`TERM_PROGRAM`, because conhost's fonts lack the glyphs.

## The mark

`Mark.Print` draws the Void Projects constellation from a new random seed, sixteen columns by eight rows, with a
few short lines of text beside it: seven to nine stars, one of them brighter, joined by thin violet lines, and a
few faint stars where there is room. It has no frame; do not add one.

It appears in three places: bare `protostar`, `protostar --version`, and the end of a `setup` in which nothing
failed, needs a decision or was skipped (other than what `NothingYet` marks). Do not add a fourth. It follows the
rules for symbols, and a terminal narrower than 72 columns gets the text alone. `--version` anywhere but a terminal
prints the bare version and nothing else, because scripts read it.

Tests draw it with a fixed seed through `Mark.Draw`.

## Layout

- **A step is one line:** `Skills: done. Pushed: 1 backed up. Pulled: 2 installed.` Items that changed
  follow, one per line, indented two spaces.
- **Leave out zeros.** `Theme.Counts` does. When nothing moved, say so in a few words: `Nothing to push or pull.`
- **Say each thing once.** When a summary follows, as in `sync`, the steps say what moved and the summary says
  what is left to the user. Name a few items, then count the rest and give the command that lists them.
- **Every decision keeps its command,** one per line, with what it does after it.
- **Commands and paths are never wrapped.** Print a line that has one with `Theme.Line`. Plain sentences may use
  `AnsiConsole.MarkupLine`, which wraps at words.
- **End with one closing line** that says where things stand.
- Tables are for lists of items with the same fields. Use `TableBorder.Rounded`, which Spectre degrades itself.

## Help

Spectre draws `--help`; `Theme.Help` gives it the palette, set once in `Program.cs`. `GroupedHelp` draws one part of
it: the root's commands, under headings (`GET STARTED:`, `YOUR RESOURCES:`, `FIND:`, `THIS INSTALL:`) named in
`Program.cs`. A new top-level command goes into one of them; one left out shows under `OTHER:`. Subcommand help is
Spectre's own flat list.

- **Resource commands are plural** (`skills`, `memories`, `projects`), as in the registry's API. Each keeps its singular
  as a hidden alias (`WithAlias`), which works exactly the same and is never removed. Messages and docs use the plural.

- **Headings** (`USAGE:`, `OPTIONS:`) are bold.
- **Commands and examples,** what you type, are `Accent`.
- **Placeholders** for a value (`<NAME>`, `[OPTIONS]`, `<DIR>`) are `Muted`.
- **Option names** keep the terminal's colour, since Spectre has no style for them, and descriptions are plain.
- **Descriptions keep their full stops.** Most have more than one sentence, so write each as sentences, ending with one.
- **No mark,** not even at the root: it has its three places. Hidden commands (`IsHidden()`) stay out.
- Spectre wraps help at the terminal's width, so it reads at 80 columns. Piped and `NO_COLOR` help is plain text, and
  headings are bold only where output is `Theme.Decorated`, because `NO_COLOR` drops colours but not bold.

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

## Words

- Short, plain sentences, in the present or past tense. Say "this machine", "the registry", "checkout".
- Put a command that sits inside a sentence in backticks.
- Something the user chose, such as a read-only access token, is not a warning. Say what it means once, and still
  say the run succeeded.
- "Already done", not "up to date, no changes were necessary".
- The space vocabulary is for things that need a name anyway: **registry**, **cluster**, **constellation**
  for the mark. Never rename an established command, or make a message harder to understand, for the theme.
