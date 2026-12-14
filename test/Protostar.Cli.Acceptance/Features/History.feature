Feature: Listing and comparing the versions of a skill or an agent
  As a developer who curates skills and agents
  I want protostar skills history, skills diff and their agent twins
  So that I can see what changed and when without guessing version numbers

  Scenario: skills --help lists history and diff
    When I run protostar with "skills --help"
    Then the exit code is 0
    And the output contains "history"
    And the output contains "diff"

  Scenario: agents --help lists history and diff
    When I run protostar with "agents --help"
    Then the exit code is 0
    And the output contains "history"
    And the output contains "diff"

  Scenario: A registry without version lists says so before looking anything up
    Given I am signed in to a registry whose capabilities are "skills,projects,skill-redacted-read"
    When I run protostar with "skills history notes --global-only --registry {registry}"
    Then the exit code is 1
    And the output contains "does not keep version lists yet"
    And the registry was asked only for its capabilities

  Scenario: An agent's history on a registry without version lists says so too
    Given I am signed in to a registry whose capabilities are "agents,projects"
    When I run protostar with "agents history reviewer --personal-only --registry {registry}"
    Then the exit code is 1
    And the output contains "does not keep version lists yet"

  Scenario: The older version of a diff must come first
    When I run protostar with "skills diff notes 3 2"
    Then the exit code is not 0
    And the output contains "V1 must be older than V2"
