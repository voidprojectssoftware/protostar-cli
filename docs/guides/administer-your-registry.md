---
sidebar_position: 7
title: Administer your registry
---

# Administer your registry

Invite people to your registry, see who has joined, share the administering, and help someone who lost their passkey or
password, all from protostar. Every command is in the [command reference](../reference/commands.md#protostar-registry).

## Become the administrator

The first account made on a new registry is its administrator. Set it up, then connect to it before anyone else does:

```console
$ protostar setup --registry https://registry.example.com
...
✓ Signed in to https://registry.example.com as ada.
You are this registry's administrator. Next:
  invite someone:      protostar registry invites create
  see who has joined:  protostar registry accounts
  everything else:     protostar registry --help
```

`protostar auth login` says the same. Anyone who connects after you is an ordinary account until you make them an
administrator. `protostar registry` tells anyone which they are.

## The administrator's sign-in

Administering needs a sign-in of its own. The first administration command opens your browser once more; the registry
already knows you there, so it usually comes straight back. protostar keeps that sign-in beside your everyday one and uses
it only for `protostar registry`, so nothing else on your machine (a sync, a hook, an agent through `protostar mcp`) can
administer. On a machine with no browser, make it first with the URL printed:

```console
$ protostar auth login --admin --no-browser
```

`protostar auth logout` removes both sign-ins.

## Invite someone

```console
$ protostar registry invites create
Made an invite to https://registry.example.com for one account. It works once, until 2026-12-29 10:15.
This is the only time its link is shown:
https://registry.example.com/join#…
The link is a secret that signs someone up: send it only to the person it is for, by a private channel. protostar keeps no copy of it.
To stop it: protostar registry invites revoke 3b0ea196
```

The link makes one account, within 7 days. Add `--admin` to make that account an administrator too. Send it by a private
message, not a public channel: whoever opens it first gets the account. `protostar registry invites` lists your invites
and whether each was used; `invites revoke ID` stops one that was not.

## See who has joined, and share the administering

```console
$ protostar registry accounts
$ protostar registry admins add priya
$ protostar registry admins remove ada
```

A registry always keeps one administrator, so the last one cannot be removed: make someone else one first.

## Close an account when somebody leaves

```console
$ protostar registry accounts close priya
$ protostar registry accounts reopen priya
```

Closing stops everything the account holds at once: its browser sign-ins, access tokens, the CLI's sign-in and its MCP
clients. Nothing signs in to it again, whichever way it used to. It is not a delete: what the account backed up stays,
and `reopen` opens the same account again. `protostar registry accounts` marks a closed account. The last administrator
cannot be closed: make someone else one first.

## Help someone who lost their passkey or password

```console
$ protostar registry recovery-link priya --sign-out-everywhere
```

The link signs in to their account once, within 24 hours, and asks them for a new passkey or password. Give it only to
them: it opens their account. `--sign-out-everywhere` also ends every sign-in and access token they had, for a lost or
stolen device. A registry whose people sign in with GitHub makes no recovery link; GitHub recovers those accounts.
