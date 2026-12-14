Feature: Listing skills and agents
  As a developer working across machines
  I want skills list and agents list to show what is in the registry and on this machine
  So that one command answers what I have, even when the registry cannot be asked

  Scenario: skills --help lists list and hides the old name remote
    When I run protostar with "skills --help"
    Then the exit code is 0
    And the output contains "list"
    And the output does not contain "remote"

  Scenario: Signed out, skills list shows this machine's skills and exits 1
    Given a fake claude-code harness
    And a global skill named "greeter" in the harness
    When I run protostar with "skills list --harness-home {harnessHome} --personal-only --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "greeter"
    And the output contains "Not signed in"
    And the output contains "Showing only the skills on this machine."

  Scenario: The old name skills remote still works, and lists this machine when signed out
    Given a fake claude-code harness
    And a global skill named "greeter" in the harness
    When I run protostar with "skills remote --harness-home {harnessHome} --global-only --registry https://unused.invalid"
    Then the exit code is 1
    And the output contains "greeter"
    And the output contains "Not signed in"

  Scenario: skills list --local reads only this machine
    Given a fake claude-code harness
    And a global skill named "greeter" in the harness
    And a global skill named "helper" in the harness
    When I run protostar with "skills list --local --json --harness-home {harnessHome} --personal-only --registry https://unused.invalid"
    Then the exit code is 0
    And standard output is a JSON array whose records have names "greeter,helper"

  Scenario: Signed out, skills list --json prints the error with this machine's records in it
    Given a fake claude-code harness
    And a global skill named "greeter" in the harness
    When I run protostar with "skills list --json --harness-home {harnessHome} --personal-only --registry https://unused.invalid"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in" with local names "greeter"
    And standard error is a JSON error with code "not_signed_in"

  Scenario: agents list --local lists this machine's agents
    Given a fake claude-code harness
    And an agent named "planner" in the harness
    When I run protostar with "agents list --local --harness-home {harnessHome} --personal-only"
    Then the exit code is 0
    And the output contains "planner"

  Scenario: Signed out, agents list --json prints the error with this machine's records in it
    Given a fake claude-code harness
    And an agent named "planner" in the harness
    When I run protostar with "agents list --json --harness-home {harnessHome} --personal-only --registry https://unused.invalid"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in" with local names "planner"
    And standard error is a JSON error with code "not_signed_in"

  Scenario: --version cannot go with --local
    When I run protostar with "agents list planner --local --version 2"
    Then the exit code is not 0
    And the output contains "cannot go with --local"
