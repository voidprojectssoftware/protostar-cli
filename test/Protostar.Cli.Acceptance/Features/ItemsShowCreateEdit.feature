Feature: Showing, creating and editing skills and agents
  As a developer working across machines
  I want to read, start and change a skill or agent with one command
  So that I do not have to find its file, push it and pull it elsewhere by hand

  Scenario: agents --help and skills --help list show, create and edit
    When I run protostar with "agents --help"
    Then the exit code is 0
    And the output contains "show"
    And the output contains "create"
    And the output contains "edit"
    When I run protostar with "skills --help"
    Then the output contains "show"
    And the output contains "create"
    And the output contains "edit"

  Scenario: agents show --local prints this machine's file without the registry
    Given a fake claude-code harness
    And an agent named "planner" in the harness
    When I run protostar with "agents show planner --local --personal-only --harness-home {harnessHome}"
    Then the exit code is 0
    And the output contains "description: test agent"
    And the output contains "this machine"

  Scenario: skills show --local --json prints this machine's SKILL.md as JSON
    Given a fake claude-code harness
    And a global skill named "greeter" in the harness
    When I run protostar with "skills show greeter --local --json --personal-only --harness-home {harnessHome}"
    Then the exit code is 0
    And the output contains "SKILL.md"
    And the output contains "description: test skill"

  Scenario: skills show refuses a registry that cannot redact skills, by name
    Given I am signed in to a registry whose capabilities are "skills,stale-skill-push,projects,project-skills"
    When I run protostar with "skills show greeter --personal-only --registry {registry}"
    Then the exit code is 1
    And the output contains "reading skills with secrets redacted"
    And the registry was asked only for its capabilities

  Scenario: agents show refuses a registry that cannot read agents
    Given I am signed in to a registry whose capabilities are "agents,projects"
    When I run protostar with "agents show planner --personal-only --registry {registry}"
    Then the exit code is 1
    And the output contains "too old"
    And the registry was asked only for its capabilities

  Scenario: create refuses a name that cannot be a file name, before anything else
    When I run protostar with "agents create a/b --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "cannot be a name"

  Scenario: create never takes the name of a skill already on this machine
    Given a fake claude-code harness
    And a global skill named "greeter" in the harness
    When I run protostar with "skills create greeter --harness-home {harnessHome} --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "already a skill named 'greeter' here"
