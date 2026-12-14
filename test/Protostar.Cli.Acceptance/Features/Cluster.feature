Feature: Grouping skills, agents and projects into clusters
  As the owner of many skills and agents
  I want protostar clusters
  So that I can group some of them under a name

  Scenario: clusters --help lists its commands
    When I run protostar with "clusters --help"
    Then the exit code is 0
    And the output contains "create"
    And the output contains "remove"

  Scenario: Bare clusters lists them, as bare projects does
    When I run protostar with "clusters --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Not signed in"
    When I run protostar with "clusters --json --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "not_signed_in"

  Scenario: A registry without clusters is refused by name
    Given I am signed in to a registry whose capabilities are "skills,projects"
    When I run protostar with "clusters add laptop notes --registry {registry}"
    Then the exit code is 1
    And the output contains "This registry is too old for clusters"
    And the registry was asked only for its capabilities

  Scenario: A registry without configurations in clusters is refused by name before a configuration is sent
    Given I am signed in to a registry whose capabilities are "skills,projects,clusters,configurations"
    When I run protostar with "clusters add containers configuration:global --registry {registry}"
    Then the exit code is 1
    And the output contains "This registry is too old for configurations in clusters"
    And the registry was asked only for its capabilities

  Scenario: Showing a cluster needs a sign-in
    When I run protostar with "clusters show laptop --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Not signed in"

  Scenario: An item needs a name after its kind
    When I run protostar with "clusters add laptop skill:"
    Then the output contains "An item needs a name"

  Scenario: Adding needs an item
    When I run protostar with "clusters add laptop"
    Then the output contains "ITEM"
