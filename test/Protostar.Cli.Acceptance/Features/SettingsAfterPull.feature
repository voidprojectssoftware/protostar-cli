Feature: Settings in step after a pull, and a settings preview written for people
  # cli#353 (council wave 6, U2 and U3): right after a pull, status said the settings were ahead here and sync backed them up
  # as a new version without saying why; and the preview printed raw JSON values.

  Background:
    Given a fake claude-code harness
    And a registry that takes the access token, where nothing is backed up yet
    And my one other machine "old-laptop" has its settings in the registry
    And PROTOSTAR_TOKEN is "protostar_pat_laptop"

  Scenario: configs pull backs up this machine in the same run, so status reads its settings in step and sync sends nothing
    When I run protostar with "configs pull --machine old-laptop --yes --registry {registry} --harness-home {harnessHome}"
    Then the exit code is 0
    And the output contains "Pulled old-laptop's setup, version 1: 2 added."
    And the output contains "Backed up this machine's Claude Code setup as version 1."
    And the registry was asked for "POST /v1/snapshots " 1 time
    When I run protostar with "status --registry {registry} --harness-home {harnessHome}"
    Then the output matches "Settings +in step"
    And the output does not contain "protostar configs push"
    When I run protostar with "sync --registry {registry} --harness-home {harnessHome}"
    Then the output contains "Settings unchanged since version 1, so nothing was backed up."
    And the registry was asked for "POST /v1/snapshots " 1 time

  Scenario: After configs pull, the Setup row of status says whose settings were applied here, from this machine alone
    # cli#329: the row said only what went up from here, as if nothing had come down.
    When I run protostar with "configs pull --machine old-laptop --yes --registry {registry} --harness-home {harnessHome}"
    Then the exit code is 0
    When I run protostar with "status --offline --registry {registry} --harness-home {harnessHome}"
    Then the output matches "Setup +old-laptop's settings applied here just now"
    When I run protostar with "status --offline --json --registry {registry} --harness-home {harnessHome}"
    Then the output matches "appliedFrom\W{1,4}old-laptop\W"
    And the output matches "appliedFromKind\W{1,4}machine\W"
    And the output matches "appliedAt\W{1,4}20\d\d-"

  Scenario: The settings preview says each entry in words, and --verbose shows the values in full
    When I run protostar with "configs pull --machine old-laptop --registry {registry} --harness-home {harnessHome}"
    Then the output matches "\n +model +sonnet\r?\n"
    And the output matches "\n +permissions +1 allow\r?\n"
    And the output matches "\n +EDITOR_THEME +env\r?\n"
    And the output does not contain "settings/permissions"
    And the output does not contain "Bash(git status)"
    When I run protostar with "configs pull --machine old-laptop --verbose --registry {registry} --harness-home {harnessHome}"
    Then the output contains "settings/permissions"
    And the output contains "Bash(git status)"
    And the output contains "settings/env/EDITOR_THEME"
