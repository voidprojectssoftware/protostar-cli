Feature: Installing custom agents from the registry
  As a developer working across machines
  I want protostar agents list and agents pull to bring my custom agents to this machine
  So that the agents I rely on are there wherever I work

  Scenario: agents --help lists the list and pull subcommands
    When I run protostar with "agents --help"
    Then the exit code is 0
    And the output contains "list"
    And the output contains "pull"

  Scenario: Listing the registry's agents needs a sign-in
    Given a fake claude-code harness
    When I run protostar with "agents list --harness-home {harnessHome} --personal-only --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Not signed in"

  Scenario: --version needs exactly one agent name
    When I run protostar with "agents pull --version 2 --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "--version picks a version of one agent"
