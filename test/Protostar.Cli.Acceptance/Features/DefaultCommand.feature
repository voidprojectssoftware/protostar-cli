Feature: Default command guidance
  As a new user
  I want a bare protostar invocation to explain itself
  So that I know it is working and where to go next

  Scenario: Running with no arguments on a machine with no sign-in says what it is and to start with setup
    When I run protostar with no arguments
    Then the exit code is 0
    And the output contains "Back up and sync your Claude Code skills"
    And the output contains "Start here: `protostar setup --registry URL`"
