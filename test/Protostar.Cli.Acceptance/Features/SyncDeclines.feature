Feature: sync remembers an item you declined
  As a developer who said no to installing another machine's skill on this one
  I want sync to remember that answer
  So that it stops asking every time, until the skill changes or I install it myself

  # cli#316: the no is kept per machine in ~/.protostar/declined.json, by registry, with the version declined.

  Background:
    Given a fake claude-code harness
    And a registry that takes the access token, where nothing is backed up yet
    And my one other machine "old-laptop" has its settings in the registry
    And the registry holds the skill "greet" at version 1, pushed by old-laptop
    # Signed in with a stored access token, not PROTOSTAR_TOKEN, which tells every command never to ask.
    When I run protostar with "auth login --token protostar_pat_laptop --registry {registry}"
    Then the exit code is 0
    When I run protostar with "skills pull greet --registry {registry} --harness-home {harnessHome}"
    Then the harness has the skill "greet" at version 1

  Scenario: A no is remembered: the next sync asks nothing, lists it as left out, and a new version asks again
    Given the registry holds the skill "py-style" at version 1, pushed by old-laptop
    When I run protostar with "sync --registry {registry} --harness-home {harnessHome}" on a terminal, typing "n\r"
    Then the output contains "Install it here?"
    And the output, with line breaks joined, contains "py-style: not installed, as you chose (new, from old-laptop); not asked again until it changes. `protostar skills pull py-style` installs it."
    And the harness has no skill "py-style"
    When I run protostar with "sync --registry {registry} --harness-home {harnessHome}" on a terminal, typing "y\r"
    Then the output does not contain "Install it here?"
    And the output contains "Left out:"
    And the output, with line breaks joined, contains "py-style: not installed, as you chose before (from old-laptop); not asked again until it changes. `protostar skills pull py-style` installs it."
    And the harness has no skill "py-style"
    When I run protostar with "sync --json --registry {registry} --harness-home {harnessHome}"
    Then the output contains '"name":"py-style","project":null,"machine":"old-laptop","version":1,"declined":true,"declinedBefore":true'
    And the harness has no skill "py-style"
    And the registry was asked for "GET /v1/skills/py-style/files" 0 times
    When the registry holds the skill "py-style" at version 2, pushed by old-laptop
    And I run protostar with "sync --registry {registry} --harness-home {harnessHome}" on a terminal, typing "n\r"
    Then the output contains "Install it here?"
    And the harness has no skill "py-style"

  Scenario: The pull the summary names installs a declined skill, and sync no longer lists it as left out
    Given the registry holds the skill "py-style" at version 1, pushed by old-laptop
    When I run protostar with "sync --registry {registry} --harness-home {harnessHome}" on a terminal, typing "n\r"
    Then the harness has no skill "py-style"
    When I run protostar with "skills pull py-style --registry {registry} --harness-home {harnessHome}"
    Then the exit code is 0
    And the harness has the skill "py-style" at version 1
    When I run protostar with "sync --registry {registry} --harness-home {harnessHome}" on a terminal, typing "y\r"
    Then the output does not contain "Install it here?"
    And the output does not contain "as you chose"
