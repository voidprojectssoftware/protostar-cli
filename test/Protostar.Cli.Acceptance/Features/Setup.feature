Feature: Setting up a machine in one command
  As a developer on a new machine
  I want protostar setup to sign me in, install hooks, back up and pull my skills, and back up my sessions
  So that the machine is ready to work in minutes

  Scenario: setup --help lists its options
    When I run protostar with "setup --help"
    Then the exit code is 0
    And the output contains "--yes"
    And the output contains "--no-browser"
    And the output contains "--provider"
    And the output contains "--token-stdin"
    And the output contains "--projects"
    And the output, with line breaks joined, contains "shell history"

  Scenario: An unreachable registry fails sign-in but hooks are still installed
    Given a fake claude-code harness
    When I run protostar with "setup --registry https://127.0.0.1:1 --harness-home {harnessHome}"
    Then the exit code is 1
    And the output contains "Sign-in: failed"
    And the output contains "Hooks: done"
    And the output contains "Skills: skipped. Needs the registry, which could not be reached."
    And the output contains "Configuration: skipped. Needs the registry, which could not be reached."
    And the output contains "MCP server: skipped. The `claude` command was not found"
    And the output contains "claude mcp add --scope user protostar --"
    And the harness settings contain "capture --hook"

  Scenario Outline: An unreachable registry fails sign-in step by step when already signed in (<token> token)
    Given a fake claude-code harness
    And a stored session for "https://127.0.0.1:2" whose access token is <token>
    When I run protostar with "setup --registry https://127.0.0.1:2 --harness-home {harnessHome}"
    Then the exit code is 1
    And the output contains "Sign-in: failed. Could not reach the registry at https://127.0.0.1:2"
    And the output contains "Hooks: done"
    And the output contains "Skills: skipped. Needs the registry, which could not be reached."
    And the output does not contain "discovery document"
    And the harness settings contain "capture --hook"

    Examples:
      | token   |
      | current |
      | expired |

  # cli#307. One record per step, in the shape sync --json uses; what each step does against a registry that answers is in
  # SetupServiceTests (Setup_json_has_one_record_per_step_with_its_outcome_and_message).
  Scenario: setup --json prints one object with a record per step, and nothing else on standard output
    Given a fake claude-code harness
    When I run protostar with "setup --registry https://127.0.0.1:1 --harness-home {harnessHome} --json"
    Then the exit code is 1
    And standard output is a JSON object whose steps are "signIn, hooks, skills, agents, memory, configuration, mcp, sessions"
    And standard output is a JSON object whose every step has "outcome" and "message"
    And standard output is a JSON object whose "ok" is "false"
    And standard error is a JSON error with code "incomplete"
    And standard output holds no escape codes
    And the harness settings contain "capture --hook"

  Scenario: An invalid registry URL stops before any step
    When I run protostar with "setup --registry not-a-url"
    Then the exit code is 1
    And the output contains "Invalid registry URL"

  # cli#256. An access token, checkouts already cloned, and the configuration step. What each does against a registry that
  # answers is in the unit tests (SetupServiceTests, CheckoutFinderTests) and the pull request's run against a real one.

  Scenario: setup with an access token from standard input signs in without a browser, and a registry that does not answer saves nothing
    Given a fake claude-code harness
    When I run protostar with "setup --registry https://127.0.0.1:4 --harness-home {harnessHome} --token-stdin" and "protostar_pat_hunter4" on standard input
    Then the exit code is 1
    And the output contains "Sign-in: failed. Could not reach the registry"
    And the output contains "Hooks: done"
    And the output does not contain "hunter4"
    And no stored session holds "hunter4"

  Scenario: setup with a value that is no access token saves nothing and never prints it
    Given a fake claude-code harness
    When I run protostar with "setup --registry https://unused.invalid --harness-home {harnessHome} --token hunter5"
    Then the exit code is 1
    And the output, with line breaks joined, contains "not a protostar access token"
    And the output does not contain "hunter5"
    And no stored session holds "hunter5"

  Scenario: setup with --token while PROTOSTAR_TOKEN is set says which token is used and stores nothing
    Given a fake claude-code harness
    And PROTOSTAR_TOKEN is "protostar_pat_fromenv"
    When I run protostar with "setup --registry https://127.0.0.1:5 --harness-home {harnessHome} --token protostar_pat_hunter6"
    Then the exit code is 1
    And the output contains "PROTOSTAR_TOKEN is set"
    And the output does not contain "hunter6"
    And no stored session holds "hunter6"

  Scenario Outline: setup refuses <arguments>
    When I run protostar with "setup --registry https://unused.invalid <arguments>"
    Then the exit code is 2
    And the output contains "<message>"
    And the output does not contain "hunter2"

    Examples:
      | arguments                                       | message                                   |
      | --token protostar_pat_hunter2 --token-stdin     | with --token or --token-stdin             |
      | --token protostar_pat_hunter2 --no-browser      | are for the browser sign-in               |
      | --projects /no/such/folder/for/protostar        | --projects names a folder that does not exist |
