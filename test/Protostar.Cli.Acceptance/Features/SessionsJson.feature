Feature: Session commands give agents structured results
  As a coding agent running protostar for a developer
  I want session results as JSON records with stable ids, and errors with codes
  So that I can act on them without parsing tables meant for people

  Scenario: sessions status --json prints one record per pending transcript
    Given a session transcript "6f83525b-790f-4654-944d-ba3b0c96453e" in the harness
    When I run protostar with "sessions status --json --harness-home {harnessHome} --registry https://127.0.0.1:1"
    Then the exit code is 1
    And standard output is a JSON array whose records have keys "6f83525b-790f-4654-944d-ba3b0c96453e"
    And the output contains "neverBackedUp"

  Scenario: Not signed in, sessions push --json gives an error code, the same object on both outputs
    Given a session transcript "6f83525b-790f-4654-944d-ba3b0c96453e" in the harness
    When I run protostar with "sessions push --json --harness-home {harnessHome} --registry https://not-signed-in.invalid"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in"
    And standard error is a JSON error with code "not_signed_in"

  Scenario: Not signed in, sessions list --json still lists this machine's pending sessions and says why the rest are missing
    Given a session transcript "6f83525b-790f-4654-944d-ba3b0c96453e" in the harness
    When I run protostar with "sessions list --json --harness-home {harnessHome} --registry https://not-signed-in.invalid"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in" with local keys "6f83525b-790f-4654-944d-ba3b0c96453e"
    And standard error is a JSON error with code "not_signed_in"

  Scenario: An unusable registry URL is an error code too
    When I run protostar with "sessions status --json --harness-home {harnessHome} --registry not-a-url"
    Then the exit code is 1
    And standard output is the JSON error "invalid_registry"
    And standard error is a JSON error with code "invalid_registry"

  Scenario: Not signed in, sessions show --json gives an error code, the same object on both outputs
    When I run protostar with "sessions show 7d3c9a52 --json --registry https://not-signed-in.invalid"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in"
    And standard error is a JSON error with code "not_signed_in"

  Scenario: sessions show needs an id
    When I run protostar with "sessions show"
    Then the exit code is not 0

  Scenario: A registry too old for sessions is refused by name, not with a 404
    Given I am signed in to a registry whose capabilities are "skills,search"
    When I run protostar with "sessions show 7d3c9a52 --registry {registry}"
    Then the exit code is 1
    And the output contains "This registry is too old for session backups. Update the registry."
    And the registry was asked only for its capabilities

  Scenario: A registry too old for sessions is registry_incompatible under --json
    Given I am signed in to a registry whose capabilities are "skills,search"
    When I run protostar with "sessions show 7d3c9a52 --json --registry {registry}"
    Then the exit code is 1
    And standard output is the JSON error "registry_incompatible"
    And standard error is a JSON error with code "registry_incompatible"
    And the output contains "too old for session backups"
    And the registry was asked only for its capabilities

  Scenario Outline: A registry that does not list redacted-read is refused before any session is read
    Given I am signed in to a registry whose capabilities are "<capabilities>"
    When I run protostar with "sessions show 7d3c9a52 <format> --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for serving sessions with secrets redacted"
    And the registry was asked only for its capabilities

    Examples:
      | capabilities  | format |
      | sessions      |        |
      | sessions      | --json |

  Scenario Outline: A registry too old to list capabilities is refused before any session is read
    Given I am signed in to a registry that lists no capabilities
    When I run protostar with "sessions show 7d3c9a52 <format> --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for serving sessions with secrets redacted"
    And the registry was asked only for its capabilities

    Examples:
      | format |
      |        |
      | --json |
