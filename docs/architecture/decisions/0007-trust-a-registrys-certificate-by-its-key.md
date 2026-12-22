# 0007. Trust a registry's certificate by its key, once a person has compared the fingerprint

- **Status:** accepted 2026-12-21
- **Date:** 2026-12-21

## Context

A registry on a home network has a certificate that no authority signed. Every person had to copy the file to every machine
and trust it there, and on Linux export `SSL_CERT_DIR` for good, also for the shells that hooks run in. SSH settled the same
problem long ago: show a fingerprint, let a person compare it, remember the key.

The risk is that this is the one place where a certificate the platform refused is accepted. A mistake here sends sessions
and tokens to whoever answers.

## Decision

- **What is remembered is the key,** as `sha256/<base64>` of SHA-256 over the certificate's SubjectPublicKeyInfo, which the
  registry prints too. A certificate renewed with the same key is accepted without asking.
- **It is kept for one origin** (scheme, host and port), in `trusted-keys.json` in protostar's folder. A file that cannot be read
  stops the request rather than counting as empty.
- **Only `setup` and `auth login` can add one,** by a yes on a terminal, with no as the default, or by `--trust-certificate`
  with the expected fingerprint. `--yes` and `--json` never do. They read the certificate first, on a connection that is
  hung up inside the handshake.
- **Only a missing authority can be vouched for.** The platform must report `RemoteCertificateChainErrors` and nothing else,
  with no chain status but `UntrustedRoot` and `PartialChain`. Anything not on that list is refused. The name and the dates
  are checked again in our own code. All of this holds for a remembered key too.
- **Once a key is remembered it is required,** also when the machine comes to trust the certificate. Another key is refused with
  both fingerprints, and never asked about. `--trust-certificate` or `auth forget-certificate` is the way out.
- **One place opens connections to a registry,** `RegistryConnections`. An origin with no key gets ordinary connections with no
  callback. An origin with a key gets connections of its own, which follow no redirect. The check runs in the TLS handshake, so
  nothing has been sent when it refuses.
- **Nothing else uses a remembered key.** GitHub and telemetry go over `UntracedHttp`. That includes telemetry relayed through
  the registry itself, which such a registry therefore does not get.

`CertificateArchitectureTests` fails the build on an `HttpClient` that is neither the registry's nor named as something else,
on connections opened elsewhere, and on a certificate callback anywhere else. `RegistryCertificateTests` runs each refusal
against a real TLS server and checks that it read nothing.

## Consequences

- One yes for each machine and registry replaces copying the file. The browser still warns at sign-in, since it does its own check.
- The first yes is only as good as the comparison. Nothing here protects someone who answers without comparing.
- A registry that moves to a certificate from a public authority has a new key, so `auth forget-certificate` is needed once.
- Platforms validate differently, so what each reports for these certificates is checked in CI: `RegistryCertificateTests` runs on
  Linux and Windows with the other tests, and on macOS in a job of its own, `certificates (macos-latest)`. Where a
  platform reports something beyond the two statuses for a self-signed certificate, protostar refuses it.
