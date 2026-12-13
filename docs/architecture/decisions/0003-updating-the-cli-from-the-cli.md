# 0003. Updating the CLI from the CLI

- **Status:** accepted 2026-12-12
- **Date:** 2026-12-12
- **Issue:** protostar-cli#178

## Context

The only way to update was to run the install script again, and nothing said that a new version existed. A program
that replaces itself has to settle what it trusts, when it may act, and what happens to the copies of it that are
running: a hook, `protostar mcp`, or another command.

## Decision

**We trust the GitHub releases of this repository, over HTTPS, and the sha256 `digest` that GitHub's releases API
gives for each file.** The address is fixed in the code. The file comes from `github.com` and its digest from
`api.github.com`, and a release without a digest is not installed. This is the same trust as the install script, plus
a check that the bytes are the ones GitHub holds. It does not protect against someone who can publish a release
here. That would need a signature made with a key kept outside GitHub, and nothing here prevents adding one.

**An update is always the user's action.** `protostar update` is the only thing that replaces the binary. The notice
prints a command and never downloads anything.

**Requests to GitHub say nothing about the user:** the `User-Agent` is `protostar-cli`, with no version, no token and
no registry.

**Nothing at run time can point an update elsewhere.** No option, environment variable or config field holds the
address, because any of them could be used to make a user install something else. A test build has another address
compiled in, with the MSBuild property `UpdateTestServer`. The release workflows do not set it, so a shipped binary
has no such switch.

**Only a release build updates itself.** The release workflows pass `-p:ReleaseBuild=true`, which marks the binary. A
build without the mark (from source, or framework-dependent) refuses, and never shows the notice. The version cannot
tell them apart: a local build and an edge build both look like `0.6.0-alpha.0.3`.

**The track is the running version's:** a prerelease is `edge`, anything else is `stable`. The `edge` tag never
changes, so versions are compared, not tags. The edge workflow writes the version on a `Version:` line of the release
notes, because the API has no other place for it. Only an explicit `--channel` may install an older version.

**The order is:** look up the release, stop if it is not newer, download beside the installed binary, check size and
digest, run the new file's `--version` and compare it, then rename it into place. Until the rename, the installed
binary has not been touched. Any failure removes the download.

## Replacing a binary that is running

**Linux and macOS:** one rename over the old file. Whoever starts `protostar` gets the whole old file or the whole
new one.

**Windows** does not let a running executable be overwritten or deleted, but it can be renamed. The old one is renamed
aside, the new one is renamed in, and if that fails the old one is put back. For a moment between the two renames there
is no `protostar.exe`. Windows has no operation that avoids this for a running executable. A hook that starts in that
moment does not run, and the next one backs up what it missed. The old file is deleted by a later run, once nothing
runs from it.

**A running single-file program reads its own file again.** .NET opens the executable, by path, each time it needs an
assembly it has not loaded yet, at an offset that is only right for the old file. After a swap, the next such load
fails: `protostar mcp` answered its first call with an error. So the processes that outlive a swap load all their
assemblies when they start (`LoadedProgram`): `mcp`, the background pushes that hooks start, and `update` itself before
it swaps. It costs about 0.1 seconds and 40 MB, too much for every command. So a short command or a hook that started a
moment before the swap, and has not loaded everything it needs, can still stop with an error. Running it again works,
and the next hook backs up what that one missed. One that starts after the swap is never affected.

## Consequences

- Versions up to 0.5.0 have no `update` and need the install script once more.
- The installed path does not change, so hooks and the MCP registration keep working and are not rewritten. A version
  that adds a new hook needs `protostar install-hooks` (or `protostar setup`) after the update, which its release
  notes must say.
- Renaming the release files, dropping the mark or dropping the `Version:` line would strand installed copies. They
  are a contract with every version already out.
