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

  Scenario: The older version of a diff must come first
    When I run protostar with "skills diff notes 3 2"
    Then the exit code is not 0
    And the output contains "V1 must be older than V2"

  Scenario: history and diff take --id instead of a name, as the other change commands do
    When I run protostar with "skills history notes --id 6f1c2a8e-0b7d-4c1e-9f3a-2d4b5c6e7f80"
    Then the exit code is not 0
    And the output contains "--id names the skill on its own"
    When I run protostar with "agents diff --id not-an-id"
    Then the exit code is not 0
    And the output contains "--id needs an agent's full id"
    When I run protostar with "skills diff --id 6f1c2a8e-0b7d-4c1e-9f3a-2d4b5c6e7f80 3 2"
    Then the exit code is not 0
    And the output contains "V1 must be older than V2"
    When I run protostar with "agents diff --id 6f1c2a8e-0b7d-4c1e-9f3a-2d4b5c6e7f80 1 2 3"
    Then the exit code is not 0
    And the output contains "With --id, give only the versions"
    When I run protostar with "skills history"
    Then the exit code is not 0
    And the output contains "Give the skill's name, or its --id"

  Scenario: history by --id asks the registry as history by name does
    Given I am signed in to a registry whose capabilities are "agents,projects"
    When I run protostar with "agents history --id 6f1c2a8e-0b7d-4c1e-9f3a-2d4b5c6e7f80 --registry {registry}"
    Then the exit code is 1
    And the registry was asked for "GET /v1/agents"

  Scenario: diff --local compares this machine's copy with the current version, so it takes no versions
    When I run protostar with "skills diff notes 1 --local"
    Then the exit code is not 0
    And the output contains "--local compares this machine's copy with the current version"
    When I run protostar with "agents diff --help"
    Then the output contains "--local"
