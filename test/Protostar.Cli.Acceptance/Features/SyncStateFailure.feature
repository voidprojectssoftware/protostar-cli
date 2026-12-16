Feature: A sync-state request the registry fails stops the run before anything changes
  As a developer whose registry could not say how my copies stand
  I want push and pull to stop and say so
  So that nothing is overwritten, uploaded or recorded on a guess

  # cli#372: the registry alone decides how each copy stands (registry ADR 0007). The CLI keeps no rules of its own to fall
  # back on, so a failed POST /v1/sync-state fails the run like any other failed read: a clear message, nothing written, and a
  # non-zero exit for a command. A hook stays quiet, as it does for any other failed read.

  Background:
    Given a fake claude-code harness
    And I am signed in to a registry that reports version "0.14.0" and lists every 0.14.0 capability
    And the registry answers "POST /v1/sync-state " with status 500 and '{"title":"The registry is having a moment."}'
    And the registry answers "GET /v1/skills?includeProjects=true" with '{"skills":[{"name":"notes","description":"d","version":2,"contentHash":"AB","updatedAt":"2026-12-14T09:30:00Z","firstVersion":1}],"removed":[]}'
    And the registry answers "GET /v1/agents?includeProjects=true" with '{"agents":[],"removed":[]}'

  Scenario: skills push says the registry could not be asked, exits 1 and uploads nothing
    Given a global skill named "notes" in the harness
    When I run protostar with "skills push --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output, with line breaks joined, contains "Nothing was changed here or uploaded"
    And the registry was asked for "POST /v1/sync-state "
    And the registry was not asked for "POST /v1/skills "

  Scenario: skills push --json names the failure as an error
    Given a global skill named "notes" in the harness
    When I run protostar with "skills push --json --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And standard output is the JSON error "registry_unreachable"
    And the registry was not asked for "POST /v1/skills "

  Scenario: skills pull says the registry could not be asked, exits 1 and writes nothing
    Given a global skill named "notes" in the harness
    When I run protostar with "skills pull --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output, with line breaks joined, contains "Nothing was changed here or uploaded"
    And the registry was not asked for "GET /v1/skills/notes/files"
    And the global skill "notes" in the harness is as it was written

  Scenario: agents push says the registry could not be asked, exits 1 and uploads nothing
    Given an agent named "reviewer" in the harness
    When I run protostar with "agents push --personal-only --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output, with line breaks joined, contains "Nothing was changed here or uploaded"
    And the registry was not asked for "POST /v1/agents "

  Scenario: The hook's agent push stays quiet, exits 0 and uploads nothing
    Given an agent named "reviewer" in the harness
    When I run protostar with "agents push --from-hook --personal-only --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And standard output is empty
    And the registry was asked for "POST /v1/sync-state "
    And the registry was not asked for "POST /v1/agents "
