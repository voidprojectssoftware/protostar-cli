Feature: Uninstalling protostar
  As a user
  I want protostar uninstall to remove an installed binary
  So that I can cleanly remove the tool

  Scenario: Uninstalling removes the installed binary
    Given a clean install sandbox
    When I run protostar with "install --dir {installDir} --no-modify-path --no-hooks"
    And I run protostar with "uninstall --dir {installDir} --no-modify-path --no-hooks"
    Then the exit code is 0
    And the output contains "Removed"
    And no protostar binary exists in the install dir

  Scenario: A self-uninstall removes the binary that is currently running
    Given a clean install sandbox
    When I run protostar with "install --dir {installDir} --no-modify-path --no-hooks"
    And I run the installed protostar with "uninstall --dir {installDir} --no-modify-path --no-hooks"
    Then the exit code is 0
    And the output contains "Removed"
    And within 20 seconds no protostar binary exists in the install dir

  Scenario: Uninstalling when nothing is installed is a no-op
    Given a clean install sandbox
    When I run protostar with "uninstall --dir {installDir} --no-modify-path --no-hooks"
    Then the exit code is 0
    And the output contains "Nothing to remove"

  Scenario: Uninstalling also removes capture hooks from the harness
    Given a clean install sandbox
    And a fake claude-code harness
    When I run protostar with "install --dir {installDir} --no-modify-path --harness-home {harnessHome}"
    And I run protostar with "uninstall --dir {installDir} --no-modify-path --harness-home {harnessHome}"
    Then the exit code is 0
    And the harness has 0 protostar PostToolUse hooks

  Scenario: Uninstalling removes the install folder when only protostar was in it
    Given a clean install sandbox
    When I run protostar with "install --dir {installDir} --no-modify-path --no-hooks"
    And I run protostar with "uninstall --dir {installDir} --no-modify-path --no-hooks"
    Then the exit code is 0
    And the install dir does not exist

  Scenario: Uninstalling keeps other tools in a shared install folder
    Given a clean install sandbox
    When I run protostar with "install --dir {installDir} --no-modify-path --no-hooks"
    And the install dir also holds "claude" and "other-tool"
    And I run protostar with "uninstall --dir {installDir} --no-modify-path --no-hooks"
    Then the exit code is 0
    And the output contains "Kept the folder, its other files"
    And no protostar binary exists in the install dir
    And the install dir holds only "claude" and "other-tool"

  Scenario: A self-uninstall keeps other tools in a shared install folder
    Given a clean install sandbox
    When I run protostar with "install --dir {installDir} --no-modify-path --no-hooks"
    And the install dir also holds "claude" and "other-tool"
    And I run the installed protostar with "uninstall --dir {installDir} --no-modify-path --no-hooks"
    Then the exit code is 0
    And within 20 seconds no protostar binary exists in the install dir
    And within 20 seconds the install dir holds only "claude" and "other-tool"
