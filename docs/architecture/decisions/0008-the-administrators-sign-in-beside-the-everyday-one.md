# 0008. The administrator's sign-in, kept beside the everyday one

- **Status:** accepted 2026-12-22
- **Date:** 2026-12-22
- **Issue:** protostar-cli#402 (registry ADR 0020 and ADR 0021)

## Context

The registry's administration API needs a sign-in with the scope `registry:admin`, which it gives only to an administrator's
account and only to `protostar-cli` (registry ADR 0021). Its reason is that nothing the CLI does every day (commands, hooks,
`protostar mcp` and the agents that use it) should be able to administer, so the CLI must keep that sign-in apart and send it
nowhere else.

## Decision

**A second browser sign-in, for `openid profile email registry registry:admin offline_access`, kept in the same record as the
everyday one** (`StoredToken.Administrator`), as the sign-in for `/mcp` is (`StoredToken.Mcp`). It is stored, protected and
removed with the everyday sign-in: one file, owner-only, and `auth logout` takes both. A new `auth login` replaces the record
and so drops it, since it may be another account.

**One class reads and writes it, `AdministratorSession`, and only `AdministrationService` asks it.** `AccessTokenProvider`,
which every other command and hook asks, never hands it out. `AdministrationService` sends it to the administration API only,
and never sends the everyday sign-in there, except for `GET /v1/account` (who am I), which any token may ask. The unit tests
record the bearer token of each call, and the acceptance and end-to-end tests read what the registry received.

**It is made when needed.** The first administration command opens the browser for it, or `auth login --admin` makes it
beforehand, which also works with `--no-browser`. With `--json` or with nothing to be asked, no browser opens and the command
says to run `auth login --admin`. A `403 admin-scope-required`, or a `401`, signs in once more and asks again;
`access_denied` at the sign-in and `403 not-an-administrator` say the account is not an administrator's, and the second drops
the kept sign-in. A sign-in that comes back as another account than this machine's is not kept.

## Consequences

- An administrator's first administration command on a machine opens the browser once more.
- The credentials file holds a third pair of tokens for an administrator's registry.
- Commands that administer cannot run with `--json` until the sign-in is made; a script runs `auth login --admin` first.
