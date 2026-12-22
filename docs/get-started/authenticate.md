---
sidebar_position: 4
title: Authenticate to a registry
---

# Authenticate to a registry

Signing in tags your synced skills to **you**, so the registry knows whose usage
it is refining and where to route suggestions back. Protostar uses a browser-based
sign-in: you run one command, finish in your browser, and the session is stored
securely on your machine.

:::info Which registry do I sign in to?
There is **no public hosted registry yet**. Today, `auth login` is for people
running a registry themselves — most often a local development instance on
`https://localhost:7443`. If you are evaluating Protostar,
[run the registry locally](/registry/getting-started) and sign in to it. A hosted
registry (and the sync that depends on it) lands as the loop fills in. The steps
below work against any registry you point at.
:::

`protostar setup` signs you in as its first step (see
[Set up a machine](./set-up-a-machine.md)). To sign in on its own:

```console
$ protostar auth login
Opening your browser to sign in. Complete the sign-in there, then return here.
Signed in to https://localhost:7443 as alice.
```

## How sign-in works

Protostar never asks for a password. Under the hood it uses the OAuth
**Authorization Code flow with PKCE** over a loopback redirect (RFC 8252) — the
same pattern the GitHub CLI and other modern tools use:

1. The CLI opens your browser to the registry's sign-in page.
2. The registry **federates the login to GitHub**, so you sign in with the GitHub
   account you already have.
3. GitHub returns you to a one-time `localhost` URL the CLI is listening on.
4. The CLI exchanges the result for tokens and stores them locally.

No secret is ever written to disk, and the registry never sees your GitHub
password.

:::info 📷 Screenshot slot — `img/auth-signin-chooser.png`
The registry's browser sign-in chooser (where you pick GitHub). Drop the image
into `docs/img/` and replace this admonition with:
`![Registry sign-in chooser](../img/auth-signin-chooser.png)`
:::

## Choosing the registry

By default `auth login` targets `https://localhost:7443` — the address the
[local development registry](/registry/getting-started) listens on. Point at a
different one with a flag or an environment variable:

```console
$ protostar auth login --registry https://your-registry.example
```

```bash
export PROTOSTAR_REGISTRY_URL=https://your-registry.example   # bash / zsh
protostar auth login
```

```powershell
$env:PROTOSTAR_REGISTRY_URL = "https://your-registry.example"   # PowerShell
protostar auth login
```

