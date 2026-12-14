Feature: Reading a skill, agent or memory file from standard input
  As a developer scripting protostar without a terminal
  I want the way to read standard input that protostar prints to be one that works
  So that copying it from a message or the help is enough (#195)

  Spectre reads a `-` on its own as an option with no name, so `--from -` cannot be parsed. Every message, help
  text and doc says `--from=-`, and `--from -` is refused with the line that works.

  Scenario Outline: <command> --from - is refused with the line that works, and that line runs
    When I run protostar with "<command> --from - --registry https://unused.invalid"
    Then the exit code is not 0
    And the output contains "write --from=- as one word"
    And the output, with line breaks joined, contains "Run: protostar <command> --from=- --registry https://unused.invalid"
    When I run the line it suggests, with "---" on standard input
    # Past parsing, each stops at what this test machine lacks (a harness, a sign-in), never at an option error.
    Then the output does not contain "Error:"
    And the output does not contain "Option does not have a name"
    And the output does not contain "is not read"
    And the output does not contain "Unknown option"

    Examples:
      | command                |
      | skills create notes    |
      | skills edit notes      |
      | agents create planner  |
      | agents edit planner    |
      | memories create notes.md |
      | memories edit notes.md   |

  Scenario Outline: The help for <command> gives the spelling that works
    When I run protostar with "<command> --help"
    Then the output contains "--from=-"

    Examples:
      | command        |
      | skills create  |
      | skills edit    |
      | agents create  |
      | agents edit    |
      | memories create  |
      | memories edit    |
