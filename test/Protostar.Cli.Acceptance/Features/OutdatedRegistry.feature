Feature: A registry older than 0.14.0, or on another API major, is refused with how to fix it
  As a developer whose registry was not updated when protostar was
  I want every command to stop before it writes anything, naming both versions and how to update the registry
  So that I update the registry once instead of meeting a different "too old" message feature by feature

  # cli#372. The version is /v1/meta's `version`. A release older than 0.14.0 is refused; a dev build (a pre-release
  # version, or none) is judged by its capabilities; any registry that lacks one every 0.14.0 registry lists is refused.
  # Hooks against such a registry do nothing and stay quiet: CaptureServiceTests and HookModeArchitectureTests.

  Scenario: A release older than 0.14.0 is refused by name before anything else is asked
    Given a fake claude-code harness
    And I am signed in to a registry that reports version "0.13.2" and lists every 0.14.0 capability
    When I run protostar with "sessions list --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "needs registry 0.14.0 or newer, but"
    And the output contains "is 0.13.2"
    And the output, with line breaks joined, contains "./registry.sh update"
    And the registry was asked only for its capabilities

  Scenario: With --json the refusal is the error object with code registry_outdated, on standard output only
    Given a fake claude-code harness
    And I am signed in to a registry that reports version "0.12.0" and lists every 0.14.0 capability
    When I run protostar with "sessions list --harness-home {harnessHome} --json --registry {registry}"
    Then the exit code is 1
    And standard output is the JSON error "registry_outdated"
    And standard error is empty
    And the registry was asked only for its capabilities

  Scenario: A registry that lists no capabilities is refused whatever it is
    Given a fake claude-code harness
    And I am signed in to a registry that lists no capabilities
    When I run protostar with "memories --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "needs registry 0.14.0 or newer"
    And the output, with line breaks joined, contains "it lists no capabilities"
    And the registry was asked only for its capabilities

  Scenario: A dev build is judged by its capabilities, and one without a 0.14.0 capability is refused
    Given a fake claude-code harness
    And I am signed in to a registry that reports version "0.14.1-alpha.0.3" and lists every 0.14.0 capability but "sync-state"
    When I run protostar with "sessions list --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output, with line breaks joined, contains "is 0.14.1-alpha.0.3 and it does not list `sync-state`"
    And the registry was asked only for its capabilities

  Scenario: A dev build that lists every 0.14.0 capability is used, whatever version it reports
    Given a fake claude-code harness
    And I am signed in to a registry that reports version "0.1.0-alpha.0" and lists every 0.14.0 capability
    And the registry answers "GET /v1/transcripts?" with status 200 and '[]'
    When I run protostar with "sessions list --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And the output does not contain "needs registry"

  Scenario: Signing in to an older registry is refused before the browser opens
    Given I am signed in to a registry that reports version "0.13.0" and lists every 0.14.0 capability
    When I run protostar with "auth login --no-browser --registry {registry}"
    Then the exit code is 1
    And the output contains "needs registry 0.14.0 or newer"
    And the registry was asked only for its capabilities

  Scenario: setup with an access token stops before it installs a hook
    Given a fake claude-code harness
    And I am signed in to a registry that reports version "0.13.0" and lists every 0.14.0 capability
    When I run protostar with "setup --yes --token protostar_pat_abc --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "needs registry 0.14.0 or newer"
    And the harness settings do not contain "capture"

  # The refusal is safe because every command asks /v1/meta before its first write. The stub answers every request it
  # was not told about with 500, so a command that wrote anything before asking would show it in the requests.
  Scenario Outline: <command> against a 0.12.0 registry refuses before it writes anything
    Given a fake claude-code harness
    And a global skill named "notes" in the harness
    And an agent named "reviewer" in the harness
    And a session transcript "7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d" in the harness
    And a memory file "deploy.md" in the harness that no transcript accounts for
    And I am signed in to a registry that reports version "0.12.0" and lists every 0.14.0 capability
    When I run protostar with "<command> <arguments> --json --registry {registry}"
    Then the exit code is 1
    And standard output is the JSON error "registry_outdated"
    And the registry received no write

    Examples:
      | command           | arguments                                                       |
      | skills push       | --harness-home {harnessHome}                                    |
      | skills pull       | --harness-home {harnessHome}                                    |
      | skills delete     | notes --personal-only --yes --harness-home {harnessHome}        |
      | skills rename     | notes notes2 --personal-only                                    |
      | agents push       | --harness-home {harnessHome}                                    |
      | agents delete     | reviewer --personal-only --yes --harness-home {harnessHome}     |
      | memories push     | --harness-home {harnessHome}                                    |
      | memories delete   | deploy.md --yes --harness-home {harnessHome}                    |
      | sessions push     | --harness-home {harnessHome}                                    |
      | configs push      | --harness-home {harnessHome}                                    |
      | clusters create   | team                                                            |
      | machines rename   | laptop                                                          |
      | auth token create | --name ci                                                       |

  # sync checks the sign-in first, which a registry of any version answers, so the stub answers it here too.
  Scenario: sync against a 0.12.0 registry refuses before it writes anything
    Given a fake claude-code harness
    And a global skill named "notes" in the harness
    And I am signed in to a registry that reports version "0.12.0" and lists every 0.14.0 capability
    And PROTOSTAR_TOKEN is "protostar_pat_outdated"
    And the registry answers "GET /v1/access-tokens/current " with:
      """
      {"accessToken":{"id":"1d8509b1-d259-416b-8923-041c0c425976","name":"laptop","readOnly":false,"expiresAt":"2099-01-01T00:00:00+00:00"},"login":"priya"}
      """
    When I run protostar with "sync --yes --json --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And standard output is the JSON error "registry_outdated"
    And the registry received no write

  # cli#394: a registry on another API major (newer or older) is refused the same way, before anything is written, with its own
  # message (which says whether to update protostar or the registry) and the code registry_incompatible. The stored session
  # here is a browser sign-in, so sync and setup check it against /v1/meta too, not only an access token.
  Scenario: A registry on another API major is refused with how to fix it, before anything else is asked
    Given a fake claude-code harness
    And I am signed in to a registry that speaks only API v2
    When I run protostar with "sessions list --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output, with line breaks joined, contains "speaks registry API v1, but the registry supports v2"
    And the output, with line breaks joined, contains "protostar update"
    And the registry was asked only for its capabilities

  Scenario Outline: <command> against a registry on another API major refuses before it writes anything
    Given a fake claude-code harness
    And a global skill named "notes" in the harness
    And an agent named "reviewer" in the harness
    And a session transcript "7d3c9a52-1f4e-4b8a-9c0d-2e6f8a1b3c4d" in the harness
    And a memory file "deploy.md" in the harness that no transcript accounts for
    And I am signed in to a registry that speaks only API v2
    When I run protostar with "<command> <arguments> --json --registry {registry}"
    Then the exit code is 1
    And standard output is the JSON error "registry_incompatible"
    And the registry received no write

    Examples:
      | command           | arguments                                                       |
      | sync              | --yes --harness-home {harnessHome}                              |
      | setup             | --yes --harness-home {harnessHome}                              |
      | skills push       | --harness-home {harnessHome}                                    |
      | skills pull       | --harness-home {harnessHome}                                    |
      | skills delete     | notes --personal-only --yes --harness-home {harnessHome}        |
      | skills rename     | notes notes2 --personal-only                                    |
      | agents push       | --harness-home {harnessHome}                                    |
      | agents delete     | reviewer --personal-only --yes --harness-home {harnessHome}     |
      | memories push     | --harness-home {harnessHome}                                    |
      | memories delete   | deploy.md --yes --harness-home {harnessHome}                    |
      | sessions push     | --harness-home {harnessHome}                                    |
      | configs push      | --harness-home {harnessHome}                                    |
      | clusters create   | team                                                            |
      | machines rename   | laptop                                                          |
      | auth token create | --name ci                                                       |

  Scenario: sync with an access token against a registry on another API major refuses before it writes anything
    Given a fake claude-code harness
    And a global skill named "notes" in the harness
    And I am signed in to a registry that speaks only API v2
    And PROTOSTAR_TOKEN is "protostar_pat_incompatible"
    When I run protostar with "sync --yes --json --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And standard output is the JSON error "registry_incompatible"
    And the registry received no write

  Scenario: setup with an access token against a registry on another API major stops before it installs a hook
    Given a fake claude-code harness
    And I am signed in to a registry that speaks only API v2
    When I run protostar with "setup --yes --token protostar_pat_abc --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output, with line breaks joined, contains "speaks registry API v1, but the registry supports v2"
    And the harness settings do not contain "capture"
