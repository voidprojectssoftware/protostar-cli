Feature: Bringing a machine level with the others in one command
  As a developer who works on more than one machine
  I want protostar sync to push and pull my skills, agents and memory
  So that the harness on this machine has what it has on the others

  Scenario: sync --help lists its options
    When I run protostar with "sync --help"
    Then the exit code is 0
    And the output contains "--registry"
    And the output contains "--harness-home"
    And the output contains "--yes"

  Scenario: sync without a session says to run setup and syncs nothing
    Given a fake claude-code harness
    When I run protostar with "sync --registry https://127.0.0.1:9 --harness-home {harnessHome}"
    Then the exit code is 1
    And the output contains "Not signed in to https://127.0.0.1:9"
    And the output contains "protostar setup"
    And the output does not contain "Skills:"
    And the harness has no settings file

  Scenario: sync with a session but no registry says the registry is down
    Given a fake claude-code harness
    And a stored session for "https://127.0.0.1:8" whose access token is current
    When I run protostar with "sync --registry https://127.0.0.1:8 --harness-home {harnessHome}"
    Then the exit code is 1
    And the output contains "Could not reach the registry at https://127.0.0.1:8"

  Scenario: An invalid registry URL stops sync
    When I run protostar with "sync --registry not-a-url"
    Then the exit code is 1
    And the output contains "Invalid registry URL"

  Scenario: A cluster and --all together are refused
    When I run protostar with "sync laptop --all"
    Then the output contains "not both"
