Feature: Listing my machines
  As a developer with more than one machine
  I want protostar machines
  So that I can see every machine that backed something up and what the registry holds from each

  Scenario: machines and machine list the same, and need a sign-in
    When I run protostar with "machines --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Not logged in"
    When I run protostar with "machine list --json --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "not_signed_in"

  Scenario: A registry without session backup is refused by name before anything else is asked
    Given I am signed in to a registry whose capabilities are "skills"
    When I run protostar with "machines --registry {registry}"
    Then the exit code is 1
    And the output contains "too old"
    And the registry was asked only for its capabilities

  Scenario: The root help lists machines with the other resources
    When I run protostar with "--help"
    Then the output contains "machines"
