---
sidebar_position: 2
title: Update, move, or uninstall
---

# Update, move, or uninstall

Everything you need after the first install: keeping current, choosing where the
binary lives, and removing it cleanly.

## Update protostar

```console
$ protostar update --check   # only look
$ protostar update           # install the newest release over this one
```

It takes the newest release of your [channel](./choose-a-channel.md), checks it, and
replaces the binary where it is, so your hooks and the MCP server registration keep
working. If anything goes wrong, the version you had stays. See the
[command reference](../reference/commands.md#protostar-update).

On a terminal, protostar also says once a day when a newer version exists. It never
installs one by itself.

### See what is new

After an update, protostar prints what changed in the releases it crossed. However the
new version got there (`protostar update`, the install script, or a copy by hand), the
first command you run on it prints a short "what's new since" block once, then never
again. A first install prints nothing. Coming from 0.10.0 or older, which kept no
record of the version last seen, it prints the new version's own notes instead. To read
the notes yourself at any time:

```console
$ protostar changelog                 # this version's release notes
$ protostar changelog --since 0.8.0   # everything after 0.8.0
```

The notes are built into the binary, so they work offline and match exactly what you
installed. The full history is in the
[changelog on GitHub](https://github.com/voidprojectssoftware/protostar-cli/blob/main/CHANGELOG.md).

Set `PROTOSTAR_NO_UPDATE_CHECK=1` to stop protostar telling you about versions unasked:
both the notice that a newer version exists and the "what's new" block.
`protostar update` and `protostar changelog` still print their notes.

:::note From 0.5.0 or older
Versions up to 0.5.0 have no `update` command. Run the install script once more, and
use `protostar update` from then on.
:::

### With the install script

The install script replaces the binary too:

<details open>
<summary><strong>Windows (PowerShell)</strong></summary>

```powershell
irm https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts/install.ps1 | iex
```

</details>

<details>
<summary><strong>Linux / macOS</strong></summary>

```bash
curl -fsSL https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts/install.sh | sh
```

</details>

On **edge**, use its [`--channel edge` form](./choose-a-channel.md#install-or-switch-to-edge).

## Install to a custom directory

By default `protostar install` picks a per-user directory and adds it to your
`PATH`. Override either behavior:

```console
$ protostar install --dir <DIR>        # install somewhere specific
$ protostar install --no-modify-path   # don't touch PATH (you manage it yourself)
```

`--no-modify-path` is useful when your `PATH` is managed by a dotfiles repo or a
configuration tool and you do not want the installer editing your shell profile.

## Uninstall

```console
$ protostar uninstall
```

This removes protostar's capture hooks from your harnesses, then protostar's own files
from the install folder: the binary, anything an update left beside it, and, for a
development build, the files that install copied. Other files in the folder stay, so
`claude` and other tools in `~/.local/bin` are not touched. The folder itself goes only
when nothing else is left in it. When the binary is a symbolic link, only the link is
removed. Pass `--dir` if you installed somewhere else, and `--no-hooks` to keep the hooks.

To fully clean up, you can also delete the config directory that holds your saved
sessions (`~/.protostar`, or wherever `PROTOSTAR_CONFIG_DIR` points). See
[Configuration](../reference/configuration.md) for what lives there.

:::tip Hooks without the binary
`uninstall` removes the hooks unless you pass `--no-hooks`. To remove only the hooks
and keep the binary, run `protostar install-hooks --remove --yes`.
:::
