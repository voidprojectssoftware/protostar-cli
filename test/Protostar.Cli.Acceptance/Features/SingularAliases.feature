Feature: The singular command names still work
  As someone with scripts or notes that call cluster, config, memory or project, or who types skill for skills
  I want the singular names to keep working now that every resource command is plural
  So that nothing I set up or typed before the rename breaks

  Scenario Outline: A singular name runs the same command as the plural
    Given a fake claude-code harness
    And a global skill named "greeter" in the harness
    And an agent named "planner" in the harness
    When I run protostar with "<singular> list --local --harness-home {harnessHome} --personal-only"
    Then the exit code is 0
    And the output contains "<item>"

    Examples:
      | singular | item    |
      | skill    | greeter |
      | agent    | planner |

  Scenario: session is sessions
    Given a session transcript "6f83525b-790f-4654-944d-ba3b0c96453e" in the harness
    When I run protostar with "session status --json --harness-home {harnessHome} --registry https://127.0.0.1:1"
    Then the exit code is 1
    And standard output is a JSON array whose records have keys "6f83525b-790f-4654-944d-ba3b0c96453e"

  Scenario: memory is memories
    Given a memory file "dns.md" in the harness that no transcript accounts for
    When I run protostar with "memory list --json --harness-home {harnessHome} --registry https://not-signed-in.invalid"
    Then the exit code is 1
    And standard output is the JSON error "not_signed_in" with "dns.md" in local under its memory folder's name

  Scenario Outline: The old singular names of the other resources still answer
    When I run protostar with "<singular> --help"
    Then the exit code is 0
    And the output contains "<subcommand>"

    Examples:
      | singular | subcommand |
      | cluster  | add        |
      | config   | secrets    |
      | memory   | push       |
      | project  | unlink     |

  Scenario: An option before a singular name is refused with where it goes, as for the plural
    When I run protostar with "--registry https://localhost:1 agent list"
    Then the exit code is not 0
    And the output contains "--registry goes after the subcommand"
    And the output, with line breaks joined, contains "Run: protostar agent list --registry https://localhost:1"
