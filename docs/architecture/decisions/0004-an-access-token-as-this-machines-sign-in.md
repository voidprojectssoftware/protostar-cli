# 0004. An access token as this machine's sign-in

- **Status:** accepted 2026-12-13
- **Date:** 2026-12-13
- **Issue:** protostar-cli#197

## Context

The browser sign-in ends with a redirect to `127.0.0.1` on the machine that started it, so it cannot finish on a machine
reached over SSH. An access token (registry ADR 0006) needs no browser, but until now the CLI used one only from
`PROTOSTAR_TOKEN`, which suits a container and not a machine someone logs into: the variable has to be set in every
shell, and the capture hooks run without it.

## Decision

**`auth login --token` (or `--token-stdin`) stores the token as this machine's session for the registry**, in
`credentials.json` like a browser sign-in, marked `IsAccessToken`, with no refresh token. It replaces whatever session
was stored for that registry, and the registry becomes the default, as a browser sign-in does. `auth logout` removes it.

**It is checked before it is saved, and in every run after.** `auth login` asks `GET /v1/access-tokens/current`, and a
wrong, revoked or expired token, or a registry that does not answer, saves nothing. Each later run asks again, once,
exactly as with `PROTOSTAR_TOKEN`: the answer is where the token's machine and its read-only flag come from, and the
token is never refreshed, so the stored expiry is only a note. The check is one class, `AccessTokenCheck`, used by the
variable, the stored token and the sign-in, so all three refuse the same values in the same words and none quotes a value.

**The machine is the token's**, as with `PROTOSTAR_TOKEN`: `MachineIdentity` reports the id and name of the token in
use once the registry has described it, and `machine.json` is not used for that registry. One token is one machine,
so each remote machine gets its own token, named for it.

**`PROTOSTAR_TOKEN` still wins.** When it is set, the stored session, of either kind, is not read, and `auth login`
refuses, because what it stored would be ignored.

**The value is shown in one place besides `credentials.json`:** `auth token create` prints the `auth login` command
with the value in it on standard error, after the bare value on standard output, so `$(...)` still captures the value
alone. That command puts the value in the other machine's shell history; `--token-stdin` is offered for anyone who
minds, and the help says so.

## Consequences

- A command run with a stored token makes one more request than with a browser sign-in, as `PROTOSTAR_TOKEN` already
  did, and an unreachable registry is found at that request rather than at the command's own.
- An older CLI reading a credentials file with a stored token ignores the mark and sends the token as a bearer token
  until its stored expiry, which the registry accepts, but it reports `machine.json`'s machine rather than the token's.
- A machine signed in with a token cannot run `auth token`, since the registry refuses every access token there.
