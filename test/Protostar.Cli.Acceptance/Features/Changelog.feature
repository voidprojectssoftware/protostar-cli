Feature: Release notes
  As a user who just got a newer protostar
  I want to read what changed, from the binary itself
  So that I learn about new commands and fixes without going to GitHub

  # The binary under test is built from this branch, so its version is at least as new as every release in CHANGELOG.md,
  # and the releases named here stay in the file for good. Each release adds one, so no scenario counts them all.

  Scenario: changelog prints the notes this build carries and ends with the full changelog
    When I run protostar with "changelog"
    Then the exit code is 0
    # A release, a heading and a change under it, whichever headings that release has: a fixes-only one has no "Features".
    And the output matches "(?m)^\d+\.\d+\.\d+ \(\d{4}-\d{2}-\d{2}\)\r?\n  \S.*\n    \S"
    And the output contains "https://github.com/voidprojectssoftware/protostar-cli/blob/main/CHANGELOG.md"
    And the output does not contain "](https://"

  Scenario: changelog --since prints every release after a version, newest first, without links
    When I run protostar with "changelog --since 0.8.0"
    Then the exit code is 0
    And the output matches "(?s)0\.10\.0 \(2026-12-14\).*0\.9\.0 \(2026-12-13\).*0\.8\.1 \(2026-12-13\)"
    And the output does not contain "0.8.0 (2026-12-13)"
    And the output contains "cli: memory delete, keeping the versions or erasing them with --all-versions"
    And the output does not contain "22406d2"
    And the output does not contain "[#"

  Scenario: changelog --since --json prints one object for a program
    When I run protostar with "changelog --since 0.8.1 --json"
    Then the exit code is 0
    And standard output is the release notes JSON since "0.8.1", ending with releases "0.10.0,0.9.0"

  Scenario: changelog refuses a --since that is not a version
    When I run protostar with "changelog --since yesterday"
    Then the exit code is not 0
    And the output contains "--since must be a version"

  Scenario Outline: a run that is not a person at a terminal neither shows what is new nor uses it up
    Given this machine last ran protostar "0.7.0"
    When I run protostar with "<command>"
    # The notice opens with "protostar <version>: what's new"; release notes may say "what's new" themselves.
    Then the output does not match "protostar \S+: what's new"
    And this machine still last ran protostar "0.7.0"

    Examples:
      | command                         |
      | projects show                   |
      | sessions status --json          |
      | changelog --since 0.9.0 --json  |
