Feature: Help lists available commands
  As a user
  I want protostar --help to list the commands
  So that I can discover what protostar can do

  Scenario: --help lists the install and uninstall commands
    When I run protostar with "--help"
    Then the exit code is 0
    And the output contains "install"
    And the output contains "uninstall"

  Scenario: Descriptions in help keep their full stops
    When I run protostar with "--help"
    Then the output contains "Remove an installed protostar."

  Scenario: agents --help lists list and hides the old name remote, as skills --help does
    When I run protostar with "agents --help"
    Then the exit code is 0
    And the output contains "list"
    And the output does not contain "remote"

  Scenario: The root help leaves out the hidden capture command
    When I run protostar with "--help"
    Then the output does not match "(?m)^\s+capture\b"

  Scenario Outline: Help with NO_COLOR is plain text, even where Spectre would colour a pipe
    Given NO_COLOR is set
    When I run protostar with "<command>"
    Then the exit code is 0
    And standard output holds no escape codes

    Examples:
      | command             |
      | --help              |
      | skills --help       |
      | skills edit --help  |

  Scenario: The root help lists the commands under headings, with the plural names
    When I run protostar with "--help"
    Then the exit code is 0
    And the output matches "(?ms)^GET STARTED:\s+setup\b.*^\s+auth\b.*^YOUR RESOURCES:\s+skills\b.*^\s+memories\b.*^\s+clusters\b.*^FIND:\s+search\b.*^\s+mcp\b.*^THIS INSTALL:\s+install\b.*^\s+uninstall\b"
    And the output does not match "(?m)^\s+(skill|agent|session|cluster|config|memory|project)\s"
    And the output does not contain "OTHER:"

  # Council wave 6: Sofia copied an existing skill to learn the format.
  Scenario Outline: create --help shows a file to start from
    When I run protostar with "<command> --help"
    Then the exit code is 0
    And the output contains "TEMPLATE:"
    And the output contains "name: NAME"
    And the output contains "description: When to use this <kind>, in one line."

    Examples:
      | command       | kind  |
      | skills create | skill |
      | agents create | agent |

  # Council wave 6: setup's --yes was a paragraph; each option is one line, and what it means at length is below them.
  Scenario: setup --help explains going ahead under the options
    When I run protostar with "setup --help"
    Then the output contains "Go ahead without asking. See GOING AHEAD below."
    And the output contains "GOING AHEAD:"
