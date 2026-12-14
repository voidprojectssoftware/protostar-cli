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
    And the output contains "create"
    And the output contains "edit"
    And the output contains "rename"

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

  Scenario: configs diff takes one side or two, each a configuration or a machine
    When I run protostar with "configs diff"
    Then the exit code is not 0
    And the output contains "Name one side"
    When I run protostar with "configs diff global --machine b --machine c"
    Then the exit code is not 0
    And the output contains "Name one side"

  Scenario: Listing needs a sign-in
    When I run protostar with "configs list --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Not signed in"

  Scenario Outline: show, pull and delete with nothing named say what to name
    When I run protostar with "configs <verb>"
    Then the exit code is 2
    And standard output is empty
    And the output, with line breaks joined, contains "Name a configuration, or a machine with --machine NAME (or its snapshot with --id ID). `protostar configs list` shows them."
    And the output does not contain "not both"
    When I run protostar with "configs <verb> --json"
    Then the exit code is 2
    And standard output is the JSON error "invalid_usage"
    And standard error is a JSON error with code "invalid_usage"

    Examples:
      | verb   |
      | show   |
      | pull   |
      | delete |

  Scenario Outline: show, pull and delete name a configuration or a machine, not both
    When I run protostar with "configs <verb> global --machine laptop"
    Then the exit code is 2
    And standard output is empty
    And the output, with line breaks joined, contains "Name a configuration, or a machine with --machine NAME (or its snapshot with --id ID), not both."

    Examples:
      | verb   |
      | show   |
      | pull   |
      | delete |

  Scenario: create says where the configuration starts
    When I run protostar with "configs create global"
    Then the exit code is not 0
    And the output contains "--from-machine MACHINE, or --from FILE"
    When I run protostar with "configs create global --from-machine laptop --from=-"
    Then the exit code is not 0
    And the output contains "--from-machine MACHINE, or --from FILE"

  Scenario: A registry without named configurations is refused by name before anything is sent
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "config-snapshots,config-diff"
    When I run protostar with "configs create global --from-machine laptop --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for named configurations"
    And the registry was asked only for its capabilities
    When I run protostar with "configs pull global --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for named configurations"
    And the registry was asked only for its capabilities
    When I run protostar with "configs diff global --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for named configurations"
    And the registry was asked only for its capabilities

  Scenario: A written document with a value where values are never sent is refused before anything is sent
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "config-snapshots,config-diff,configurations"
    When I run protostar with "configs create global --from=- --registry {registry}" and '{"format":1,"harness":"claude-code","entries":[{"key":"settings/env/API_KEY","kind":"env","value":"planted-secret-value"}]}' on standard input
    Then the exit code is 1
    And the output contains "settings/env/API_KEY"
    And the output contains "never sent"
    And the output does not contain "planted-secret-value"
    And the registry was asked only for its capabilities
    When I run protostar with "configs create global --from=- --registry {registry}" and '{"format":1,"harness":"claude-code","entries":[{"key":"mcp/github","kind":"mcp-server","value":{"command":"gh","env":{"GITHUB_TOKEN":"planted-token-value"}}}]}' on standard input
    Then the exit code is 1
    And the output contains "env/GITHUB_TOKEN"
    And the output does not contain "planted-token-value"
    And the registry was asked only for its capabilities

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
