Feature: Authenticate to the registry
  As an operator
  I want protostar auth commands
  So that I can sign in to the registry as an identified user

  Scenario: auth --help lists the subcommands
    When I run protostar with "auth --help"
    Then the exit code is 0
    And the output contains "login"
    And the output contains "logout"
    And the output contains "status"

  Scenario: status reports not signed in when there is no stored session, and exits 1
    When I run protostar with "auth status --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Not signed in"

  Scenario: status names where the registry came from
    When I run protostar with "auth status --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "Registry from --registry"

  Scenario Outline: status with a stored session while the registry is down says it could not verify (<token> token)
    Given a stored session for "https://127.0.0.1:3" whose access token is <token>
    When I run protostar with "auth status --registry https://127.0.0.1:3"
    Then the exit code is 1
    And the output contains "Signed in to https://127.0.0.1:3 as octocat"
    And the output contains "could not verify with the registry"
    And the output does not contain "discovery document"

    Examples:
      | token   |
      | current |
      | expired |

  Scenario: status --json says not signed in on standard output, and exits 1
    When I run protostar with "auth status --json --registry https://unused.invalid"
    Then the exit code is 1
    And standard output is the JSON object {"ok":false,"registry":"https://unused.invalid","registrySource":"flag","signIn":{"state":"signedOut"}}

  Scenario: status --json with a stored session while the registry is down says unreachable, and exits 1
    Given a stored session for "https://127.0.0.1:3" whose access token is current
    When I run protostar with "auth status --json --registry https://127.0.0.1:3"
    Then the exit code is 1
    And standard output is the JSON object {"ok":false,"registry":"https://127.0.0.1:3","registrySource":"flag","signIn":{"state":"unreachable","login":"octocat"}}

  Scenario: status --json with a value that is no access token says it was rejected, and exits 1
    Given PROTOSTAR_TOKEN is "hunter2"
    When I run protostar with "auth status --json --registry https://unused.invalid"
    Then the exit code is 1
    And standard output is a JSON object whose "signIn.state" is "rejected"
    And standard output is a JSON object whose "signIn.accessToken.source" is "environment"
    And the output does not contain "hunter2"

  Scenario: a value that is no access token is invalid_token in a --json error, not session_expired
    Given PROTOSTAR_TOKEN is "hunter2"
    When I run protostar with "search notes --json --registry https://unused.invalid"
    Then the exit code is 1
    And standard output is the JSON error "invalid_token"
    And standard error is empty

  # Access tokens, for a machine without a browser (protostar-cli#158). What one does against a real registry is in the
  # registry's AccessTokens.feature and the unit tests; these need none.

  Scenario Outline: a value that is no access token is refused without being printed, even by <command>
    Given PROTOSTAR_TOKEN is "<value>"
    When I run protostar with "<command> --registry https://unused.invalid"
    Then the output contains "PROTOSTAR_TOKEN does not hold a protostar access token"
    And the output does not contain "hunter2"

    Examples:
      | command       | value                  |
      | auth status   | hunter2                |
      | sync          | protostar_pat_hunter2! |
      | status        | Bearer hunter2         |
      | sessions list | hunter2                |

  Scenario: a registry from before access tokens is named as too old
    Given PROTOSTAR_TOKEN is "protostar_pat_hunter2"
    And I am signed in to a registry whose capabilities are "skills,sessions"
    When I run protostar with "sync --registry {registry}"
    Then the exit code is 1
    And the output, with line breaks joined, contains "This registry is too old for access tokens."
    And the output does not contain "hunter2"

  Scenario: the token is not sent over plain HTTP to another machine
    Given PROTOSTAR_TOKEN is "protostar_pat_hunter2"
    When I run protostar with "auth status --registry http://registry.invalid"
    Then the output contains "because plain HTTP"
    And the output does not contain "hunter2"

  Scenario: login says the token is used instead of a sign-in
    Given PROTOSTAR_TOKEN is "protostar_pat_hunter2"
    When I run protostar with "auth login --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "PROTOSTAR_TOKEN is set"
    And the output does not contain "hunter2"

  Scenario: an access token cannot make another
    Given PROTOSTAR_TOKEN is "protostar_pat_hunter2"
    When I run protostar with "auth token create --name ci --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "An access token cannot manage access tokens"

  Scenario Outline: token create refuses <arguments>
    When I run protostar with "auth token create <arguments>"
    Then the exit code is not 0
    And the output contains "<message>"

    Examples:
      | arguments                  | message                              |
      | --read-only                | --name is required                   |
      | --name ci --expires never  | at most 365d.                         |
      | --name ci --expires 366d   | at most 365d                         |
      | --name ci --expires 0d     | such as 30d, 12h or 45m              |

  # Signing a machine in with an access token (protostar-cli#197). The happy path needs a registry that answers for the token;
  # it is in the unit tests (StoredAccessTokenTests) and the pull request's run against a real one.

  Scenario: login with a value that is no access token saves nothing and never prints it
    When I run protostar with "auth login --registry https://unused.invalid --token hunter2"
    Then the exit code is 1
    And the output contains "Not signed in"
    And the output, with line breaks joined, contains "nothing was saved"
    And the output, with line breaks joined, contains "not a protostar access token"
    And the output does not contain "hunter2"
    And no stored session holds "hunter2"

  Scenario: login with a token reads it from standard input, and a registry that does not answer saves nothing
    When I run protostar with "auth login --registry https://127.0.0.1:3 --token-stdin" and "protostar_pat_hunter2" on standard input
    Then the exit code is 1
    And the output, with line breaks joined, contains "Could not reach the registry"
    And the output, with line breaks joined, contains "nothing was saved"
    And the output does not contain "hunter2"
    And no stored session holds "hunter2"

  Scenario: login with a token to a registry from before access tokens says it is too old
    Given I am signed in to a registry whose capabilities are "skills,sessions"
    When I run protostar with "auth login --registry {registry} --token-stdin" and "protostar_pat_hunter3" on standard input
    Then the exit code is 1
    And the output, with line breaks joined, contains "This registry is too old for access tokens."
    And the output does not contain "hunter3"
    And no stored session holds "hunter3"

  Scenario Outline: login refuses <arguments>
    When I run protostar with "auth login --registry https://unused.invalid <arguments>"
    Then the exit code is not 0
    And the output contains "<message>"
    And the output does not contain "hunter2"

    Examples:
      | arguments                                         | message                           |
      | --token protostar_pat_hunter2 --token-stdin       | with --token or --token-stdin     |
      | --token protostar_pat_hunter2 --provider github   | are for the browser sign-in       |

  Scenario: login's help says a token given on the command line is kept in shell history
    When I run protostar with "auth login --help"
    Then the output contains "--token-stdin"
    And the output, with line breaks joined, contains "shell history"

  Scenario Outline: a relative PROTOSTAR_CONFIG_DIR stops `<command>` instead of using the current folder
    Given PROTOSTAR_CONFIG_DIR is "not-a-full-path"
    When I run protostar with "<command> --registry https://unused.invalid"
    Then the exit code is not 0
    And the output, with line breaks joined, contains "PROTOSTAR_CONFIG_DIR is 'not-a-full-path', which is not an absolute path."
    And the output does not contain "   at "

    Examples:
      | command                 |
      | auth login --no-browser |
      | auth status             |
      | sync                    |

  Scenario: a hook with nowhere to keep its log still succeeds
    Given PROTOSTAR_CONFIG_DIR is "not-a-full-path"
    When I run protostar with "capture --hook SessionEnd"
    Then the exit code is 0
    And the output does not contain "   at "
