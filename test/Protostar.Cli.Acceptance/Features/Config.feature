Feature: Backing up this machine's Claude Code setup
  As a developer with more than one machine
  I want protostar config
  So that my setup is in my registry, with its secret values left on this machine

  Scenario: config --help lists its commands
    When I run protostar with "config --help"
    Then the exit code is 0
    And the output contains "push"
    And the output contains "list"
    And the output contains "show"
    And the output contains "pull"
    And the output contains "delete"

  Scenario: A registry without snapshots is refused by name before anything is sent
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "skills,sessions"
    When I run protostar with "config push --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for backing up harness setups"
    And the registry was asked only for its capabilities

  Scenario: A registry without config diff is refused by name before anything is sent
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "config-snapshots"
    When I run protostar with "config diff --machine laptop --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for comparing harness setups"
    And the registry was asked only for its capabilities

  Scenario: config diff takes one machine or two
    When I run protostar with "config diff"
    Then the exit code is not 0
    And the output contains "Name one machine with --machine"
    When I run protostar with "config diff --machine a --machine b --machine c"
    Then the exit code is not 0
    And the output contains "Name one machine with --machine"

  Scenario: Listing needs a sign-in
    When I run protostar with "config list --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Not logged in"

  Scenario: show and delete name the machine
    When I run protostar with "config show"
    Then the output contains "--machine"

  Scenario: pull names the machine
    When I run protostar with "config pull"
    Then the exit code is not 0
    And the output contains "Name the machine with --machine"

  Scenario: A registry without config diff is refused by name before a pull asks anything else
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "config-snapshots"
    When I run protostar with "config pull --machine laptop --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for comparing harness setups"
    And the registry was asked only for its capabilities
