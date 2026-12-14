# 0005. Release notes from the embedded changelog

- **Status:** accepted 2026-12-13
- **Date:** 2026-12-13
- **Issue:** protostar-cli#230

## Context

`protostar update` (ADR 0003) said "Updated from A to B" and nothing about what B brought, and an update by the install
script said nothing at all. `CHANGELOG.md` already holds the notes: release-please writes it from the squash-merged PR
titles, one `## [x.y.z](compare link) (date)` section per release with `### Features` and `### Bug Fixes` groups, the
Conventional Commits and Keep a Changelog shape most tools read. Other CLIs show such notes with a command that takes a
`--since` baseline (`glab whatsnew`, `modal changelog`) and a summary once after an update, silenced for scripts
(`sf info releasenotes display`). Nothing new had to be adopted; only the last step, showing it, was missing.

## Decision

**The notes come from `CHANGELOG.md`, embedded in the binary as a resource.** A tagged release is built from
release-please's release commit, so it carries its own section. Reading notes needs no network and no GitHub rate
limit, and shows exactly what was released with the build. `protostar changelog` prints them (`--since VERSION`,
`--json`). The parser never fails a command: a missing, empty or malformed file is a build with no notes.

**Not GitHub's releases API.** It would make notes depend on the network and the 60-requests-an-hour anonymous limit
that the update notice already spends, put a second request to GitHub behind commands that otherwise work offline, and
show notes for a release other than the one installed when the two disagree (an edge build has no release of its own).

**`protostar update` asks the new binary.** After the swap it runs `<new> changelog --since A --json`, with the same
one-minute limit as the `--version` trial, and prints the releases in (A, B]. The old binary never parses the new
version's notes or needs a copy of them, so its parser can be wrong or old without harm, and the JSON is the contract
between versions. If that run fails, the update has still happened: it says so and prints the changelog's address.

**The first-run rule.** The config folder holds `version-seen.json`, the version this machine last ran or last showed
notes for. On each command a person runs at a terminal:

- no record and no `update-check.json` beside it (a fresh install): record this version, print nothing;
- no record but an `update-check.json` (an upgrade from 0.10.0 or older, which kept no record): print the one release
  this build is or contains, headed `protostar X: what's new` with no "since"; an edge build says which release that
  is, as `protostar changelog` does. Then record this version;
- this version is newer: print the releases in (recorded, this], once, to standard error, before the command's own
  output, cut at 12 changes with the `protostar changelog --since` command for the rest; then record this version;
- the same or an older version: print nothing; record the version that ran.

`protostar update` records B once it printed B's notes, so the next command does not repeat them. Because the rule
reads only the machine's own files, it covers every way of upgrading, including an older `protostar update` that
predates it.

**Why `update-check.json` is the sign of an earlier run** (protostar-cli#235). Every machine upgrading to 0.11.0, the
first release with the record, has none, so "no record" alone would have made that release print nothing anywhere. The
sign must be something a fresh install cannot create before the rule reads it. The update notice (0.6.0 and later)
writes `update-check.json` only under the same `MayInterrupt` gate, and only once the command reaches the registry,
after every interceptor has run; a version with the record has already written it on that same command. So the file
without a record can only come from an older version. The credentials and `config.json` were rejected: a fresh install
signed in by a script, with nobody watching, has them and no record, and would show notes to a new user. A machine
that ran 0.10.0 or older only through hooks, pipes or with `PROTOSTAR_NO_UPDATE_CHECK` has no sign and is treated as
a fresh install, which costs one release's notes.

**It speaks under the update notice's rule, and otherwise does nothing.** `UpdateNotice.MayInterrupt` decides for both:
never for `mcp`, `--json`, a hook's hidden options, a pipe, `CI`, or `PROTOSTAR_NO_UPDATE_CHECK`. When it says no, the
record is neither read nor written, so a hook (which runs on every Claude Code event and is not a terminal) can never
use up the notes unseen. Unlike the update notice it does not need a release build: the notes are in every binary.

**Edge builds** have no section of their own. Sections are compared with the running version as SemVer, so an edge build
`0.10.1-alpha.0.4` contains every release up to `0.10.0`: from `0.9.0` it shows `0.10.0`, and from another edge build
with no release between them it shows nothing. `protostar changelog` on an edge build prints the newest release it
contains and says it is an edge build.

**Amended by protostar-cli#338:** an edge build also carries what it has that no release has yet. The edge workflow writes
the commit subjects since the newest `v*` tag (the squash-merged PR titles release-please will turn into the next
section) and embeds them (`EdgeChangesFile`); `protostar changelog` prints the features, fixes and performance changes
among them above the newest release's notes, and `--json` gives them as `unreleased`. The first-run notice and `update`
still read release sections only. A local build has no such list, and its `changelog` says the notes are the last
release's.

## Consequences

- PR titles are what users read after an update, so they must read as sentences to a user (`docs/develop/releasing.md`).
- The shape of `protostar changelog --json` is read by every later version's `update`, so it is a contract like the
  release file names in ADR 0003. So is release-please's heading format, which the parser reads.
- One variable, `PROTOSTAR_NO_UPDATE_CHECK`, silences everything protostar says about versions unasked.
