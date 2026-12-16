Feature: --json on the commands that change something
  As a coding agent or a script
  I want every command that changes something to print one JSON value with --json
  So that I can act on what it did without parsing text meant for people (cli#343)

  # Auth, install, uninstall and install-hooks.

  Scenario: install-hooks --json says what changed in each harness, and asks nothing
    Given a fake claude-code harness
    When I run protostar with "install-hooks --harness-home {harnessHome} --json"
    Then the exit code is 0
    And standard output is a JSON object whose "harnesses.0.harness" is "claude-code"
    And standard output is a JSON object whose "harnesses.0.change" is "added"
    And standard error is empty
    And the harness settings contain "capture --hook"

  Scenario: install-hooks --json with a harness no one knows is the error object
    When I run protostar with "install-hooks --harness nope --json"
    Then the exit code is 1
    And standard output is the JSON error "unknown_harness"
    And standard error is empty

  Scenario: install --json and uninstall --json say what they did
    Given a clean install sandbox
    And a fake claude-code harness
    When I run protostar with "install --dir {installDir} --no-modify-path --harness-home {harnessHome} --json"
    Then the exit code is 0
    And standard output is a JSON object whose "outcome" is "installed"
    And standard output is a JSON object whose "hooks.harnesses.0.change" is "added"
    And standard error is empty
    And a protostar binary exists in the install dir
    When I run protostar with "uninstall --dir {installDir} --no-modify-path --harness-home {harnessHome} --json"
    Then the exit code is 0
    And standard output is a JSON object whose "outcome" is "removed"
    And standard output is a JSON object whose "hooks.harnesses.0.change" is "removed"
    And standard error is empty
    And no protostar binary exists in the install dir

  Scenario: uninstall --json with nothing installed says so
    Given a clean install sandbox
    When I run protostar with "uninstall --dir {installDir} --no-modify-path --no-hooks --json"
    Then the exit code is 0
    And standard output is a JSON object whose "outcome" is "notInstalled"
    And standard error is empty

  Scenario: auth login --json needs an access token, since the browser sign-in needs a person
    When I run protostar with "auth login --registry https://unused.invalid --json"
    Then the exit code is 2
    And standard output is the JSON error "invalid_usage"
    And standard error is empty

  Scenario: auth login --json with a value that is no access token is invalid_token, never printed
    When I run protostar with "auth login --registry https://unused.invalid --token hunter2 --json"
    Then the exit code is 1
    And standard output is the JSON error "invalid_token"
    And standard error is empty
    And the output does not contain "hunter2"
    And no stored session holds "hunter2"

  Scenario: auth login --json while PROTOSTAR_TOKEN is set is access_token_in_use
    Given PROTOSTAR_TOKEN is "protostar_pat_hunter2"
    When I run protostar with "auth login --registry https://unused.invalid --token protostar_pat_other --json"
    Then the exit code is 1
    And standard output is the JSON error "access_token_in_use"
    And the output does not contain "hunter2"

  Scenario: auth logout --json with nothing stored says not signed in, and exits 0
    Given a config folder of this scenario's own
    When I run protostar with "auth logout --registry https://unused.invalid --json"
    Then the exit code is 0
    And standard output is the JSON object {"registry":"https://unused.invalid","outcome":"notSignedIn"}
    And standard error is empty

  Scenario: auth logout --json signs out a stored session
    Given a config folder of this scenario's own
    And a stored session for "https://127.0.0.1:3" whose access token is current
    When I run protostar with "auth logout --registry https://127.0.0.1:3 --json"
    Then the exit code is 0
    And standard output is the JSON object {"registry":"https://127.0.0.1:3","outcome":"signedOut"}
    And standard error is empty

  Scenario Outline: auth token <command> --json with an access token in use is the error object, and standard error is empty
    Given PROTOSTAR_TOKEN is "protostar_pat_hunter2"
    When I run protostar with "auth token <command> --registry https://unused.invalid --json"
    Then the exit code is 1
    And standard output is the JSON error "access_token_in_use"
    And standard error is empty

    Examples:
      | command          |
      | create --name ci |
      | revoke ci        |
