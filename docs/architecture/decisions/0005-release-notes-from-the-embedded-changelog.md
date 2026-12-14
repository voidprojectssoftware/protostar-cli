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

- no record (a fresh install): record this version, print nothing;
- this version is newer: print the releases in (recorded, this], once, to standard error, before the command's own
  output, cut at 12 changes with the `protostar changelog --since` command for the rest; then record this version;
- the same or an older version: print nothing; record the version that ran.

`protostar update` records B once it printed B's notes, so the next command does not repeat them. Because the rule
reads only the machine's record, it covers every way of upgrading, including an older `protostar update` that predates
it, which is what lets the first release with this feature show anything.

**It speaks under the update notice's rule, and otherwise does nothing.** `UpdateNotice.MayInterrupt` decides for both:
never for `mcp`, `--json`, a hook's hidden options, a pipe, `CI`, or `PROTOSTAR_NO_UPDATE_CHECK`. When it says no, the
record is neither read nor written, so a hook (which runs on every Claude Code event and is not a terminal) can never
use up the notes unseen. Unlike the update notice it does not need a release build: the notes are in every binary.

**Edge builds** have no section of their own. Sections are compared with the running version as SemVer, so an edge build
`0.10.1-alpha.0.4` contains every release up to `0.10.0`: from `0.9.0` it shows `0.10.0`, and from another edge build
with no release between them it shows nothing. `protostar changelog` on an edge build prints the newest release it
contains and says it is an edge build.

## Consequences

- PR titles are what users read after an update, so they must read as sentences to a user (`docs/develop/releasing.md`).
- The shape of `protostar changelog --json` is read by every later version's `update`, so it is a contract like the
  release file names in ADR 0003. So is release-please's heading format, which the parser reads.
- One variable, `PROTOSTAR_NO_UPDATE_CHECK`, silences everything protostar says about versions unasked.
