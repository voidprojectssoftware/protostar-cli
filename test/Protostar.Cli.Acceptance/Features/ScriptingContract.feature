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
      | backup                   | Did you mean `protostar sync`?       |
      | login                    | Did you mean `protostar auth login`? |
      | skills list --forse      | Unknown option --forse               |
      | --registry x skills list | --registry goes after the subcommand |
      | update --channel other   | --channel must be stable or edge     |
      | sessions show            | missing required argument            |
      | projects rename widget   | missing required argument            |

  Scenario Outline: with --json a refused command line is the JSON error invalid_usage
    When I run protostar with "<typed>"
    Then the exit code is 2
    And standard output is the JSON error "invalid_usage"
    And standard error is empty

    Examples:
      | typed                       |
      | frobnicate --json           |
      | skills list --forse --json  |
      | --json skills list          |
      | search x --kind other --json |

  # cli#326: a usage error under --json left standard output empty, so a script needed three branches for three shapes.
  Scenario: an unknown option under --json is the error object on standard output too, with exit 2
    When I run protostar with "skills list --json --bogus"
    Then the exit code is 2
    And standard output is the JSON error "invalid_usage"
    And standard error is empty

  # cli#326: a well-formed token the registry refuses was session_expired, though an access token has no session.
  Scenario: an access token the registry refuses is invalid_token, not session_expired
    Given PROTOSTAR_TOKEN is "protostar_pat_revoked1"
    And a registry that refuses every access token
    When I run protostar with "search notes --json --registry {registry}"
    Then the exit code is 1
    And standard output is the JSON error "invalid_token"
    And standard error is empty

  # Council wave 6: in plain mode too, errors go to standard error and standard output carries only data.
  Scenario: a refused access token in plain mode is on standard error, with standard output empty
    Given PROTOSTAR_TOKEN is "protostar_pat_revoked1"
    And a registry that refuses every access token
    When I run protostar with "search notes --registry {registry}"
    Then the exit code is 1
    And standard output is empty
    And standard error contains "PROTOSTAR_TOKEN"

  Scenario: a malformed access token in plain mode is on standard error, and the local list on standard output
    Given a global skill named "solo" in the harness
    And PROTOSTAR_TOKEN is "bogus123"
    When I run protostar with "skills list --registry https://localhost:9 --harness-home {harnessHome}"
    Then the exit code is 1
    And standard output contains "solo"
    And standard output does not contain "PROTOSTAR_TOKEN"
    And standard error contains "PROTOSTAR_TOKEN does not hold a protostar access token"

  Scenario: a push refused for a read-only access token says how to get one that can write
    Given a global skill named "solo" in the harness
    And PROTOSTAR_TOKEN is "protostar_pat_readonly1"
    And a registry that takes the access token as read-only
    When I run protostar with "skills push --registry {registry} --harness-home {harnessHome}"
    Then the exit code is 1
    And the output, with line breaks joined, contains "Create one with write access where you are signed in through the browser: `protostar auth token create --name NAME`."
    And the output, with line breaks joined, contains "In a container, set PROTOSTAR_TOKEN to a token with write access."

  Scenario: update --help carries the pin lines whole, for a terminal without a browser
    When I run protostar with "update --help"
    Then the output contains "PIN A VERSION:"
    And the output contains "curl -fsSL https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts/install.sh | sh -s -- --version VERSION"
    And the output contains "& ([scriptblock]::Create((irm https://raw.githubusercontent.com/voidprojectssoftware/protostar-cli/main/scripts/install.ps1))) -Version VERSION"
    And the output contains "https://docs.voidprojects.ai/cli/get-started/installation"

  Scenario: a refused capture command line exits 1, never the 2 that Claude Code reads as blocking
    When I run protostar with "capture --hookx Stop"
    Then the exit code is 1
    And standard output is empty
    And the output contains "Unknown option --hookx"

  # Council wave 6: the root help is short, and its last line names the whole one, so Dev still finds these.
  Scenario: root help names the help that has the environment variables and exit codes
    When I run protostar with "--help"
    Then the exit code is 0
    And the output does not contain "ENVIRONMENT:"
    And the output contains "protostar --help --all adds environment variables and exit codes."

  Scenario: root help lists the environment variables protostar reads
    When I run protostar with "--help --all"
    Then the exit code is 0
    And the output contains "ENVIRONMENT:"
    And the output contains "PROTOSTAR_TOKEN"
    And the output contains "PROTOSTAR_REGISTRY_URL"
    And the output contains "PROTOSTAR_CONFIG_DIR"
    And the output contains "PROTOSTAR_NO_UPDATE_CHECK"
    And the output contains "PROTOSTAR_NO_INPUT"
    And the output, with line breaks joined, contains "--no-input on any command"

  # cli#337: a script's author looks for the exit codes in the root help first.
  Scenario: root help ends with the exit codes
    When I run protostar with "--help --all"
    Then the exit code is 0
    And the output contains "EXIT CODES:"
    And the output matches "(?m)^\s+2\s+The command line was refused\."
    And the output matches "(?m)^\s+100\s+update --check: a newer version is out\."

  Scenario: --json help says the output is one array
    When I run protostar with "skills list --help"
    Then the output contains "Print one JSON array"
    And the output does not contain "JSON record per"

  # cli#308: --check only looks, so it never says "Not updated". What it says when there is a release to compare with is
  # driven with real binaries and a fake GitHub by scripts/check-update.mjs.
  Scenario: update --check on a build that cannot check exits 3, not the 1 of a failure, and says it could not check
    When I run protostar with "update --check"
    Then the exit code is 3
    And the output contains "Cannot check for a newer version here."
    And the output contains "development build"
    And the output does not contain "Not updated"

  # Council wave 6: a check says whether there is an update and the one command to run, not every install line.
  Scenario: update --check prints at most one command to run
    When I run protostar with "update --check"
    Then the output does not contain "To pin"
    And the output does not contain "sh -s -- --version VERSION"

  Scenario: update --check --json names the same channel as changelog does
    When I run protostar with "update --check --json"
    Then standard output is a JSON object whose "channel" is the channel changelog names for this build

  Scenario Outline: update --version refuses what it cannot install before asking anything
    When I run protostar with "<typed>"
    Then the exit code is 2
    And the output contains "<said>"

    Examples:
      | typed                                   | said                                       |
      | update --version latest                 | --version needs a release's version        |
      | update --version 0.12.0 --channel edge  | cannot go with --channel                   |
      | update --version 0.12.0 --json          | --json cannot ask before installing        |

  Scenario: update --version on a development build offers the install script for that version
    When I run protostar with "update --version 0.12.0 --yes"
    Then the exit code is 3
    And the output offers this system's install script for version "0.12.0"

  Scenario: update --check --json says why it cannot check
    When I run protostar with "update --check --json"
    Then the exit code is 3
    And standard output is a JSON object whose "outcome" is "refused"
    And standard error is empty

  Scenario Outline: <command> --json when not signed in prints the error object on both outputs
    Given a global skill named "solo" in the harness
    And an agent named "helper" in the harness
    When I run protostar with "<command> --json --registry https://unused.invalid --harness-home {harnessHome}"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in"
    And standard error is empty

    Examples:
      | command     |
      | sync        |
      | skills push |
      | agents push |

  Scenario Outline: projects <command> --json when not signed in prints the error object on both outputs
    When I run protostar with "projects <command> --json --registry https://unused.invalid"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in"
    And standard error is empty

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
    And standard error is empty

  Scenario: a bad access token makes skills list --json print the error object, never a list
    Given a global skill named "solo" in the harness
    And PROTOSTAR_TOKEN is "hunter2"
    When I run protostar with "skills list --json --registry https://unused.invalid --harness-home {harnessHome}"
    Then the exit code is 1
    And standard output is the JSON error "invalid_token" with local names "solo"
    And standard error is empty
    And the output does not contain "hunter2"

  Scenario: a list from this machine alone, asked for with --local, is not marked
    Given a global skill named "solo" in the harness
    When I run protostar with "skills list --json --local --harness-home {harnessHome}"
    Then the exit code is 0
    And standard output does not contain "complete"
