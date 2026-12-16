Feature: A bare command group does the obvious read-only thing
  As someone finding my way around protostar
  I want `protostar agents` to list my agents, as `protostar skills` lists skills
  So that typing a group's name alone is never an error

  Scenario: Bare agents lists them, with any options it is given, and exits 0
    Given a fake claude-code harness
    And an agent named "reviewer" in the harness
    When I run protostar with "agents --local --harness-home {harnessHome} --personal-only"
    Then the exit code is 0
    And the output contains "reviewer"
    When I run protostar with "agent --local --harness-home {harnessHome} --personal-only"
    Then the exit code is 0
    And the output contains "reviewer"

  Scenario: Bare memories lists them and exits 0
    Given a fake claude-code harness
    When I run protostar with "memories --local --harness-home {harnessHome}"
    Then the exit code is 0

  Scenario: Bare configs lists every machine's settings and exits 0
    Given I am signed in to a registry whose capabilities are "config-snapshots"
    And the registry answers "GET /v1/snapshots " with '{"snapshots":[]}'
    And the registry answers "GET /v1/configurations" with '{"configurations":[],"removed":[]}'
    When I run protostar with "configs --registry {registry}"
    Then the exit code is 0
    And the registry was asked for "GET /v1/snapshots "

  Scenario: Bare sessions and auth token list, and need a sign-in like their list commands
    When I run protostar with "sessions --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Not signed in"
    When I run protostar with "auth token --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Not signed in"

  Scenario: Bare auth has nothing obvious to list, so it shows its help and exits 0
    When I run protostar with "auth"
    Then the exit code is 0
    And the output contains "login"
    And the output contains "logout"

  Scenario: A group's help is still its help
    When I run protostar with "agents --help"
    Then the exit code is 0
    And the output contains "USAGE:"
