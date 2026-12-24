# Changelog

## [0.21.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.20.0...v0.21.0) (2026-12-24)


### Features

* **sessions:** cut a transcript mid-line for a registry that takes it (registry[#343](https://github.com/voidprojectssoftware/protostar-cli/issues/343)) ([#421](https://github.com/voidprojectssoftware/protostar-cli/issues/421)) ([09c44ca](https://github.com/voidprojectssoftware/protostar-cli/commit/09c44ca1e24565547bd49cc5408239fe8dce80fc))

## [0.20.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.19.0...v0.20.0) (2026-12-24)


### Features

* **sessions:** a backup fills the uplink, several chunks at once, in 16 MiB chunks ([#419](https://github.com/voidprojectssoftware/protostar-cli/issues/419)) ([98b4011](https://github.com/voidprojectssoftware/protostar-cli/commit/98b40117a0d3ad4478e35400ccba3367c92c2be2)), closes [#418](https://github.com/voidprojectssoftware/protostar-cli/issues/418)

## [0.19.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.18.1...v0.19.0) (2026-12-23)


### Features

* **registry:** close an account when somebody leaves, and open it again ([#411](https://github.com/voidprojectssoftware/protostar-cli/issues/411)) ([de48695](https://github.com/voidprojectssoftware/protostar-cli/commit/de4869589240e9da2a9c193fb084872f78b68f95))


### Bug Fixes

* **auth:** never abandon a token refresh the registry may still be doing ([#415](https://github.com/voidprojectssoftware/protostar-cli/issues/415)) ([#416](https://github.com/voidprojectssoftware/protostar-cli/issues/416)) ([37b63f4](https://github.com/voidprojectssoftware/protostar-cli/commit/37b63f41150ff7a952346556d4f863e718cbd47e))
* **registry:** retry a request the registry throttled or could not reach ([#413](https://github.com/voidprojectssoftware/protostar-cli/issues/413)) ([74d2eb4](https://github.com/voidprojectssoftware/protostar-cli/commit/74d2eb4503613e78cba92247eb3b8d4ba4161a83)), closes [#412](https://github.com/voidprojectssoftware/protostar-cli/issues/412)

## [0.18.1](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.18.0...v0.18.1) (2026-12-22)


### Bug Fixes

* **projects:** send no git remote's user part (voidprojectssoftware/protostar-registry[#312](https://github.com/voidprojectssoftware/protostar-cli/issues/312)) ([#408](https://github.com/voidprojectssoftware/protostar-cli/issues/408)) ([598de84](https://github.com/voidprojectssoftware/protostar-cli/commit/598de84713b91fcb3102427d06cb1da9d0589c5d))

## [0.18.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.17.0...v0.18.0) (2026-12-22)


### Features

* **auth:** style the browser sign-in page like the CLI, with the mark ([#406](https://github.com/voidprojectssoftware/protostar-cli/issues/406)) ([1e787d9](https://github.com/voidprojectssoftware/protostar-cli/commit/1e787d9bcc249eb81b7e8348a50563bae89b605a)), closes [#405](https://github.com/voidprojectssoftware/protostar-cli/issues/405)

## [0.17.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.16.1...v0.17.0) (2026-12-22)


### Features

* **cli:** administer the registry from protostar registry, the first account told it is the administrator ([#402](https://github.com/voidprojectssoftware/protostar-cli/issues/402)) ([#403](https://github.com/voidprojectssoftware/protostar-cli/issues/403)) ([3e176ee](https://github.com/voidprojectssoftware/protostar-cli/commit/3e176eeed1f75edd30d4283ed5f1f8adcde4db8b))
* **cli:** trust a home registry's certificate by its fingerprint ([#400](https://github.com/voidprojectssoftware/protostar-cli/issues/400)) ([f2ef800](https://github.com/voidprojectssoftware/protostar-cli/commit/f2ef8000d966a01933554b79c71d56924de49966))

## [0.16.1](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.16.0...v0.16.1) (2026-12-16)


### Bug Fixes

* **cli:** refuse a registry on another API major for every sign-in, before any write ([#394](https://github.com/voidprojectssoftware/protostar-cli/issues/394)) ([#395](https://github.com/voidprojectssoftware/protostar-cli/issues/395)) ([646f237](https://github.com/voidprojectssoftware/protostar-cli/commit/646f237a367b52965f0599460ff0e7995e97798f))

## [0.16.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.15.0...v0.16.0) (2026-12-16)


### ⚠ BREAKING CHANGES

* **cli:** the registry alone decides sync state ([#372](https://github.com/voidprojectssoftware/protostar-cli/issues/372)) (#390)
* **cli:** protostar now refuses a registry older than 0.14.0 (a release before 0.14.0, or any registry missing a capability every 0.14.0 registry lists), before anything is written, with the code `registry_outdated` under --json. Update the registry. Hooks against such a registry do nothing and stay quiet.

### Features

* **cli:** honour served upload limits and ride out a registry waking up ([#385](https://github.com/voidprojectssoftware/protostar-cli/issues/385)) ([#391](https://github.com/voidprojectssoftware/protostar-cli/issues/391)) ([45b484d](https://github.com/voidprojectssoftware/protostar-cli/commit/45b484df54724f00d8e669e1081c0e215c37f313))
* **cli:** refuse a registry older than 0.14.0 before anything is written ([#372](https://github.com/voidprojectssoftware/protostar-cli/issues/372)) ([#384](https://github.com/voidprojectssoftware/protostar-cli/issues/384)) ([f64c95b](https://github.com/voidprojectssoftware/protostar-cli/commit/f64c95b30649b030f489f7470d4157e680c2c89a))
* **telemetry:** send through the registry's OTLP relay when nothing else is configured; telemetry off and on ([#267](https://github.com/voidprojectssoftware/protostar-cli/issues/267)) ([#383](https://github.com/voidprojectssoftware/protostar-cli/issues/383)) ([d373b74](https://github.com/voidprojectssoftware/protostar-cli/commit/d373b7465653b327ceae310046cab1f197da84cb))


### Code Refactoring

* **cli:** the registry alone decides sync state ([#372](https://github.com/voidprojectssoftware/protostar-cli/issues/372)) ([#390](https://github.com/voidprojectssoftware/protostar-cli/issues/390)) ([46d7e12](https://github.com/voidprojectssoftware/protostar-cli/commit/46d7e120d35adc527fa7dd98fe331c43e8aea54e))

## [0.15.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.14.0...v0.15.0) (2026-12-16)


### Features

* **cli:** --json on auth login, logout, token create/revoke, install, uninstall, install-hooks ([#343](https://github.com/voidprojectssoftware/protostar-cli/issues/343)) ([#375](https://github.com/voidprojectssoftware/protostar-cli/issues/375)) ([9623839](https://github.com/voidprojectssoftware/protostar-cli/commit/9623839bdaadf4bbbbd1ebfc6d8668073fe508b3))
* **cli:** --json on configs push, create, edit, rename, pull ([#343](https://github.com/voidprojectssoftware/protostar-cli/issues/343)) ([#381](https://github.com/voidprojectssoftware/protostar-cli/issues/381)) ([de7e803](https://github.com/voidprojectssoftware/protostar-cli/commit/de7e803bc6bc8c2ed9bff11cdf266f5d0a16e839))
* **cli:** --json on memories create, edit, move, pull ([#343](https://github.com/voidprojectssoftware/protostar-cli/issues/343)) ([#378](https://github.com/voidprojectssoftware/protostar-cli/issues/378)) ([a191847](https://github.com/voidprojectssoftware/protostar-cli/commit/a191847e0c7f25e2284f40587760d2417054b8f6))
* **cli:** --json on projects link/unlink, machines rename, clusters create/rename/add/remove ([#343](https://github.com/voidprojectssoftware/protostar-cli/issues/343)) ([#380](https://github.com/voidprojectssoftware/protostar-cli/issues/380)) ([dc2b367](https://github.com/voidprojectssoftware/protostar-cli/commit/dc2b367428a5b29d807d2e7a2bdba6503c5c6f33))
* **cli:** --json on skills/agents create, edit, pull, rename, dismiss; delete --harness-home ([#343](https://github.com/voidprojectssoftware/protostar-cli/issues/343)) ([#379](https://github.com/voidprojectssoftware/protostar-cli/issues/379)) ([5b82f3b](https://github.com/voidprojectssoftware/protostar-cli/commit/5b82f3b356b70aa7dcc59605ba308c0fa2be822c))
* **cli:** link, unlink, rename, delete and edit ask the registry where a copy stands, where it lists sync-state ([#225](https://github.com/voidprojectssoftware/protostar-cli/issues/225)) ([#370](https://github.com/voidprojectssoftware/protostar-cli/issues/370)) ([2b76149](https://github.com/voidprojectssoftware/protostar-cli/commit/2b76149c895958011b801023c9cf26a0a1bc1f58))
* **mcp:** get_memory says when each file was written ([#373](https://github.com/voidprojectssoftware/protostar-cli/issues/373)) ([#374](https://github.com/voidprojectssoftware/protostar-cli/issues/374)) ([4b30b4f](https://github.com/voidprojectssoftware/protostar-cli/commit/4b30b4f97d399761bd013440d8b8a236be4bc952))
* **memory:** pushes send when each file was written, and memories show and search show it ([#354](https://github.com/voidprojectssoftware/protostar-cli/issues/354)) ([#371](https://github.com/voidprojectssoftware/protostar-cli/issues/371)) ([7a4d726](https://github.com/voidprojectssoftware/protostar-cli/commit/7a4d7264acbfa323b53ae4aa77b0747b951691a4))
* **status:** the Setup row says when another machine's settings were applied here ([#329](https://github.com/voidprojectssoftware/protostar-cli/issues/329)) ([#368](https://github.com/voidprojectssoftware/protostar-cli/issues/368)) ([f7c8290](https://github.com/voidprojectssoftware/protostar-cli/commit/f7c8290ba9a02f2882af29609354ee9240fa3137))
* **sync:** remember an item declined at "Install these here?" and stop asking until it changes ([#316](https://github.com/voidprojectssoftware/protostar-cli/issues/316)) ([#369](https://github.com/voidprojectssoftware/protostar-cli/issues/369)) ([7f12d56](https://github.com/voidprojectssoftware/protostar-cli/commit/7f12d564cec526d2545108a2cd3ae234fd5a6b66))


### Bug Fixes

* **machines:** last seen means the last backup, not a sign-in ([#366](https://github.com/voidprojectssoftware/protostar-cli/issues/366)) ([4500cdd](https://github.com/voidprojectssoftware/protostar-cli/commit/4500cdd82f30838360d00ca4c2f2ab04bde84bbb)), closes [#365](https://github.com/voidprojectssoftware/protostar-cli/issues/365)

## [0.14.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.13.0...v0.14.0) (2026-12-16)


### ⚠ BREAKING CHANGES

* **cli:** with no terminal to ask on (a script, a pipe), or with --json, CI=true, --no-input or PROTOSTAR_TOKEN, `protostar setup` without --yes now signs in, prints its plan, writes nothing else and exits 1 (`setup --json` reports error.code `needs_yes`). Until now it went ahead. Add --yes to scripts and containers that run setup. A plan with nothing to write still goes ahead. This reverses part of #340 (S2).
* **cli:** never wait for an answer under --no-input or CI=true, JSON errors on stdout only, --json on deletes ([#337](https://github.com/voidprojectssoftware/protostar-cli/issues/337)) (#342)
* **cli:** status says what came down, one --json stdout value, invalid_token, pin lines, clusters add creates ([#326](https://github.com/voidprojectssoftware/protostar-cli/issues/326)) (#328)

### Features

* **cli:** --project text several projects share now stops with the candidates, and sync reads cluster coverage, where the registry lists them ([#311](https://github.com/voidprojectssoftware/protostar-cli/issues/311)) ([#324](https://github.com/voidprojectssoftware/protostar-cli/issues/324)) ([6274852](https://github.com/voidprojectssoftware/protostar-cli/commit/6274852e4d769e4bff9ff9136af50592926ae17b))
* **cli:** a skill name that is both global and this folder's project's is now refused with its candidates; rename, name lookup and create templates come from the registry when it lists them ([#297](https://github.com/voidprojectssoftware/protostar-cli/issues/297)) ([#301](https://github.com/voidprojectssoftware/protostar-cli/issues/301)) ([ec520aa](https://github.com/voidprojectssoftware/protostar-cli/commit/ec520aa61fc019900b1cb1dc015a9a512d78cc66))
* **cli:** configuration pushes hold values back with the registry's secret patterns where it lists secret-patterns ([#224](https://github.com/voidprojectssoftware/protostar-cli/issues/224)) ([#362](https://github.com/voidprojectssoftware/protostar-cli/issues/362)) ([67ba5c5](https://github.com/voidprojectssoftware/protostar-cli/commit/67ba5c59b3f06032d502852ac8b975892ccff346))
* **cli:** council wave 5 small fixes: backup suggests sync, no false left-out, unbacked copies, one session id, edge changelog ([#338](https://github.com/voidprojectssoftware/protostar-cli/issues/338)) ([#339](https://github.com/voidprojectssoftware/protostar-cli/issues/339)) ([84b7256](https://github.com/voidprojectssoftware/protostar-cli/commit/84b7256bad644362296ad38a4be02dc3cdc449cd))
* **cli:** council wave 5: whole paths, no keypad codes, bare groups list, edit push wording, machines notes, status against the registry ([#348](https://github.com/voidprojectssoftware/protostar-cli/issues/348)) ([#350](https://github.com/voidprojectssoftware/protostar-cli/issues/350)) ([1328d9c](https://github.com/voidprojectssoftware/protostar-cli/commit/1328d9c6e7a85ac5a3adf6aa5e8d7fce0607129b))
* **cli:** history is one row per version, a rename or delete said on the version it happened at ([#215](https://github.com/voidprojectssoftware/protostar-cli/issues/215)) ([#332](https://github.com/voidprojectssoftware/protostar-cli/issues/332)) ([481a71c](https://github.com/voidprojectssoftware/protostar-cli/commit/481a71cd2792424a9a15fc8bead54dc9a4392017))
* **cli:** hold the hook cost budget in CI, and meet it with a dead collector ([#268](https://github.com/voidprojectssoftware/protostar-cli/issues/268)) ([#291](https://github.com/voidprojectssoftware/protostar-cli/issues/291)) ([e19e25a](https://github.com/voidprojectssoftware/protostar-cli/commit/e19e25ab6bbf94c93440d279cd5406daead28ccc))
* **cli:** honest --json on failure, a guard on command references, text fixes, update --version ([#308](https://github.com/voidprojectssoftware/protostar-cli/issues/308)) ([#314](https://github.com/voidprojectssoftware/protostar-cli/issues/314)) ([eaffc62](https://github.com/voidprojectssoftware/protostar-cli/commit/eaffc62c0afa37bcdd393e3d377c4695c5250224))
* **cli:** local get_memory reads a file by its id, and memories create and edit print the id ([#253](https://github.com/voidprojectssoftware/protostar-cli/issues/253)) ([#295](https://github.com/voidprojectssoftware/protostar-cli/issues/295)) ([2a44d24](https://github.com/voidprojectssoftware/protostar-cli/commit/2a44d24ac25fe7e62c3b8648dbf956895ab44081))
* **cli:** machines and the sign-in line count MCP clients as connected apps, not machines ([#331](https://github.com/voidprojectssoftware/protostar-cli/issues/331)) ([#334](https://github.com/voidprojectssoftware/protostar-cli/issues/334)) ([2c129df](https://github.com/voidprojectssoftware/protostar-cli/commit/2c129dff5ece6419cff2b84fbe7b976cc62d0a7d))
* **cli:** memory pull asks the registry how copies stand, create starts from its note template, and requests are sized by its limits ([#311](https://github.com/voidprojectssoftware/protostar-cli/issues/311)) ([#323](https://github.com/voidprojectssoftware/protostar-cli/issues/323)) ([33b16ed](https://github.com/voidprojectssoftware/protostar-cli/commit/33b16ed9f3558bfb31fab17504ea2e3020dd7d74))
* **cli:** never wait for an answer under --no-input or CI=true, JSON errors on stdout only, --json on deletes ([#337](https://github.com/voidprojectssoftware/protostar-cli/issues/337)) ([#342](https://github.com/voidprojectssoftware/protostar-cli/issues/342)) ([1ea38d2](https://github.com/voidprojectssoftware/protostar-cli/commit/1ea38d252e8917d080a2d3b6c34231b07dfa48c9))
* **cli:** one machine name everywhere, links between commands, and tidy-ups ([#309](https://github.com/voidprojectssoftware/protostar-cli/issues/309)) ([#317](https://github.com/voidprojectssoftware/protostar-cli/issues/317)) ([8a6c08e](https://github.com/voidprojectssoftware/protostar-cli/commit/8a6c08e6f7faf8da2bb048a21b2a9c6a9dc953f1))
* **cli:** one question in setup, ask on the terminal, find checkouts below, setup --json error code ([#346](https://github.com/voidprojectssoftware/protostar-cli/issues/346)) ([#351](https://github.com/voidprojectssoftware/protostar-cli/issues/351)) ([5b1ab71](https://github.com/voidprojectssoftware/protostar-cli/commit/5b1ab71447ed4a2d9a4aaf7046ed53d4a19af46a))
* **cli:** plugins and marketplaces follow me ([#217](https://github.com/voidprojectssoftware/protostar-cli/issues/217)) ([#312](https://github.com/voidprojectssoftware/protostar-cli/issues/312)) ([9b6ab6a](https://github.com/voidprojectssoftware/protostar-cli/commit/9b6ab6afa22050ca9a5790ab61dfef1b2e358c7f))
* **cli:** protostar mcp forwards to the registry's /mcp when it lists mcp-endpoint ([#226](https://github.com/voidprojectssoftware/protostar-cli/issues/226)) ([#319](https://github.com/voidprojectssoftware/protostar-cli/issues/319)) ([e163e39](https://github.com/voidprojectssoftware/protostar-cli/commit/e163e3903a1c1d8e5719a0189d220e95587a13da))
* **cli:** protostar mcp names this machine on /mcp where the registry lists mcp-machine ([#359](https://github.com/voidprojectssoftware/protostar-cli/issues/359)) ([#360](https://github.com/voidprojectssoftware/protostar-cli/issues/360)) ([075293d](https://github.com/voidprojectssoftware/protostar-cli/commit/075293d7f8020d9d1500d2b187206810ba8274be))
* **cli:** say whose it is, list columns, delete prompt, sessions and memory display ([#327](https://github.com/voidprojectssoftware/protostar-cli/issues/327)) ([#330](https://github.com/voidprojectssoftware/protostar-cli/issues/330)) ([540861c](https://github.com/voidprojectssoftware/protostar-cli/commit/540861c34af40abff3e5cf8d1949b0139057c836))
* **cli:** search hits and sessions show records name what they describe by its registry id (registry[#187](https://github.com/voidprojectssoftware/protostar-cli/issues/187)) ([#288](https://github.com/voidprojectssoftware/protostar-cli/issues/288)) ([f9204e7](https://github.com/voidprojectssoftware/protostar-cli/commit/f9204e75dffb5dcad34cb2c8c66e7e9b63ec99a6))
* **cli:** settings in step after a pull, settings plans in words, the s answer on the question ([#353](https://github.com/voidprojectssoftware/protostar-cli/issues/353)) ([#356](https://github.com/voidprojectssoftware/protostar-cli/issues/356)) ([a6d8ea4](https://github.com/voidprojectssoftware/protostar-cli/commit/a6d8ea4f8272897bbdf8b3cb9ae1366101ca3d0d))
* **cli:** setup and status tell the truth, sync asks before installing another machine's new items, setup offers the old machine's settings ([#307](https://github.com/voidprojectssoftware/protostar-cli/issues/307)) ([#315](https://github.com/voidprojectssoftware/protostar-cli/issues/315)) ([e8072e1](https://github.com/voidprojectssoftware/protostar-cli/commit/e8072e1a0da68bd6e6f770ac5ef73d84a12854fb))
* **cli:** setup shows a styled plan before acting, --settings-from, machine named after the host ([#336](https://github.com/voidprojectssoftware/protostar-cli/issues/336)) ([#340](https://github.com/voidprojectssoftware/protostar-cli/issues/340)) ([33c6c95](https://github.com/voidprojectssoftware/protostar-cli/commit/33c6c952d91cacbad85827ecb3c4d501a7d18a3b))
* **cli:** setup without a terminal writes only the sign-in, the sign-in line names the machines, hidden --token-stdin ([#352](https://github.com/voidprojectssoftware/protostar-cli/issues/352)) ([#355](https://github.com/voidprojectssoftware/protostar-cli/issues/355)) ([103c714](https://github.com/voidprojectssoftware/protostar-cli/commit/103c714d3f2ee80dd8761d18098e0afdf0893707))
* **cli:** short help, errors to standard error, council wave 6 small list ([#354](https://github.com/voidprojectssoftware/protostar-cli/issues/354)) ([#357](https://github.com/voidprojectssoftware/protostar-cli/issues/357)) ([3b0ab81](https://github.com/voidprojectssoftware/protostar-cli/commit/3b0ab819c57db7fb3754160487008542fd615c4f))
* **cli:** skills and agents ask the registry for sync state; agent names match ignoring case and a skill whose name line alone was renamed counts as unedited ([#225](https://github.com/voidprojectssoftware/protostar-cli/issues/225)) ([#290](https://github.com/voidprojectssoftware/protostar-cli/issues/290)) ([e5f2535](https://github.com/voidprojectssoftware/protostar-cli/commit/e5f2535f0b4221f514e399a53a4ca4d3c0b2e6f7))
* **cli:** status says what came down, one --json stdout value, invalid_token, pin lines, clusters add creates ([#326](https://github.com/voidprojectssoftware/protostar-cli/issues/326)) ([#328](https://github.com/voidprojectssoftware/protostar-cli/issues/328)) ([103cfca](https://github.com/voidprojectssoftware/protostar-cli/commit/103cfca4ad730d293815509bb4eb198eaefa5a93))
* **cli:** sync and setup back up this machine's setup, sending nothing when it is unchanged ([#245](https://github.com/voidprojectssoftware/protostar-cli/issues/245)) ([#310](https://github.com/voidprojectssoftware/protostar-cli/issues/310)) ([48ee168](https://github.com/voidprojectssoftware/protostar-cli/commit/48ee1682f27d855f934fa10c428a8503649578ee))
* **cli:** WSL and any drive's home folder read as ~, sessions show and configs show say where a version came from, a new machine registers before its first push (registry[#191](https://github.com/voidprojectssoftware/protostar-cli/issues/191)) ([#293](https://github.com/voidprojectssoftware/protostar-cli/issues/293)) ([fa18858](https://github.com/voidprojectssoftware/protostar-cli/commit/fa188587b954451a83a9b1f5a98fc41d63b386c7))
* **sessions:** a SessionEnd push with nothing new to send tells the registry the session ended (registry[#221](https://github.com/voidprojectssoftware/protostar-cli/issues/221)) ([#335](https://github.com/voidprojectssoftware/protostar-cli/issues/335)) ([a4ca19b](https://github.com/voidprojectssoftware/protostar-cli/commit/a4ca19bae155607969a9d61c1f800e7df74cd75d))
* **sessions:** the SessionEnd push tells the registry the session ended, uploads go as zstd, and sessions show what the store keeps ([#322](https://github.com/voidprojectssoftware/protostar-cli/issues/322)) ([#333](https://github.com/voidprojectssoftware/protostar-cli/issues/333)) ([61667d0](https://github.com/voidprojectssoftware/protostar-cli/commit/61667d001d41c909509c575302d2f8acf2b69b76))


### Bug Fixes

* **cli:** a hook on a busy machine keeps its span; the start-up probe gets a thread of its own ([#318](https://github.com/voidprojectssoftware/protostar-cli/issues/318)) ([ea7ab93](https://github.com/voidprojectssoftware/protostar-cli/commit/ea7ab9320bba699a139c62f3ab7ba6d5f001d96b))
* **cli:** a hook's background push that fails marks its trace failed, still exits 0 and prints nothing ([#296](https://github.com/voidprojectssoftware/protostar-cli/issues/296)) ([#303](https://github.com/voidprojectssoftware/protostar-cli/issues/303)) ([39d521e](https://github.com/voidprojectssoftware/protostar-cli/commit/39d521e18df4d3da57b164368321c171e1e2b2a1))
* **cli:** configs show, pull and delete say what to name when nothing was given ([#299](https://github.com/voidprojectssoftware/protostar-cli/issues/299)) ([#300](https://github.com/voidprojectssoftware/protostar-cli/issues/300)) ([909a5d5](https://github.com/voidprojectssoftware/protostar-cli/commit/909a5d56a3266a2a214cec8661c6f076e52aecd8))
* **cli:** local secret checks use the registry's patterns where it serves them ([#363](https://github.com/voidprojectssoftware/protostar-cli/issues/363)) ([#364](https://github.com/voidprojectssoftware/protostar-cli/issues/364)) ([512129b](https://github.com/voidprojectssoftware/protostar-cli/commit/512129b9daf10c954eed6b8bbd5247d423658c62))
* **cli:** optional steps end amber, readable configs diff, sync says settings unchanged, keep ~ in settings ([#347](https://github.com/voidprojectssoftware/protostar-cli/issues/347)) ([#349](https://github.com/voidprojectssoftware/protostar-cli/issues/349)) ([39de690](https://github.com/voidprojectssoftware/protostar-cli/commit/39de69088ac86fa523fcaed81a8279c31d656107))
* **cli:** OTEL_EXPORTER_OTLP_TIMEOUT sets the exit deadline of every process but a hook, and the test receiver keeps accepting ([#282](https://github.com/voidprojectssoftware/protostar-cli/issues/282)) ([#325](https://github.com/voidprojectssoftware/protostar-cli/issues/325)) ([2847545](https://github.com/voidprojectssoftware/protostar-cli/commit/2847545e4e22ea9ee46e24f50e04cc68ee2a36a1))
* **cli:** setup's plan lists the checkout it runs in, with its project skills, agents and memory ([#344](https://github.com/voidprojectssoftware/protostar-cli/issues/344)) ([#345](https://github.com/voidprojectssoftware/protostar-cli/issues/345)) ([4347000](https://github.com/voidprojectssoftware/protostar-cli/commit/4347000c8ee1c19e988c5569c95da104f3d4c763))
* **cli:** UntracedHttp requests carry no traceparent with telemetry on ([#320](https://github.com/voidprojectssoftware/protostar-cli/issues/320)) ([#358](https://github.com/voidprojectssoftware/protostar-cli/issues/358)) ([b0dd5bb](https://github.com/voidprojectssoftware/protostar-cli/commit/b0dd5bbba6ac73df12428f3db50ba3ca87b8b752))


### Performance Improvements

* **cli:** a hook's probe warms the OTLP exporters' connection ([#302](https://github.com/voidprojectssoftware/protostar-cli/issues/302)) ([#306](https://github.com/voidprojectssoftware/protostar-cli/issues/306)) ([0313ef8](https://github.com/voidprojectssoftware/protostar-cli/commit/0313ef8704d31ad2e13beaaf5fb3aca0339f5eac))

## [0.13.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.12.0...v0.13.0) (2026-12-14)


### Features

* **cli:** a cluster brings its configuration ([#215](https://github.com/voidprojectssoftware/protostar-cli/issues/215)) ([#279](https://github.com/voidprojectssoftware/protostar-cli/issues/279)) ([758d2fc](https://github.com/voidprojectssoftware/protostar-cli/commit/758d2fcecacece5136869a791a34a20d7138846a))
* **cli:** a hook and the pushes it starts are one trace; each MCP request is its own ([#264](https://github.com/voidprojectssoftware/protostar-cli/issues/264)) ([#281](https://github.com/voidprojectssoftware/protostar-cli/issues/281)) ([28fdcb9](https://github.com/voidprojectssoftware/protostar-cli/commit/28fdcb97aef7e37c77b38b787d096871c5486800))
* **cli:** a voice of its own: milestones, a first-run welcome, the tagline and one vocabulary ([#261](https://github.com/voidprojectssoftware/protostar-cli/issues/261)) ([#280](https://github.com/voidprojectssoftware/protostar-cli/issues/280)) ([2c00cf1](https://github.com/voidprojectssoftware/protostar-cli/commit/2c00cf13e939be89ba93239aa35ed8ae92eca7bb))
* **cli:** every resource command is plural, and --help groups the commands ([#247](https://github.com/voidprojectssoftware/protostar-cli/issues/247)) ([#250](https://github.com/voidprojectssoftware/protostar-cli/issues/250)) ([a38dd22](https://github.com/voidprojectssoftware/protostar-cli/commit/a38dd22c38b567812938bb28ff83fb767616c1d0))
* **cli:** memories move moves one file to another project by id, and pull lets go of a moved file (registry[#161](https://github.com/voidprojectssoftware/protostar-cli/issues/161)) ([#283](https://github.com/voidprojectssoftware/protostar-cli/issues/283)) ([0ad042c](https://github.com/voidprojectssoftware/protostar-cli/commit/0ad042c9ad6a6c42d913ded705f0c4071b933e3f))
* **cli:** memory list and show print each file's id; show, edit and delete take --id (registry[#155](https://github.com/voidprojectssoftware/protostar-cli/issues/155)) ([#248](https://github.com/voidprojectssoftware/protostar-cli/issues/248)) ([9af23b4](https://github.com/voidprojectssoftware/protostar-cli/commit/9af23b4bbaeda12344afb8d8559a695f1c866ca8))
* **cli:** named configurations: create, edit, rename, delete, and show, diff and pull by name ([#214](https://github.com/voidprojectssoftware/protostar-cli/issues/214)) ([#254](https://github.com/voidprojectssoftware/protostar-cli/issues/254)) ([b86d3c3](https://github.com/voidprojectssoftware/protostar-cli/commit/b86d3c3fb67767490aa987f468d6b339540e5fbb))
* **cli:** one trace per command into the registry, nothing loaded when off ([#263](https://github.com/voidprojectssoftware/protostar-cli/issues/263)) ([#274](https://github.com/voidprojectssoftware/protostar-cli/issues/274)) ([cfcef63](https://github.com/voidprojectssoftware/protostar-cli/commit/cfcef639fee4fa37835ce03b05ea4996beb6d569))
* **cli:** project link lists the memory that moved and merged, and memory sync keeps file ids (registry[#160](https://github.com/voidprojectssoftware/protostar-cli/issues/160)) ([#262](https://github.com/voidprojectssoftware/protostar-cli/issues/262)) ([18b37af](https://github.com/voidprojectssoftware/protostar-cli/commit/18b37af030d9062e05e222efa3c12633bf028a81))
* **cli:** projects list and rename, and a project is named by its short name (registry[#163](https://github.com/voidprojectssoftware/protostar-cli/issues/163)) ([#269](https://github.com/voidprojectssoftware/protostar-cli/issues/269)) ([2e4ac78](https://github.com/voidprojectssoftware/protostar-cli/commit/2e4ac786de0b98c7b47a94a2d2eeeb5955d8219f))
* **cli:** protostar machines, sessions show keeps file names, and status says what is true ([#259](https://github.com/voidprojectssoftware/protostar-cli/issues/259)) ([#275](https://github.com/voidprojectssoftware/protostar-cli/issues/275)) ([185fcbb](https://github.com/voidprojectssoftware/protostar-cli/commit/185fcbb157a937153a649cc9f34badad07379fc3))
* **cli:** protostar telemetry shows, saves and tests where telemetry goes ([#265](https://github.com/voidprojectssoftware/protostar-cli/issues/265)) ([#287](https://github.com/voidprojectssoftware/protostar-cli/issues/287)) ([b0c6823](https://github.com/voidprojectssoftware/protostar-cli/commit/b0c6823eabae8c7ac077585cf041b9c20b96a2b2))
* **cli:** scripting contract: usage errors on stderr, exit codes, --json everywhere, env vars in help, read-only tokens ([#257](https://github.com/voidprojectssoftware/protostar-cli/issues/257)) ([#273](https://github.com/voidprojectssoftware/protostar-cli/issues/273)) ([ad00fa1](https://github.com/voidprojectssoftware/protostar-cli/commit/ad00fa185a7cd40ccbf574f284ec3c2063251e4e))
* **cli:** setup takes an access token, sets up checkouts already cloned and backs up the setup ([#256](https://github.com/voidprojectssoftware/protostar-cli/issues/256)) ([#272](https://github.com/voidprojectssoftware/protostar-cli/issues/272)) ([cfc0386](https://github.com/voidprojectssoftware/protostar-cli/commit/cfc03865c3306cc4aeebbfefd2a7ba1b5801fc04))
* **cli:** skills and agents history and diff, rename moves the file, quieter delete ([#258](https://github.com/voidprojectssoftware/protostar-cli/issues/258)) ([#278](https://github.com/voidprojectssoftware/protostar-cli/issues/278)) ([b0ed812](https://github.com/voidprojectssoftware/protostar-cli/commit/b0ed8126b250e4225d0e76b6d0ecf29a62de2e9c))
* **cli:** skills, agents, sessions and configs take the registry's id, and show it (registry[#156](https://github.com/voidprojectssoftware/protostar-cli/issues/156)) ([#277](https://github.com/voidprojectssoftware/protostar-cli/issues/277)) ([062b231](https://github.com/voidprojectssoftware/protostar-cli/commit/062b2319d362e24c09d8a74311d930295f0fb784))
* **cli:** tables never split ids, drop columns and footnote long text ([#255](https://github.com/voidprojectssoftware/protostar-cli/issues/255)) ([#271](https://github.com/voidprojectssoftware/protostar-cli/issues/271)) ([692082f](https://github.com/voidprojectssoftware/protostar-cli/commit/692082f3508136dacfabb4e1575e59e37af35239))
* **config:** SessionEnd backs up a changed setup in the background ([#212](https://github.com/voidprojectssoftware/protostar-cli/issues/212)) ([#244](https://github.com/voidprojectssoftware/protostar-cli/issues/244)) ([0ee7e94](https://github.com/voidprojectssoftware/protostar-cli/commit/0ee7e94dfc7bdd3eb748db5aa077d57b9f3b5fb8))
* **sync:** every push says where it came from, and show names each version's machine and system (registry[#164](https://github.com/voidprojectssoftware/protostar-cli/issues/164)) ([#286](https://github.com/voidprojectssoftware/protostar-cli/issues/286)) ([238f264](https://github.com/voidprojectssoftware/protostar-cli/commit/238f264e248133084abd595fa4812ba818675581))


### Bug Fixes

* **cli:** progress lines say how long is left in words ([#246](https://github.com/voidprojectssoftware/protostar-cli/issues/246)) ([#249](https://github.com/voidprojectssoftware/protostar-cli/issues/249)) ([5e81076](https://github.com/voidprojectssoftware/protostar-cli/commit/5e8107614b14fb8789485bb9443f0f464a62f876))

## [0.12.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.11.0...v0.12.0) (2026-12-14)


### Features

* **config:** configs diff compares two machines, or one with this machine now ([#27](https://github.com/voidprojectssoftware/protostar-cli/issues/27)) ([#239](https://github.com/voidprojectssoftware/protostar-cli/issues/239)) ([8286074](https://github.com/voidprojectssoftware/protostar-cli/commit/82860746833ba9da9d504344e854a5cbd3c1d6ac))
* **config:** configs pull applies another machine's setup after a preview ([#28](https://github.com/voidprojectssoftware/protostar-cli/issues/28)) ([#242](https://github.com/voidprojectssoftware/protostar-cli/issues/242)) ([7f23a46](https://github.com/voidprojectssoftware/protostar-cli/commit/7f23a46541911bbbc035755289e5e2ba04b746c5))
* **config:** configs secrets fills in held-back values at a hidden prompt ([#149](https://github.com/voidprojectssoftware/protostar-cli/issues/149)) ([#243](https://github.com/voidprojectssoftware/protostar-cli/issues/243)) ([d2f64a9](https://github.com/voidprojectssoftware/protostar-cli/commit/d2f64a959c941157f4cbf22d8372cbbf268d47e3))

## [0.11.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.10.0...v0.11.0) (2026-12-14)


### Features

* **cli:** protostar changelog, and what is new after an update ([#230](https://github.com/voidprojectssoftware/protostar-cli/issues/230)) ([#233](https://github.com/voidprojectssoftware/protostar-cli/issues/233)) ([7939069](https://github.com/voidprojectssoftware/protostar-cli/commit/79390692b5f80541df2567a56974cedb3c388ff9))
* **config:** back up local-scope MCP servers by project ([#229](https://github.com/voidprojectssoftware/protostar-cli/issues/229)) ([#237](https://github.com/voidprojectssoftware/protostar-cli/issues/237)) ([e76b41a](https://github.com/voidprojectssoftware/protostar-cli/commit/e76b41a738b76260a26b85f8e70b9eeef625363d))
* **config:** back up this machine's Claude Code setup ([#26](https://github.com/voidprojectssoftware/protostar-cli/issues/26)) ([#228](https://github.com/voidprojectssoftware/protostar-cli/issues/228)) ([ceea2a7](https://github.com/voidprojectssoftware/protostar-cli/commit/ceea2a7a640699118f1e93c63d84534e44209ebf))
* **memory:** back up memory nobody can place under a stand-in project ([#219](https://github.com/voidprojectssoftware/protostar-cli/issues/219)) ([#232](https://github.com/voidprojectssoftware/protostar-cli/issues/232)) ([40fb6b2](https://github.com/voidprojectssoftware/protostar-cli/commit/40fb6b2ad65bbd1f75e9a557fd72b7880fb60e9b))


### Bug Fixes

* **cli:** what's new shows on the first upgrade of a machine with no version record ([#235](https://github.com/voidprojectssoftware/protostar-cli/issues/235)) ([#236](https://github.com/voidprojectssoftware/protostar-cli/issues/236)) ([4c1920e](https://github.com/voidprojectssoftware/protostar-cli/commit/4c1920e2e04fb0543b84215db5711b4f3c33ac93))

## [0.10.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.9.0...v0.10.0) (2026-12-14)


### Features

* **cli:** memory delete, keeping the versions or erasing them with --all-versions ([#164](https://github.com/voidprojectssoftware/protostar-cli/issues/164)) ([#223](https://github.com/voidprojectssoftware/protostar-cli/issues/223)) ([22406d2](https://github.com/voidprojectssoftware/protostar-cli/commit/22406d2fd70099bd544ec0a69bd8790839e9c788))
* **cli:** memory is backed up when its transcripts were cleaned up ([#218](https://github.com/voidprojectssoftware/protostar-cli/issues/218)) ([#227](https://github.com/voidprojectssoftware/protostar-cli/issues/227)) ([4e3d11e](https://github.com/voidprojectssoftware/protostar-cli/commit/4e3d11eca92ad306981290537969405b0157edde))
* **cli:** project skills and agents sync only from the default branch ([#78](https://github.com/voidprojectssoftware/protostar-cli/issues/78)) ([#220](https://github.com/voidprojectssoftware/protostar-cli/issues/220)) ([c0ad794](https://github.com/voidprojectssoftware/protostar-cli/commit/c0ad79412b2e02480ed7824d8a69520310931c6d))
* **sessions:** sessions delete removes a session from the registry for good ([#166](https://github.com/voidprojectssoftware/protostar-cli/issues/166)) ([#221](https://github.com/voidprojectssoftware/protostar-cli/issues/221)) ([b625117](https://github.com/voidprojectssoftware/protostar-cli/commit/b62511773d26b433a7e63e675ddf3715eb59ea89))

## [0.9.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.8.1...v0.9.0) (2026-12-13)


### Features

* **memory:** a pull tells the registry which files each checkout took, so memory list names every machine holding them (registry[#101](https://github.com/voidprojectssoftware/protostar-cli/issues/101)) ([#209](https://github.com/voidprojectssoftware/protostar-cli/issues/209)) ([f078c41](https://github.com/voidprojectssoftware/protostar-cli/commit/f078c410060d341eba1c82e184f1b5d40eb42c13))

## [0.8.1](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.8.0...v0.8.1) (2026-12-13)


### Bug Fixes

* **cli:** a credentials file that cannot be read is reported, never counted as no sign-ins ([#207](https://github.com/voidprojectssoftware/protostar-cli/issues/207)) ([#208](https://github.com/voidprojectssoftware/protostar-cli/issues/208)) ([8683fde](https://github.com/voidprojectssoftware/protostar-cli/commit/8683fde491355259afdf76f6034068b9ba893a47))
* **cli:** auth logout reports a sign-in it could not remove ([#204](https://github.com/voidprojectssoftware/protostar-cli/issues/204)) ([#206](https://github.com/voidprojectssoftware/protostar-cli/issues/206)) ([c43edb6](https://github.com/voidprojectssoftware/protostar-cli/commit/c43edb65c63aaf8cf95d0400103f0a3f424b12c8))
* **cli:** retry a save that Windows refuses while the old file is open ([#202](https://github.com/voidprojectssoftware/protostar-cli/issues/202)) ([#203](https://github.com/voidprojectssoftware/protostar-cli/issues/203)) ([392f8ba](https://github.com/voidprojectssoftware/protostar-cli/commit/392f8ba8b6e19f885e4e40d59344d9c1c0e2bba7))

## [0.8.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.7.0...v0.8.0) (2026-12-13)


### Features

* **cli:** help output uses the CLI's theme ([#198](https://github.com/voidprojectssoftware/protostar-cli/issues/198)) ([#199](https://github.com/voidprojectssoftware/protostar-cli/issues/199)) ([acdd4b5](https://github.com/voidprojectssoftware/protostar-cli/commit/acdd4b50c01f32e7ea7fa592b0e0f2faffe2f4de))
* **cli:** sign in on a remote machine with an access token ([#197](https://github.com/voidprojectssoftware/protostar-cli/issues/197)) ([#200](https://github.com/voidprojectssoftware/protostar-cli/issues/200)) ([bd00330](https://github.com/voidprojectssoftware/protostar-cli/commit/bd0033033a31c823bf671f0d32f9018336cc7aff))

## [0.7.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.6.0...v0.7.0) (2026-12-13)


### Features

* **cli:** memory create and memory edit ([#164](https://github.com/voidprojectssoftware/protostar-cli/issues/164)) ([#191](https://github.com/voidprojectssoftware/protostar-cli/issues/191)) ([11c6a46](https://github.com/voidprojectssoftware/protostar-cli/commit/11c6a4605ae3190e146f2456a74812079724bb9d))
* **cli:** show, create and edit for skills and agents ([#165](https://github.com/voidprojectssoftware/protostar-cli/issues/165)) ([#192](https://github.com/voidprojectssoftware/protostar-cli/issues/192)) ([7aea8c4](https://github.com/voidprojectssoftware/protostar-cli/commit/7aea8c444c93fe85dbc90d627a2af9e2b51b8def))
* **cli:** skills list and agents list replace remote ([#162](https://github.com/voidprojectssoftware/protostar-cli/issues/162)) ([#189](https://github.com/voidprojectssoftware/protostar-cli/issues/189)) ([104fea7](https://github.com/voidprojectssoftware/protostar-cli/commit/104fea7411a2d5247017e75fcbcd1cc817fc7e1d))


### Bug Fixes

* **cli:** a memory conflict settled by keeping this machine's file stays settled ([#167](https://github.com/voidprojectssoftware/protostar-cli/issues/167)) ([#190](https://github.com/voidprojectssoftware/protostar-cli/issues/190)) ([947a9de](https://github.com/voidprojectssoftware/protostar-cli/commit/947a9de61baa55a58b771639be2f3494b7ec6ffa))
* **cli:** every message says --from=-, and --from - gets the line that works ([#195](https://github.com/voidprojectssoftware/protostar-cli/issues/195)) ([#196](https://github.com/voidprojectssoftware/protostar-cli/issues/196)) ([1729f1b](https://github.com/voidprojectssoftware/protostar-cli/commit/1729f1b905776ca9913d9cd29748bf9a55735738))
* **cli:** printed commands are safe to paste in bash, zsh and PowerShell ([#175](https://github.com/voidprojectssoftware/protostar-cli/issues/175)) ([#193](https://github.com/voidprojectssoftware/protostar-cli/issues/193)) ([f90360b](https://github.com/voidprojectssoftware/protostar-cli/commit/f90360bc7005090af152ed1c1919f3958a3ae8c5))

## [0.6.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.5.0...v0.6.0) (2026-12-13)


### Features

* **cli:** protostar sync NAME delivers one cluster ([#160](https://github.com/voidprojectssoftware/protostar-cli/issues/160)) ([#177](https://github.com/voidprojectssoftware/protostar-cli/issues/177)) ([3dfc934](https://github.com/voidprojectssoftware/protostar-cli/commit/3dfc9341dd8ec007abee755616eaf23c3e82e72f))
* **cli:** protostar update installs the newest release ([#178](https://github.com/voidprojectssoftware/protostar-cli/issues/178)) ([#182](https://github.com/voidprojectssoftware/protostar-cli/issues/182)) ([71e942d](https://github.com/voidprojectssoftware/protostar-cli/commit/71e942d1d2f21ada1b7ccf79ef9fd6ba14779e34))
* **cli:** say what protostar is waiting for ([#179](https://github.com/voidprojectssoftware/protostar-cli/issues/179)) ([#187](https://github.com/voidprojectssoftware/protostar-cli/issues/187)) ([f6d31fa](https://github.com/voidprojectssoftware/protostar-cli/commit/f6d31fa16530a78f431f0de2975f0a3ed2b85844))


### Bug Fixes

* **cli:** a memory folder protostar pulled is recognised from its own record ([#180](https://github.com/voidprojectssoftware/protostar-cli/issues/180)) ([#185](https://github.com/voidprojectssoftware/protostar-cli/issues/185)) ([c6c1a63](https://github.com/voidprojectssoftware/protostar-cli/commit/c6c1a637a4de81135a9d2fc5dde442810ce66086))
* **cli:** protostar's files never land in the current folder ([#176](https://github.com/voidprojectssoftware/protostar-cli/issues/176)) ([#183](https://github.com/voidprojectssoftware/protostar-cli/issues/183)) ([90d8ce3](https://github.com/voidprojectssoftware/protostar-cli/commit/90d8ce362e056f18ab672f4c364d9fb75d95bde8))
* **cli:** uninstall removes only protostar's own files from a shared folder ([#184](https://github.com/voidprojectssoftware/protostar-cli/issues/184)) ([#186](https://github.com/voidprojectssoftware/protostar-cli/issues/186)) ([adbefa0](https://github.com/voidprojectssoftware/protostar-cli/commit/adbefa055d215bca21d69dde779aa0f7beb2ea08))

## [0.5.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.4.0...v0.5.0) (2026-12-12)


### Features

* **auth:** access tokens sign in a machine without a browser ([#158](https://github.com/voidprojectssoftware/protostar-cli/issues/158)) ([#171](https://github.com/voidprojectssoftware/protostar-cli/issues/171)) ([437bff3](https://github.com/voidprojectssoftware/protostar-cli/commit/437bff349500713dfbf7d054832e6bb27b2aa72a))
* **cli:** memory list and memory show browse memory across projects ([#163](https://github.com/voidprojectssoftware/protostar-cli/issues/163)) ([#169](https://github.com/voidprojectssoftware/protostar-cli/issues/169)) ([e349c32](https://github.com/voidprojectssoftware/protostar-cli/commit/e349c321459edd383051a7a38d68ca9a92556578))
* **cli:** one theme, the Void Projects mark and shorter output ([#155](https://github.com/voidprojectssoftware/protostar-cli/issues/155)) ([#170](https://github.com/voidprojectssoftware/protostar-cli/issues/170)) ([8858835](https://github.com/voidprojectssoftware/protostar-cli/commit/8858835bb85e747d57e9e762f0c69245193783fc))
* **cli:** protostar cluster groups skills, agents and projects under a name ([#159](https://github.com/voidprojectssoftware/protostar-cli/issues/159)) ([#173](https://github.com/voidprojectssoftware/protostar-cli/issues/173)) ([6005d74](https://github.com/voidprojectssoftware/protostar-cli/commit/6005d74cc9b9dc1425d7a30b65bffa51c8aad16f))
* **cli:** protostar sync pushes then pulls skills, agents and memory ([#152](https://github.com/voidprojectssoftware/protostar-cli/issues/152)) ([#157](https://github.com/voidprojectssoftware/protostar-cli/issues/157)) ([62fa04f](https://github.com/voidprojectssoftware/protostar-cli/commit/62fa04f22c3a9a9705dc44f185154ac5fc157677))


### Bug Fixes

* **cli:** sync and setup work where Claude Code is installed but has never run ([#172](https://github.com/voidprojectssoftware/protostar-cli/issues/172)) ([#174](https://github.com/voidprojectssoftware/protostar-cli/issues/174)) ([e5d3f1a](https://github.com/voidprojectssoftware/protostar-cli/commit/e5d3f1a4af87a46320a1082507f327f8317d45f5))

## [0.4.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.3.0...v0.4.0) (2026-12-10)


### Features

* **mcp:** get_agent names the personal scope, and get_session_agents lists a session's agents ([#142](https://github.com/voidprojectssoftware/protostar-cli/issues/142)) ([#146](https://github.com/voidprojectssoftware/protostar-cli/issues/146)) ([6f8fa0f](https://github.com/voidprojectssoftware/protostar-cli/commit/6f8fa0f7bc892025d35945bb925fc1b6293f092d))


### Bug Fixes

* **agents:** a name: edit, settled refusals, duplicate files and project agents in setup ([#143](https://github.com/voidprojectssoftware/protostar-cli/issues/143)) ([#147](https://github.com/voidprojectssoftware/protostar-cli/issues/147)) ([74b3c2f](https://github.com/voidprojectssoftware/protostar-cli/commit/74b3c2f1b99ba3287cd0d0162118e49729352ba1))
* **agents:** recognise an unsynced copy of a renamed or deleted agent, and add agents dismiss ([#141](https://github.com/voidprojectssoftware/protostar-cli/issues/141)) ([#144](https://github.com/voidprojectssoftware/protostar-cli/issues/144)) ([0ca2961](https://github.com/voidprojectssoftware/protostar-cli/commit/0ca2961a06409c73d1c2d7613cdfd8cc2475190b))

## [0.3.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.2.0...v0.3.0) (2026-11-24)


### Features

* **agents:** back up custom agents with agents push and at SessionEnd ([#124](https://github.com/voidprojectssoftware/protostar-cli/issues/124)) ([#130](https://github.com/voidprojectssoftware/protostar-cli/issues/130)) ([c97862c](https://github.com/voidprojectssoftware/protostar-cli/commit/c97862c1f54154f7c340f3f19f9a3778ae3bd1f7))
* **agents:** install or update custom agents on any machine with agents remote, agents pull and setup ([#125](https://github.com/voidprojectssoftware/protostar-cli/issues/125)) ([#132](https://github.com/voidprojectssoftware/protostar-cli/issues/132)) ([f65c4c8](https://github.com/voidprojectssoftware/protostar-cli/commit/f65c4c8a98a1b5e4f0b35aac988ec20bf20c6f80))
* **agents:** keep both with agents push --as, and say what happens to agents an unlink leaves behind ([#133](https://github.com/voidprojectssoftware/protostar-cli/issues/133)) ([#140](https://github.com/voidprojectssoftware/protostar-cli/issues/140)) ([a593d53](https://github.com/voidprojectssoftware/protostar-cli/commit/a593d53b93d5d874d90696526d99e2ed6c25e927))
* **agents:** rename or delete a custom agent with agents rename and agents delete ([#127](https://github.com/voidprojectssoftware/protostar-cli/issues/127)) ([#135](https://github.com/voidprojectssoftware/protostar-cli/issues/135)) ([90954ff](https://github.com/voidprojectssoftware/protostar-cli/commit/90954ffa5349e97f9becb8d9464a633a0734808c))
* **agents:** sessions show lists the custom agents a session used, and MCP finds and reads agents ([#126](https://github.com/voidprojectssoftware/protostar-cli/issues/126)) ([#131](https://github.com/voidprojectssoftware/protostar-cli/issues/131)) ([e0e8a0f](https://github.com/voidprojectssoftware/protostar-cli/commit/e0e8a0f907c1d602ceac19837cdf664dfe82f8ab))
* **cli:** commands check the registry's capabilities before using a feature ([#110](https://github.com/voidprojectssoftware/protostar-cli/issues/110), [#114](https://github.com/voidprojectssoftware/protostar-cli/issues/114)) ([#118](https://github.com/voidprojectssoftware/protostar-cli/issues/118)) ([7dda89e](https://github.com/voidprojectssoftware/protostar-cli/commit/7dda89ea6d66f9d0a0815ce944485f16ec3d7ea6))
* **cli:** memory changed on two machines comes together ([#47](https://github.com/voidprojectssoftware/protostar-cli/issues/47)) ([#107](https://github.com/voidprojectssoftware/protostar-cli/issues/107)) ([7a03399](https://github.com/voidprojectssoftware/protostar-cli/commit/7a033994596c7e32150e90882805d220b4ec543a))
* **cli:** memory pull brings a project's memory to every machine ([#46](https://github.com/voidprojectssoftware/protostar-cli/issues/46)) ([#106](https://github.com/voidprojectssoftware/protostar-cli/issues/106)) ([0a509b7](https://github.com/voidprojectssoftware/protostar-cli/commit/0a509b76c42bce5f5e072477ab9f74a01653e27a))
* **cli:** memory push and status back up agent memory ([#45](https://github.com/voidprojectssoftware/protostar-cli/issues/45)) ([#105](https://github.com/voidprojectssoftware/protostar-cli/issues/105)) ([65128a4](https://github.com/voidprojectssoftware/protostar-cli/commit/65128a42e3691207e74c2ea9dbcac27f3b516e6a))
* **cli:** protostar status shows whether background sync is working ([#30](https://github.com/voidprojectssoftware/protostar-cli/issues/30)) ([#108](https://github.com/voidprojectssoftware/protostar-cli/issues/108)) ([2fdb025](https://github.com/voidprojectssoftware/protostar-cli/commit/2fdb0256386b55a0338e5643308f674ea0da0080))
* **mcp:** protostar mcp serves history and memory to agents as read-only tools ([#13](https://github.com/voidprojectssoftware/protostar-cli/issues/13)) ([#117](https://github.com/voidprojectssoftware/protostar-cli/issues/117)) ([cd96a58](https://github.com/voidprojectssoftware/protostar-cli/commit/cd96a58fa0313f11b2015c4e9d432cd8f3f41896))
* **search:** protostar search over sessions and memory ([#20](https://github.com/voidprojectssoftware/protostar-cli/issues/20)) ([#113](https://github.com/voidprojectssoftware/protostar-cli/issues/113)) ([4eb7027](https://github.com/voidprojectssoftware/protostar-cli/commit/4eb702749b0603ff054423b5d47d9f505c59c8d0))
* **sessions:** sessions show lists the skills a session used ([#115](https://github.com/voidprojectssoftware/protostar-cli/issues/115)) ([#120](https://github.com/voidprojectssoftware/protostar-cli/issues/120)) ([47b3305](https://github.com/voidprojectssoftware/protostar-cli/commit/47b33052cafd48f7909a87d1c17fcfd9f6afb3d3))
* **sessions:** sessions show reads a backed-up session as a conversation ([#19](https://github.com/voidprojectssoftware/protostar-cli/issues/19)) ([#111](https://github.com/voidprojectssoftware/protostar-cli/issues/111)) ([e60e84e](https://github.com/voidprojectssoftware/protostar-cli/commit/e60e84e295c944df721c2a5fda731ba8ecee1ad6))
* **sessions:** structured --json results and error codes for agents ([#21](https://github.com/voidprojectssoftware/protostar-cli/issues/21)) ([#109](https://github.com/voidprojectssoftware/protostar-cli/issues/109)) ([b154fd9](https://github.com/voidprojectssoftware/protostar-cli/commit/b154fd987c92a4d1631a3a016e451c411d2b8e56))


### Bug Fixes

* **cli:** refuse an option the command does not declare ([#89](https://github.com/voidprojectssoftware/protostar-cli/issues/89)) ([#100](https://github.com/voidprojectssoftware/protostar-cli/issues/100)) ([570c80f](https://github.com/voidprojectssoftware/protostar-cli/commit/570c80ff08169301d5a4de07e7a3f1470af0abe3))
* **projects:** say what happens to skills an unlink leaves behind ([#129](https://github.com/voidprojectssoftware/protostar-cli/issues/129)) ([#137](https://github.com/voidprojectssoftware/protostar-cli/issues/137)) ([21d519f](https://github.com/voidprojectssoftware/protostar-cli/commit/21d519f63c633d73141ed3be869e14944e42bb0b))
* **sessions:** link subagents only through their call, and harden show and the capture hook ([#121](https://github.com/voidprojectssoftware/protostar-cli/issues/121), [#122](https://github.com/voidprojectssoftware/protostar-cli/issues/122)) ([#123](https://github.com/voidprojectssoftware/protostar-cli/issues/123)) ([b1c88bf](https://github.com/voidprojectssoftware/protostar-cli/commit/b1c88bfccc339273cef08f4c8f274770901fd9c3))
* **setup:** name every skill that needs a decision and never say already set up while one does ([#92](https://github.com/voidprojectssoftware/protostar-cli/issues/92)) ([#103](https://github.com/voidprojectssoftware/protostar-cli/issues/103)) ([e7e0b53](https://github.com/voidprojectssoftware/protostar-cli/commit/e7e0b5367248ab3d910e0fd0ddb6c273843c260d))
* **skills:** after project unlink, remote, pull and push agree whose a pulled project skill is ([#95](https://github.com/voidprojectssoftware/protostar-cli/issues/95)) ([#104](https://github.com/voidprojectssoftware/protostar-cli/issues/104)) ([eebec76](https://github.com/voidprojectssoftware/protostar-cli/commit/eebec76d21f572fd9505dbecfaf7ca095f5c9c91))
* **skills:** never send a base recorded against another project ([#138](https://github.com/voidprojectssoftware/protostar-cli/issues/138)) ([#139](https://github.com/voidprojectssoftware/protostar-cli/issues/139)) ([02b930d](https://github.com/voidprojectssoftware/protostar-cli/commit/02b930db3e91df588ba2f8ea98985f96f224175d))
* **skills:** push --as refuses a new name already taken in its scope, here or in the registry ([#94](https://github.com/voidprojectssoftware/protostar-cli/issues/94)) ([#102](https://github.com/voidprojectssoftware/protostar-cli/issues/102)) ([b9500da](https://github.com/voidprojectssoftware/protostar-cli/commit/b9500da3cef17522cf9f4b886fc4bf366c769af7))
* **skills:** push and setup never undo a delete or rename made in the registry, and pull follows a rename ([#58](https://github.com/voidprojectssoftware/protostar-cli/issues/58)) ([#99](https://github.com/voidprojectssoftware/protostar-cli/issues/99)) ([e0df6f1](https://github.com/voidprojectssoftware/protostar-cli/commit/e0df6f13ba689dd20e2504527b48368eca4b9344))
* **skills:** recognise an unsynced copy of a renamed or deleted skill, and add skills dismiss ([#128](https://github.com/voidprojectssoftware/protostar-cli/issues/128)) ([#136](https://github.com/voidprojectssoftware/protostar-cli/issues/136)) ([c9ae8a0](https://github.com/voidprojectssoftware/protostar-cli/commit/c9ae8a0bbe8c50ba37fffdf7c88cb56bbf4d9817))


### Performance Improvements

* **sessions:** draw sessions show text without per-line Spectre rendering ([#112](https://github.com/voidprojectssoftware/protostar-cli/issues/112)) ([#119](https://github.com/voidprojectssoftware/protostar-cli/issues/119)) ([39530f7](https://github.com/voidprojectssoftware/protostar-cli/commit/39530f72615306b541286260168e54b629959a01))

## [0.2.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.1.0...v0.2.0) (2026-11-20)


### Features

* **cli:** back up local skills to the registry with skills push ([#40](https://github.com/voidprojectssoftware/protostar-cli/issues/40)) ([#43](https://github.com/voidprojectssoftware/protostar-cli/issues/43)) ([581b0ad](https://github.com/voidprojectssoftware/protostar-cli/commit/581b0adbfe3abcf34f1a0482c8b2fcf4b8aed002))
* **cli:** capture hook backs up a skill when it changes ([#42](https://github.com/voidprojectssoftware/protostar-cli/issues/42)) ([#49](https://github.com/voidprojectssoftware/protostar-cli/issues/49)) ([5abd589](https://github.com/voidprojectssoftware/protostar-cli/commit/5abd589804f7d92e002c755180a1513ac9703056))
* **cli:** harness-agnostic skill discovery (PROT-54) ([#13](https://github.com/voidprojectssoftware/protostar-cli/issues/13)) ([b88aefa](https://github.com/voidprojectssoftware/protostar-cli/commit/b88aefac55669e8c5c739c2783e83ab3123e3de5))
* **cli:** protostar project shows a folder's project, and links or unlinks it ([#57](https://github.com/voidprojectssoftware/protostar-cli/issues/57)) ([#61](https://github.com/voidprojectssoftware/protostar-cli/issues/61)) ([344c43c](https://github.com/voidprojectssoftware/protostar-cli/commit/344c43c39c42681bdd9f4a5de1494f4951a3f270))
* **cli:** protostar setup signs in, installs hooks, pulls skills and backs up sessions in one command ([#29](https://github.com/voidprojectssoftware/protostar-cli/issues/29)) ([#72](https://github.com/voidprojectssoftware/protostar-cli/issues/72)) ([8ce6e7e](https://github.com/voidprojectssoftware/protostar-cli/commit/8ce6e7ed38398e283ae78540a0cc9d3b6aec68d5))
* **cli:** skills remote and skills pull ([#22](https://github.com/voidprojectssoftware/protostar-cli/issues/22), [#23](https://github.com/voidprojectssoftware/protostar-cli/issues/23)) ([#51](https://github.com/voidprojectssoftware/protostar-cli/issues/51)) ([d9b9f11](https://github.com/voidprojectssoftware/protostar-cli/commit/d9b9f11b0a7f71d4bbf99258c886aac6dcab936e))
* **sessions:** back up session transcripts with sessions push, status and list ([#14](https://github.com/voidprojectssoftware/protostar-cli/issues/14)) ([#53](https://github.com/voidprojectssoftware/protostar-cli/issues/53)) ([c76c7f0](https://github.com/voidprojectssoftware/protostar-cli/commit/c76c7f04c7d5a74b6cb3a136db7b42505b0691f5))
* **sessions:** first push of a large history goes newest first, shows progress, and resumes ([#54](https://github.com/voidprojectssoftware/protostar-cli/issues/54)) ([#62](https://github.com/voidprojectssoftware/protostar-cli/issues/62)) ([55d37ae](https://github.com/voidprojectssoftware/protostar-cli/commit/55d37ae051e2accc9559a33950f1593ea80a0d65))
* **sessions:** hand session backups to a detached background push ([#15](https://github.com/voidprojectssoftware/protostar-cli/issues/15)) ([#55](https://github.com/voidprojectssoftware/protostar-cli/issues/55)) ([cde03f7](https://github.com/voidprojectssoftware/protostar-cli/commit/cde03f7baa83346a5b814026d639da197f6d902b))
* **sessions:** list this machine's pending sessions in sessions list ([#18](https://github.com/voidprojectssoftware/protostar-cli/issues/18)) ([#66](https://github.com/voidprojectssoftware/protostar-cli/issues/66)) ([c3debd2](https://github.com/voidprojectssoftware/protostar-cli/commit/c3debd2135c88cdede277b78cf8ef674e70b0203))
* **sessions:** push --verify and status --verify check backups against the registry ([#68](https://github.com/voidprojectssoftware/protostar-cli/issues/68)) ([#71](https://github.com/voidprojectssoftware/protostar-cli/issues/71)) ([231e907](https://github.com/voidprojectssoftware/protostar-cli/commit/231e907d742e82144bb1694412ada8cd27915a5c))
* **sessions:** send each session's project facts with its backup ([#56](https://github.com/voidprojectssoftware/protostar-cli/issues/56)) ([#58](https://github.com/voidprojectssoftware/protostar-cli/issues/58)) ([f3585e1](https://github.com/voidprojectssoftware/protostar-cli/commit/f3585e1d160d7afde32224db188a978588eb65e6))
* **skills:** back up and pull project skills as their project's own (protostar-registry[#30](https://github.com/voidprojectssoftware/protostar-cli/issues/30)) ([#63](https://github.com/voidprojectssoftware/protostar-cli/issues/63)) ([64d7100](https://github.com/voidprojectssoftware/protostar-cli/commit/64d7100c1d5d5da0d6edce4c91d4c74c46b877e0))
* **skills:** skills rename and skills delete, and link says what moved ([#44](https://github.com/voidprojectssoftware/protostar-cli/issues/44)) ([#69](https://github.com/voidprojectssoftware/protostar-cli/issues/69)) ([8d96504](https://github.com/voidprojectssoftware/protostar-cli/commit/8d9650469400c93287a0f6d89c05e14eb4f6c179))


### Bug Fixes

* **auth:** an unreachable registry is a result, not a raw OIDC discovery error ([#93](https://github.com/voidprojectssoftware/protostar-cli/issues/93)) ([#97](https://github.com/voidprojectssoftware/protostar-cli/issues/97)) ([d20b69e](https://github.com/voidprojectssoftware/protostar-cli/commit/d20b69e05d7a6f636e2449536a3d684dc2999730))
* **cli:** an option before the first command gets the placement message ([#96](https://github.com/voidprojectssoftware/protostar-cli/issues/96)) ([#98](https://github.com/voidprojectssoftware/protostar-cli/issues/98)) ([2fc16d0](https://github.com/voidprojectssoftware/protostar-cli/commit/2fc16d0bdd8db3d7a6cf58b744497561e8e8b749))
* **cli:** compare same-name skills by content before skipping ([#50](https://github.com/voidprojectssoftware/protostar-cli/issues/50)) ([f0483f2](https://github.com/voidprojectssoftware/protostar-cli/commit/f0483f20b8a1bcd9d6424688c4b3955f83335691))
* **cli:** hooks use the registry chosen at setup ([#75](https://github.com/voidprojectssoftware/protostar-cli/issues/75)) ([#80](https://github.com/voidprojectssoftware/protostar-cli/issues/80)) ([56763c2](https://github.com/voidprojectssoftware/protostar-cli/commit/56763c29f555f5afeb5eefaf7e44e5bedc99f2f1))
* **cli:** refuse an option typed before its subcommand ([#84](https://github.com/voidprojectssoftware/protostar-cli/issues/84)) ([#88](https://github.com/voidprojectssoftware/protostar-cli/issues/88)) ([66eeb47](https://github.com/voidprojectssoftware/protostar-cli/commit/66eeb4743e37390d37a3107f9355a9720622408e))
* **cli:** retry a session whose background backup failed ([#77](https://github.com/voidprojectssoftware/protostar-cli/issues/77)) ([#82](https://github.com/voidprojectssoftware/protostar-cli/issues/82)) ([a1ec5f3](https://github.com/voidprojectssoftware/protostar-cli/commit/a1ec5f3bd30720e7261b26641abf111e57f294eb))
* **cli:** sessions list says when a filter matched nothing, and a run that did not back everything up never reads 100% done ([#79](https://github.com/voidprojectssoftware/protostar-cli/issues/79)) ([#83](https://github.com/voidprojectssoftware/protostar-cli/issues/83)) ([da891fa](https://github.com/voidprojectssoftware/protostar-cli/commit/da891fa1e310a0e9c12dd5e286ac5dfa51532ceb))
* **install:** Windows installer works under Windows PowerShell 5.1 ([#90](https://github.com/voidprojectssoftware/protostar-cli/issues/90)) ([#91](https://github.com/voidprojectssoftware/protostar-cli/issues/91)) ([f27b462](https://github.com/voidprojectssoftware/protostar-cli/commit/f27b462b88c2f3743c7aa7da3378d897e89ee8c0))
* **sessions:** re-register the machine when the registry forgets it ([#60](https://github.com/voidprojectssoftware/protostar-cli/issues/60)) ([#64](https://github.com/voidprojectssoftware/protostar-cli/issues/64)) ([839385a](https://github.com/voidprojectssoftware/protostar-cli/commit/839385a26f13a4e5ee7947b32a43798bdc0b3289))
* **sessions:** register and re-upload a transcript the registry lost ([#65](https://github.com/voidprojectssoftware/protostar-cli/issues/65)) ([#67](https://github.com/voidprojectssoftware/protostar-cli/issues/67)) ([84a5cb5](https://github.com/voidprojectssoftware/protostar-cli/commit/84a5cb561bbdfad1cd8d4d980117b4c874101f47))
* **setup:** the skills step backs up this machine's skills before pulling ([#76](https://github.com/voidprojectssoftware/protostar-cli/issues/76)) ([#87](https://github.com/voidprojectssoftware/protostar-cli/issues/87)) ([8e8a779](https://github.com/voidprojectssoftware/protostar-cli/commit/8e8a779920c402d67b13a22cf1a6e4a3da41a72a))
* **skills:** concurrent edits are refused and shown as changed here and in the registry, never overwritten ([#52](https://github.com/voidprojectssoftware/protostar-cli/issues/52)) ([#85](https://github.com/voidprojectssoftware/protostar-cli/issues/85)) ([664090c](https://github.com/voidprojectssoftware/protostar-cli/commit/664090c469ba45f7e37d6154e200be1d613157c0))
* **skills:** ledger records follow a skill a link moved to another project ([#70](https://github.com/voidprojectssoftware/protostar-cli/issues/70)) ([#81](https://github.com/voidprojectssoftware/protostar-cli/issues/81)) ([7841295](https://github.com/voidprojectssoftware/protostar-cli/commit/7841295170967469964c393bee854d75d2bf9d76))
* **skills:** skills push checks the registry still has what the ledger says it backed up ([#74](https://github.com/voidprojectssoftware/protostar-cli/issues/74)) ([#86](https://github.com/voidprojectssoftware/protostar-cli/issues/86)) ([7761d87](https://github.com/voidprojectssoftware/protostar-cli/commit/7761d87c8e182981637424278304e583fb5cb488))
* **uninstall:** delete own running binary on Windows (PROT-52) ([#11](https://github.com/voidprojectssoftware/protostar-cli/issues/11)) ([0fb554c](https://github.com/voidprojectssoftware/protostar-cli/commit/0fb554c543937d5f3f730dc4491fe2db424a7943))

## [0.1.0](https://github.com/voidprojectssoftware/protostar-cli/compare/v0.0.1...v0.1.0) (2026-06-04)


### Features

* add auth login/logout/status commands (PROT-7) ([#8](https://github.com/voidprojectssoftware/protostar-cli/issues/8)) ([7fa225c](https://github.com/voidprojectssoftware/protostar-cli/commit/7fa225c6a50953fb06bb0e8760cfc5afaa6029ad))
* add edge prerelease channel and start stable at 0.1.0 (PROT-40) ([#4](https://github.com/voidprojectssoftware/protostar-cli/issues/4)) ([66e887a](https://github.com/voidprojectssoftware/protostar-cli/commit/66e887a303a96a8d34a76445cccbfa907ebbc2bd))
* **cli:** install capture hooks into the harness (PROT-8) ([#7](https://github.com/voidprojectssoftware/protostar-cli/issues/7)) ([e790d17](https://github.com/voidprojectssoftware/protostar-cli/commit/e790d17845eae48c113fae14d39ebd7e8b57dc22))
* installable protostar CLI (PROT-6) ([#1](https://github.com/voidprojectssoftware/protostar-cli/issues/1)) ([854a3a5](https://github.com/voidprojectssoftware/protostar-cli/commit/854a3a561e62b72617d029458aefbb344544285c))
