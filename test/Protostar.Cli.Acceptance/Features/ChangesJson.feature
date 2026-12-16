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

  # Projects, machines and clusters.

  Scenario: machines rename --json renames another machine and names what it was
    Given I am signed in to a registry whose capabilities are "sessions"
    And the registry answers "GET /v1/machines " with:
      """
      [{"id":"6f1c2a8e-0000-4000-8000-000000000003","name":"old-laptop","operatingSystem":"linux","registeredAt":"2026-10-01T10:00:00Z","lastSeenAt":"2026-10-28T10:00:00Z"}]
      """
    And the registry answers "PUT /v1/machines/" with "{}"
    When I run protostar with "machines rename spare-laptop --machine old-laptop --registry {registry} --json"
    Then the exit code is 0
    And standard output is the JSON object {"outcome":"renamed","id":"6f1c2a8e-0000-4000-8000-000000000003","name":"spare-laptop","previousName":"old-laptop","thisMachine":false}
    And standard error is empty

  Scenario: machines rename --json with a machine no one has is not_found, with every machine as a candidate
    Given I am signed in to a registry whose capabilities are "sessions"
    And the registry answers "GET /v1/machines " with:
      """
      [{"id":"6f1c2a8e-0000-4000-8000-000000000003","name":"old-laptop","operatingSystem":"linux","registeredAt":"2026-10-01T10:00:00Z","lastSeenAt":"2026-10-28T10:00:00Z"}]
      """
    When I run protostar with "machines rename spare-laptop --machine nope --registry {registry} --json"
    Then the exit code is 1
    And standard output is the JSON error "not_found"
    And standard output is a JSON object whose "error.candidates.0.name" is "old-laptop"
    And standard error is empty
    And the registry was not asked for "PUT /v1/machines/"

  Scenario: clusters create --json prints the cluster
    Given I am signed in to a registry whose capabilities are "clusters"
    And the registry answers "POST /v1/clusters " with:
      """
      {"id":"06870cfb-71aa-4bd4-84d5-490313f5b198","name":"team","createdAt":"2026-12-14T19:21:59+00:00","skills":[],"agents":[],"projects":[],"configurations":[]}
      """
    When I run protostar with "clusters create team --registry {registry} --json"
    Then the exit code is 0
    And standard output is a JSON object whose "name" is "team"
    And standard output is a JSON object whose "id" is "06870cfb-71aa-4bd4-84d5-490313f5b198"
    And standard error is empty

  Scenario: clusters rename --json of a cluster you do not have is not_found
    Given I am signed in to a registry whose capabilities are "clusters"
    And the registry answers "POST /v1/clusters/old/rename" with status 404 and '{"type":"https://protostar.dev/problems/unknown-cluster","title":"You have no cluster named old."}'
    When I run protostar with "clusters rename old new --registry {registry} --json"
    Then the exit code is 1
    And standard output is the JSON error "not_found"
    And standard error is empty

  Scenario Outline: projects <command> --json when not signed in is the error object
    When I run protostar with "projects <command> --registry https://unused.invalid --json"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in"
    And standard error is empty

    Examples:
      | command   |
      | link demo |
      | unlink    |

  # Configurations.

  Scenario Outline: configs <command> --json without what it needs is refused before anything runs
    When I run protostar with "configs <command> --json"
    Then the exit code is 2
    And standard output is the JSON error "invalid_usage"
    And standard error is empty

    Examples:
      | command     |
      | pull global |
      | edit global |

  Scenario Outline: configs <command> --json when not signed in is the error object
    When I run protostar with "configs <command> --registry https://unused.invalid --json"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in"
    And standard error is empty

    Examples:
      | command                            |
      | rename global team                 |
      | create team --from-machine laptop  |

  # Memory.

  Scenario Outline: memories <command> --json without --from is refused before anything runs
    When I run protostar with "memories <command> notes.md --json"
    Then the exit code is 2
    And standard output is the JSON error "invalid_usage"
    And standard error is empty

    Examples:
      | command |
      | create  |
      | edit    |

  Scenario: memories move --json when not signed in is the error object
    When I run protostar with "memories move 3b0ea196-0c4e-4f7b-9a51-2d1c8e7f6a10 --to protostar --registry https://unused.invalid --json"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in"
    And standard error is empty

  # Skills and agents.

  Scenario Outline: <command> --json without --from is refused before anything runs
    When I run protostar with "<command> money-math --json"
    Then the exit code is 2
    And standard output is the JSON error "invalid_usage"
    And standard error is empty

    Examples:
      | command       |
      | skills create |
      | skills edit   |
      | agents create |
      | agents edit   |

  Scenario Outline: <command> --json when not signed in is the error object
    When I run protostar with "<command> --personal-only --registry https://unused.invalid --json"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in"
    And standard error is empty

    Examples:
      | command                                        |
      | skills rename money-math cash-math             |
      | agents rename linter checker                   |
      | skills delete money-math --yes --harness-home h |
      | agents delete linter --yes --harness-home h    |
