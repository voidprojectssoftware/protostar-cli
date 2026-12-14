Feature: The scripting contract
  As a script, a Dockerfile or a coding agent driving protostar
  I want refused command lines, exit codes and --json to behave the same on every command
  So that I can tell success, failure and partial output apart without reading text meant for people

  # cli#257: a refused command line went to standard output as text and exited 255, even with --json.

  Scenario Outline: a refused command line goes to standard error and exits 2
    When I run protostar with "<typed>"
    Then the exit code is 2
    And standard output is empty
    And the output contains "<said>"

    Examples:
      | typed                    | said                                 |
      | frobnicate               | Unknown command 'frobnicate'         |
      | skills list --forse      | Unknown option --forse               |
      | --registry x skills list | --registry goes after the subcommand |
      | update --channel other   | --channel must be stable or edge     |
      | sessions show            | missing required argument            |
      | projects rename widget   | missing required argument            |

  Scenario Outline: with --json a refused command line is the JSON error invalid_usage
    When I run protostar with "<typed>"
    Then the exit code is 2
    And standard output is empty
    And standard error is a JSON error with code "invalid_usage"

    Examples:
      | typed                       |
      | frobnicate --json           |
      | skills list --forse --json  |
      | --json skills list          |
      | search x --kind other --json |

  Scenario: a refused capture command line exits 1, never the 2 that Claude Code reads as blocking
    When I run protostar with "capture --hookx Stop"
    Then the exit code is 1
    And standard output is empty
    And the output contains "Unknown option --hookx"

  Scenario: root help lists the environment variables protostar reads
    When I run protostar with "--help"
    Then the exit code is 0
    And the output contains "ENVIRONMENT:"
    And the output contains "PROTOSTAR_TOKEN"
    And the output contains "PROTOSTAR_REGISTRY_URL"
    And the output contains "PROTOSTAR_CONFIG_DIR"
    And the output contains "PROTOSTAR_NO_UPDATE_CHECK"

  Scenario: --json help says the output is one array
    When I run protostar with "skills list --help"
    Then the output contains "Print one JSON array"
    And the output does not contain "JSON record per"

  Scenario: update --check on a build that cannot check exits 3, not the 1 of a failure
    When I run protostar with "update --check"
    Then the exit code is 3
    And the output contains "development build"

  Scenario: update --check --json says why it cannot check
    When I run protostar with "update --check --json"
    Then the exit code is 3
    And standard output is a JSON object whose "outcome" is "refused"
    And standard error is a JSON error with code "cannot_update"

  Scenario Outline: <command> --json when not signed in prints the error object only
    Given a global skill named "solo" in the harness
    And an agent named "helper" in the harness
    When I run protostar with "<command> --json --registry https://unused.invalid --harness-home {harnessHome}"
    Then the exit code is 1
    And standard output is empty
    And standard error is a JSON error with code "not_signed_in"

    Examples:
      | command     |
      | sync        |
      | skills push |
      | agents push |

  Scenario Outline: projects <command> --json when not signed in prints the error object only
    When I run protostar with "projects <command> --json --registry https://unused.invalid"
    Then the exit code is 1
    And standard output is empty
    And standard error is a JSON error with code "not_signed_in"

    Examples:
      | command               |
      | list                  |
      | rename widget gadget  |

  # cli#308: on failure standard output is never an array a script could take for the whole list.
  Scenario: a list the registry could not complete prints the error object, with this machine's part inside it
    Given a global skill named "solo" in the harness
    When I run protostar with "skills list --json --registry https://unused.invalid --harness-home {harnessHome}"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in" with local names "solo"
    And standard error is a JSON error with code "not_signed_in"

  Scenario: a bad access token makes skills list --json print the error object, never a list
    Given a global skill named "solo" in the harness
    And PROTOSTAR_TOKEN is "hunter2"
    When I run protostar with "skills list --json --registry https://unused.invalid --harness-home {harnessHome}"
    Then the exit code is 1
    And standard output is the JSON error "invalid_token" with local names "solo"
    And standard error is a JSON error with code "invalid_token"
    And the output does not contain "hunter2"

  Scenario: a list from this machine alone, asked for with --local, is not marked
    Given a global skill named "solo" in the harness
    When I run protostar with "skills list --json --local --harness-home {harnessHome}"
    Then the exit code is 0
    And standard output does not contain "complete"
