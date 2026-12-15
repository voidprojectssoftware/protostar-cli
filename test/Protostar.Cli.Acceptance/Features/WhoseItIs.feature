Feature: Saying whose it is
  As a developer whose machines all back up to one account
  I want sign-ins and lists to say whose items are and where they came from
  So that a name I do not recognise reads as one of my machines, not a stranger's

  Background:
    Given PROTOSTAR_TOKEN is "protostar_pat_council"
    And I am signed in to a registry whose capabilities are "access-tokens,skills,sessions,memory"
    And the registry answers "GET /v1/access-tokens/current " with:
      """
      {"accessToken":{"id":"6f1c2a8e-0000-4000-8000-000000000001","name":"priya-laptop","readOnly":false,"machineId":"6f1c2a8e-0000-4000-8000-000000000002"},"login":"priya"}
      """
    And the registry answers "GET /v1/machines " with:
      """
      [{"id":"6f1c2a8e-0000-4000-8000-000000000002","name":"priya-laptop","operatingSystem":"linux","registeredAt":"2026-12-01T10:00:00Z","lastSeenAt":"2026-12-14T10:00:00Z"},
       {"id":"6f1c2a8e-0000-4000-8000-000000000003","name":"old-laptop","operatingSystem":"linux","registeredAt":"2026-10-01T10:00:00Z","lastSeenAt":"2026-10-28T10:00:00Z"},
       {"id":"6f1c2a8e-0000-4000-8000-000000000004","name":"sofia-laptop","operatingSystem":"linux","registeredAt":"2026-12-14T09:00:00Z","lastSeenAt":"2026-12-14T09:30:00Z"},
       {"id":"6f1c2a8e-0000-8000-8000-000000000005","name":"Claude Code (localhost)","operatingSystem":"mcp-client","registeredAt":"2026-12-13T09:00:00Z","lastSeenAt":"2026-12-14T08:00:00Z"}]
      """

  Scenario: auth status names the machines that back up to the account, and counts its connected apps
    When I run protostar with "auth status --registry {registry}"
    Then the exit code is 0
    And the output, with line breaks joined, contains "as priya. This machine, sofia-laptop and old-laptop already back up here; 1 connected app (`protostar machines` explains it)."

  Scenario: machines lists an MCP client under connected apps, and --json keeps it with its kind
    When I run protostar with "machines --registry {registry}"
    Then the exit code is 0
    And the output contains "Connected apps"
    And the output contains "Claude Code (localhost)"
    And the output contains "3 machines and 1 connected app on"
    When I run protostar with "machines --json --registry {registry}"
    Then the exit code is 0
    And the output contains '"kind":"mcp-client"'
    And the output contains '"kind":"computer"'

  Scenario: skills list names the machine each skill came from, and leaves ids out unless --ids
    Given a fake claude-code harness
    And the registry answers "GET /v1/skills" with:
      """
      {"skills":[{"id":"0b7e9a52-55d1-4c21-9d6b-2f0f5d1b9e11","name":"sofia-sql-style","description":"CTEs first","version":1,"contentHash":"AA","updatedAt":"2026-12-14T09:30:00Z","firstVersion":1,
        "provenance":{"machineId":"6f1c2a8e-0000-4000-8000-000000000004","machineName":"sofia-laptop","operatingSystem":"linux"}},
       {"id":"0b7e9a52-55d1-4c21-9d6b-2f0f5d1b9e12","name":"money-math","description":"Round each line","version":1,"contentHash":"BB","updatedAt":"2026-10-20T09:30:00Z","firstVersion":1,
        "provenance":{"machineId":"d6921baa-0000-4000-8000-000000000009"}}]}
      """
    When I run protostar with "skills list --harness-home {harnessHome} --personal-only --registry {registry}"
    Then the output contains "From"
    And the output contains "sofia-laptop"
    And the output contains "unregistered machine d6921baa"
    And the output contains "An unregistered machine is one of yours"
    And the output does not contain "0b7e9a52-55d1-4c21-9d6b-2f0f5d1b9e11"
    When I run protostar with "skills list --ids --harness-home {harnessHome} --personal-only --registry {registry}"
    Then the output contains "0b7e9a52-55d1-4c21-9d6b-2f0f5d1b9e11"

  Scenario: memories list dates each file by when it was written, not when a machine pulled it
    Given a fake claude-code harness
    And the registry answers "GET /v1/memory " with:
      """
      [{"projectId":"7a000000-0000-4000-8000-000000000001","projectName":"data-pipeline","projectOrigin":"github.com/acme/data-pipeline","files":1}]
      """
    And the registry answers "GET /v1/memory/7a000000-0000-4000-8000-000000000001 " with:
      """
      {"projectId":"7a000000-0000-4000-8000-000000000001","projectName":"data-pipeline","files":[
        {"id":"7b000000-0000-4000-8000-000000000001","path":"polars_migration_parked.md","updatedAt":"2026-12-14T10:27:00Z",
         "versions":[{"version":1,"machineId":"6f1c2a8e-0000-4000-8000-000000000003","createdAt":"2026-10-28T12:00:00Z"}],
         "copies":[{"machineId":"6f1c2a8e-0000-4000-8000-000000000003","machineName":"old-laptop","folder":"/home/old/.claude/projects/x","version":1},
                   {"machineId":"6f1c2a8e-0000-4000-8000-000000000002","machineName":"priya-laptop","folder":"/home/priya/.claude/projects/x","version":1}]}]}
      """
    When I run protostar with "memories list --harness-home {harnessHome} --registry {registry}"
    Then the output contains "Written"
    And the output contains "2026-10-28"
    And the output does not contain "2026-12-14"
    And the output does not contain "7b000000-0000-4000-8000-000000000001"
