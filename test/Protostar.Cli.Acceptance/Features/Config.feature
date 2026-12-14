Feature: Backing up this machine's Claude Code setup
  As a developer with more than one machine
  I want protostar configs
  So that my setup is in my registry, with its secret values left on this machine

  Scenario: configs --help lists its commands
    When I run protostar with "configs --help"
    Then the exit code is 0
    And the output contains "push"
    And the output contains "list"
    And the output contains "show"
    And the output contains "pull"
    And the output contains "delete"
    And the output contains "secrets"

  Scenario: A registry without snapshots is refused by name before anything is sent
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "skills,sessions"
    When I run protostar with "configs push --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for backing up harness setups"
    And the registry was asked only for its capabilities

  Scenario: A registry without configs diff is refused by name before anything is sent
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "config-snapshots"
    When I run protostar with "configs diff --machine laptop --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for comparing harness setups"
    And the registry was asked only for its capabilities

  Scenario: configs diff takes one machine or two
    When I run protostar with "configs diff"
    Then the exit code is not 0
    And the output contains "Name one machine with --machine"
    When I run protostar with "configs diff --machine a --machine b --machine c"
    Then the exit code is not 0
    And the output contains "Name one machine with --machine"

  Scenario: Listing needs a sign-in
    When I run protostar with "configs list --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Not logged in"

  Scenario: show and delete name the machine
    When I run protostar with "configs show"
    Then the output contains "--machine"

  Scenario: pull names the machine
    When I run protostar with "configs pull"
    Then the exit code is not 0
    And the output contains "Name the machine with --machine"

  Scenario: A registry without configs diff is refused by name before a pull asks anything else
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "config-snapshots"
    When I run protostar with "configs pull --machine laptop --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for comparing harness setups"
    And the registry was asked only for its capabilities

  Scenario: configs secrets without a terminal lists what is missing by name and exits 1
    Given a fake claude-code harness with settings:
      """
      {"model":"opus","env":{"EDITOR":"planted-editor-value"}}
      """
    And a pull from "laptop" into the harness held back:
      """
      [{"key":"settings/env/EDITOR","place":"settingsEnv","name":"EDITOR"},
       {"key":"settings/env/API_KEY","place":"settingsEnv","name":"API_KEY"},
       {"key":"file/hooks/deploy.sh","place":"entry","secretType":"github-token"}]
      """
    When I run protostar with "configs secrets --harness-home {harnessHome}" and "typed-on-stdin" on standard input
    Then the exit code is 1
    And the output contains "settings/env/API_KEY"
    And the output does not contain "settings/env/EDITOR"
    And the output, with line breaks joined, contains "there is no terminal here"
    And the output contains "file/hooks/deploy.sh"
    And the output, with line breaks joined, contains "environment variable"
    And the output does not contain "planted-editor-value"
    And the harness settings contain "planted-editor-value"
    And the harness settings do not contain "typed-on-stdin"

  Scenario: configs secrets --json lists missing keys and never a value
    Given a fake claude-code harness with settings:
      """
      {"env":{"EDITOR":"planted-editor-value"}}
      """
    And a pull from "laptop" into the harness held back:
      """
      [{"key":"settings/env/EDITOR","place":"settingsEnv","name":"EDITOR"},
       {"key":"settings/env/API_KEY","place":"settingsEnv","name":"API_KEY"}]
      """
    When I run protostar with "configs secrets --json --harness-home {harnessHome}"
    Then the exit code is 0
    And the output contains '{"missing":[{"key":"settings/env/API_KEY","place":"settingsEnv","name":"API_KEY","entry":"settings/env/API_KEY","source":"laptop"}],"cannotFill":[]}'
    And the output does not contain "planted-editor-value"

  Scenario: configs secrets with nothing pulled has nothing to ask
    Given a fake claude-code harness
    When I run protostar with "configs secrets --harness-home {harnessHome}"
    Then the exit code is 0
    And the output contains "no setup has been pulled onto this machine"