The flag always wins over the environment variable. A successful sign-in saves the
registry as your default in `~/.protostar/config.json`, so later commands and the
capture hooks use it without the flag or the variable. `auth status` says which
registry it checked and where that came from. See
[registry resolution order](../reference/configuration.md#registry-resolution-order).

On connect, the CLI calls the registry's `/v1/meta` endpoint to check **API
compatibility**. If the registry speaks a major version the CLI doesn't support,
it stops with an upgrade hint instead of failing halfway through sign-in. See the
[Registry concepts](/registry/concepts) for how that contract works.

### A registry on your home network

Its certificate is often one that no authority signed. `setup` and `auth login` then show the fingerprint of its key, and
ask you to compare it with the one the server printed. A yes is remembered for that registry, and every command and hook
uses it. Your browser still warns, because it does its own check. See
[A certificate no authority signed](../reference/commands.md#certificates).

## Skip the chooser

If a registry offers more than one identity provider it shows a chooser. To go
straight to one, pass `--provider`:

```console
$ protostar auth login --provider github
```

## Remote machines

The browser sign-in ends with a redirect to `127.0.0.1` on the machine that started it, so it cannot finish on a
machine you reach over SSH. Sign that machine in with an
[access token](../reference/configuration.md#access-tokens) instead. On a machine that is signed in, create one named
for the remote machine:

```console
$ protostar auth token create --name vm-dev-01
Created the access token 'vm-dev-01' for https://registry.example. It works until 2027-03-13 10:00.
This is the only time its value is shown:
protostar_pat_...
To sign another machine in with it, run this there:
  protostar auth login --registry https://registry.example --token protostar_pat_...
In a container or CI, set these instead; nothing is stored, and `protostar --help` lists the other variables:
  PROTOSTAR_TOKEN=<the value above>
  PROTOSTAR_REGISTRY_URL=https://registry.example
```

Paste the printed command on the remote machine:

```console
$ protostar auth login --registry https://registry.example --token protostar_pat_...
✓ Signed in to https://registry.example as octocat with the access token 'vm-dev-01' (until 2027-03-13 10:00).
This machine is 'vm-dev-01' in the registry. `protostar machines rename` changes it.
```

A browser sign-in started on a machine with no display, or in an SSH session, says the same in one line, with the two
commands to run.

The registry checks the token before anything is saved, and a wrong, revoked or expired token saves nothing. Once
signed in, every command, `sync` and the capture hooks work as after a browser sign-in, and the machine is the token's.
It is named after the host, as a browser sign-in names it (`--machine-name` names it otherwise), so a token called
`council-2` does not make a machine called `council-2`. `auth status` names the token, and `auth logout` removes it from the machine
(`auth token revoke vm-dev-01` stops it working anywhere).

A value on the command line stays in your shell history and is shown to other users by `ps`. To keep it out of both,
pass it on standard input:

```console
$ protostar auth login --registry https://registry.example --token-stdin < token.txt
```

With nothing piped in, on a terminal, `--token-stdin` asks `Paste your access token (hidden):` and shows nothing of what
you type or paste, as a password prompt does.

An access token lasts 90 days unless you choose otherwise (`--expires`, at most `365d`). Make another with the same name
when it runs out and sign in with it again: with the same name it stays the same machine. The same token in `PROTOSTAR_TOKEN` is the
same machine too, but names it after the token, so a machine used both ways changes name in the registry; `setup` and
`auth status` say so when they see it. Give the same `--machine-name` both ways to keep one name.

## Containers and other headless machines

For a container, or any machine nobody signs in on, set `PROTOSTAR_TOKEN` to an
[access token](../reference/configuration.md#access-tokens) instead of signing in. It wins over a stored sign-in.

On a box you are at with no browser but whose loopback you can reach, use `--no-browser`.
Protostar prints the sign-in URL instead of trying to open one — open it on
another device, finish there, and the CLI completes when the callback returns:

```console
$ protostar auth login --no-browser
Open this URL to sign in:
https://registry.example/connect/authorize?response_type=code&...
```

You can also extend how long the CLI waits for you to finish (default 300
seconds):

```console
$ protostar auth login --timeout 600
```

:::warning Signing in to a CLI on a *remote* server
Sign-in finishes by redirecting your browser to a one-time `http://localhost:<port>`
URL that the CLI is listening on. When the CLI runs on a **remote** box but you
open the link in a browser on your **laptop**, that `localhost` is your laptop, not
the server — so the callback can't reach the CLI. Forward the port over SSH first
(the port is shown in the printed URL):

```bash
ssh -L <port>:localhost:<port> you@server   # then open the printed URL locally
```

Signing the server in with an access token needs no forwarded port: see [Remote machines](#remote-machines).
:::

## Check your status and sign out

```console
$ protostar auth status
Signed in to https://your-registry.example as alice.

$ protostar auth logout
Signed out of https://your-registry.example.
```

When you are not signed in, `auth status` says so and exits `1`, so a script can
test a sign-in by the exit code alone (it works offline: it never needs to reach the
registry to tell you that):

```console
$ protostar auth status
Not signed in to https://your-registry.example.
```

## Where your session is stored

Tokens are written to `~/.protostar/credentials.json` with owner-only
permissions (`0600` on Unix; the per-user profile ACL on Windows). Change the
directory with `PROTOSTAR_CONFIG_DIR` — handy for keeping separate sessions per
registry or per project. See [Configuration](../reference/configuration.md).

:::tip Pointing at a local registry under .NET Aspire?
If you run the registry locally, point the CLI at the **`api`** resource URL from
the Aspire dashboard (e.g. `https://localhost:7443`), **not** the dashboard URL.
The dashboard returns HTML, which the CLI will reject as "not a protostar
registry." See [Troubleshooting](../reference/troubleshooting.md).
:::
