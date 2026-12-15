Feature: Setting up a machine in one command
  As a developer on a new machine
  I want protostar setup to sign me in, install hooks, back up and pull my skills, and back up my sessions
  So that the machine is ready to work in minutes

  Scenario: setup --help lists its options
    When I run protostar with "setup --help"
    Then the exit code is 0
    And the output contains "--yes"
    And the output contains "--no-browser"
    And the output contains "--provider"
    And the output contains "--token-stdin"
    And the output contains "--projects"
    And the output, with line breaks joined, contains "shell history"

  Scenario: An unreachable registry fails sign-in, and with --yes hooks are still installed
    Given a fake claude-code harness
    When I run protostar with "setup --yes --registry https://127.0.0.1:1 --harness-home {harnessHome}"
    Then the exit code is 1
    And the output contains "Sign-in: failed"
    And the output contains "Hooks: done"
    And the output contains "Skills: skipped. Needs the registry, which could not be reached."
    And the output contains "Configuration: skipped. Needs the registry, which could not be reached."
    And the output contains "MCP server: skipped. The `claude` command was not found"
    And the output contains "claude mcp add --scope user protostar --"
    And the harness settings contain "capture --hook"

  Scenario Outline: An unreachable registry fails sign-in step by step when already signed in (<token> token)
    Given a fake claude-code harness
    And a stored session for "https://127.0.0.1:2" whose access token is <token>
    When I run protostar with "setup --yes --registry https://127.0.0.1:2 --harness-home {harnessHome}"
    Then the exit code is 1
    And the output contains "Sign-in: failed. Could not reach the registry at https://127.0.0.1:2"
    And the output contains "Hooks: done"
    And the output contains "Skills: skipped. Needs the registry, which could not be reached."
    And the output does not contain "discovery document"
    And the harness settings contain "capture --hook"

    Examples:
      | token   |
      | current |
      | expired |

  # cli#307. One record per step, in the shape sync --json uses; what each step does against a registry that answers is in
  # SetupServiceTests (Setup_json_has_one_record_per_step_with_its_outcome_and_message).
  Scenario: setup --json prints one object with a record per step, and nothing else on standard output
    Given a fake claude-code harness
    When I run protostar with "setup --yes --registry https://127.0.0.1:1 --harness-home {harnessHome} --json"
    Then the exit code is 1
    And standard output is a JSON object whose steps are "signIn, hooks, skills, agents, memory, configuration, mcp, sessions"
    And standard output is a JSON object whose every step has "outcome" and "message"
    And standard output is a JSON object whose "ok" is "false"
    And standard output is a JSON object whose "error.code" is "registry_unreachable"
    And standard error is empty
    And standard output holds no escape codes
    And the harness settings contain "capture --hook"

  Scenario: An invalid registry URL stops before any step
    When I run protostar with "setup --registry not-a-url"
    Then the exit code is 1
    And the output contains "Invalid registry URL"

  # cli#256. An access token, checkouts already cloned, and the configuration step. What each does against a registry that
  # answers is in the unit tests (SetupServiceTests, CheckoutFinderTests) and the pull request's run against a real one.

  Scenario: setup with an access token from standard input signs in without a browser, and a registry that does not answer saves nothing
    Given a fake claude-code harness
    When I run protostar with "setup --yes --registry https://127.0.0.1:4 --harness-home {harnessHome} --token-stdin" and "protostar_pat_hunter4" on standard input
    Then the exit code is 1
    And the output contains "Sign-in: failed. Could not reach the registry"
    And the output contains "Hooks: done"
    And the output does not contain "hunter4"
    And no stored session holds "hunter4"

  Scenario: setup with a value that is no access token saves nothing and never prints it
    Given a fake claude-code harness
    When I run protostar with "setup --registry https://unused.invalid --harness-home {harnessHome} --token hunter5"
    Then the exit code is 1
    And the output, with line breaks joined, contains "not a protostar access token"
    And the output does not contain "hunter5"
    And no stored session holds "hunter5"

  Scenario: setup with --token while PROTOSTAR_TOKEN is set says which token is used and stores nothing
    Given a fake claude-code harness
    And PROTOSTAR_TOKEN is "protostar_pat_fromenv"
    When I run protostar with "setup --registry https://127.0.0.1:5 --harness-home {harnessHome} --token protostar_pat_hunter6"
    Then the exit code is 1
    And the output contains "PROTOSTAR_TOKEN is set"
    And the output does not contain "hunter6"
    And no stored session holds "hunter6"

  Scenario Outline: setup refuses <arguments>
    When I run protostar with "setup --registry https://unused.invalid <arguments>"
    Then the exit code is 2
    And the output contains "<message>"
    And the output does not contain "hunter2"

    Examples:
      | arguments                                       | message                                   |
      | --token protostar_pat_hunter2 --token-stdin     | with --token or --token-stdin             |
      | --token protostar_pat_hunter2 --no-browser      | are for the browser sign-in               |
      | --projects /no/such/folder/for/protostar        | --projects names a folder that does not exist |

  # cli#346. One question in setup: the one other machine's settings are a line of the plan, off, and one answer turns it on.
  Rule: setup asks one question, and the one other machine's settings are a line of its plan

    Scenario: On a terminal the plan shows the other machine's settings off, and answering s brings them
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      And my one other machine "old-laptop" has its settings in the registry
      When I run protostar with "setup --registry {registry} --harness-home {harnessHome} --token protostar_pat_laptop" on a terminal, typing "s\r"
      Then the output contains "Also bring settings from old-laptop: off (linux, version 1)"
      And the output matches "\n\S* +model +sonnet\r?\n"
      And the output does not contain "settings/model"
      And the output contains "s also bring old-laptop's settings"
      And the output contains "n stop [y/s/n] (y): s"
      And the output does not contain "Apply old-laptop's settings here?"
      And the output contains "Configuration: done. Applied old-laptop's settings here, version 1: 2 added."
      And the harness settings have "model" as "sonnet"

    Scenario: On a terminal a plain yes goes ahead without the other machine's settings
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      And my one other machine "old-laptop" has its settings in the registry
      When I run protostar with "setup --registry {registry} --harness-home {harnessHome} --token protostar_pat_laptop" on a terminal, typing "\r"
      Then the output contains "Also bring settings from old-laptop: off"
      And the output contains "Go ahead? y yes"
      And the output contains "n stop [y/s/n] (y):"
      And the output does not contain "Applied old-laptop's settings"
      And the harness settings have no "model"

    Scenario: setup --yes never brings another machine's settings
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      And my one other machine "old-laptop" has its settings in the registry
      When I run protostar with "setup --yes --registry {registry} --harness-home {harnessHome} --token protostar_pat_laptop" on a terminal
      Then it finished within 30 seconds
      And the output does not contain "Also bring settings from old-laptop"
      And the output does not contain "Applied old-laptop's settings"
      And the harness settings have no "model"

  # cli#346. An access token in the environment is automation: nothing is asked. cli#352: it goes ahead only with --yes.
  Rule: with PROTOSTAR_TOKEN set nothing is asked, even on a terminal

    Scenario: PROTOSTAR_TOKEN and --yes on a terminal: setup does not wait, goes ahead, and brings no other machine's settings
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      And my one other machine "old-laptop" has its settings in the registry
      And PROTOSTAR_TOKEN is "protostar_pat_container"
      When I run protostar with "setup --yes --registry {registry} --harness-home {harnessHome}" on a terminal
      Then it finished within 30 seconds
      And the output contains "Going ahead: --yes was given."
      And the output does not contain "Go ahead?"
      And the output contains "Hooks: done"
      And the harness settings contain "capture --hook"
      And the harness settings have no "model"

    Scenario: PROTOSTAR_TOKEN on a terminal without --yes: setup does not wait, and writes nothing after the sign-in
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      And PROTOSTAR_TOKEN is "protostar_pat_container"
      When I run protostar with "setup --registry {registry} --harness-home {harnessHome}" on a terminal
      Then it finished within 30 seconds
      And the exit code is 1
      And the output contains "Not going ahead without --yes."
      And the output contains "Nothing else was written: PROTOSTAR_TOKEN is set. Run `protostar setup --yes` to go ahead."
      And the output does not contain "Go ahead?"
      And the harness has no settings file

  # cli#352. With no one to ask, setup signs in, shows its plan, and writes nothing else without --yes, as configs pull and the
  # deletes do: council testers who wanted only to sign in found hooks, skills and memory in their checkouts (wave 6).
  Rule: with no terminal to ask on, setup goes ahead only with --yes

    Scenario: setup piped without --yes signs in, shows the plan, and writes nothing else
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      When I run protostar with "setup --registry {registry} --harness-home {harnessHome} --token-stdin" and "protostar_pat_piped" on standard input
      Then the exit code is 1
      And the output contains "Sign-in: done"
      And the output contains "Here is what setup will change on this machine."
      And the output contains "Not going ahead without --yes."
      And the output contains "Nothing else was written: there is no terminal to ask on. Run `protostar setup --yes` to go ahead."
      And the output does not contain "Hooks:"
      And the output does not contain "protostar_pat_piped"
      And the harness has no settings file

    Scenario: setup piped with --yes goes ahead as before
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      When I run protostar with "setup --yes --registry {registry} --harness-home {harnessHome} --token-stdin" and "protostar_pat_piped" on standard input
      Then the output contains "Sign-in: done"
      And the output contains "Going ahead: --yes was given."
      And the output contains "Hooks: done"
      And the output does not contain "Nothing else was written"
      And the harness settings contain "capture --hook"

    Scenario: setup --json without --yes names the error needs_yes, and writes nothing after the sign-in
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      When I run protostar with "setup --json --registry {registry} --harness-home {harnessHome} --token-stdin" and "protostar_pat_piped" on standard input
      Then the exit code is 1
      And standard output is a JSON object whose "ok" is "false"
      And standard output is a JSON object whose "error.code" is "needs_yes"
      And standard output is a JSON object whose steps are "signIn"
      And the harness has no settings file

  # cli#352. Standard input is the terminal: the token is asked for, and what is typed is not shown (council wave 6).
  Rule: --token-stdin on a terminal asks for the token and hides it

    Scenario: A token typed for --token-stdin on a terminal is not echoed, and signs in
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      When I run protostar with "setup --yes --registry {registry} --harness-home {harnessHome} --token-stdin" on a terminal, typing "protostar_pat_typed\r"
      Then it finished within 30 seconds
      And the output contains "Paste your access token (hidden):"
      And the output contains "Sign-in: done. Signed in to"
      And the output does not contain "protostar_pat_typed"

    Scenario: --token-stdin on a terminal under --no-input is still refused
      When I run protostar with "setup --no-input --registry https://unused.invalid --token-stdin" on a terminal
      Then it finished within 30 seconds
      And the exit code is 2
      And the output contains "--token-stdin reads the access token from a pipe or a file"

  # cli#346. Standard input is the token; the question is asked on the terminal, and typed there.
  Rule: with standard input piped and a terminal on standard output, the question is asked on the terminal

    Scenario: A token piped into setup --token-stdin, and the plan's question answered on the terminal
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      When I run protostar with "setup --registry {registry} --harness-home {harnessHome} --token-stdin" on a terminal, with "protostar_pat_piped" piped in, typing "n\r"
      Then it finished within 30 seconds
      And the output contains "Sign-in: done"
      And the output contains "Go ahead? [y/n] (y): n"
      And the output does not contain "there is no terminal to ask on"
      And the output does not contain "protostar_pat_piped"

  # cli#346. setup in the folder above the checkouts, as a person who cloned their projects into ~/repos runs it from ~/repos.
  Rule: setup finds checkouts below the folder it runs in, and its plan names each

    Scenario: setup in the folder above two checkouts lists both in its plan
      Given a fake claude-code harness
      And a registry that takes the access token, where nothing is backed up yet
      And checkouts of my projects "acme-web, data-pipeline" in the folder I am in
      When I run protostar with "setup --registry {registry} --harness-home {harnessHome} --token protostar_pat_laptop" on a terminal, typing "y\r"
      Then the output contains "Into your checkout of acme-web"
      And the output contains "Into your checkout of data-pipeline"
      And the output contains "Checkouts: found 2 checkouts of your projects"
