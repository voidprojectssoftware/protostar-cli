Feature: A registry older than 0.14.0 is refused, with how to update it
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
