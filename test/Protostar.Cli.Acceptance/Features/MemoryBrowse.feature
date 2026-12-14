Feature: Browse memory across projects
  As a developer with projects on several machines
  I want to list and read my agents' memory without checking a project out
  So that what one machine learned is available from any other

  Scenario: Not signed in, memories list --json still lists this machine's memory and says why the rest is missing
    Given a memory file "dns.md" in the harness that no transcript accounts for
    When I run protostar with "memories list --json --harness-home {harnessHome} --registry https://not-signed-in.invalid"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in" with "dns.md" in local under its memory folder's name
    And standard error is a JSON error with code "not_signed_in"

  Scenario: memories list --local needs no sign-in
    When I run protostar with "memories list --local --harness-home {harnessHome} --registry https://not-signed-in.invalid"
    Then the exit code is 0
    And the output contains "No agent memory found on this machine."

  Scenario Outline: A registry that cannot redact memory is refused before any memory is read
    Given I am signed in to a registry whose capabilities are "memory,memory-content"
    When I run protostar with "memories show dns.md --project alpha <format> --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for serving memory with secrets redacted"
    And the registry was asked only for its capabilities

    Examples:
      | format |
      |        |
      | --json |

  Scenario: memories show --json fails with the error object on both outputs
    When I run protostar with "memories show dns.md --json --registry https://not-signed-in.invalid"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in"
    And standard error is a JSON error with code "not_signed_in"

  Scenario: A version below 1 is refused
    When I run protostar with "memories show dns.md --version 0"
    Then the exit code is not 0
    And the output contains "--version must be 1 or more."
