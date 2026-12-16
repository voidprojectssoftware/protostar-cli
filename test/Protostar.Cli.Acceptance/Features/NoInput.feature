Feature: Nothing waits for an answer in automation, and a delete speaks JSON
  As a developer running protostar in a container or on a CI runner
  I want --no-input, CI=true or PROTOSTAR_NO_INPUT=1 to answer every question with its safe default
  So that a run with a terminal attached (docker -t) never waits for an answer that never comes (cli#337)

  # What a question does when it cannot ask, and the guard that every question goes through Terminal, are in TerminalTests and
  # TerminalArchitectureTests. setup's own questions need a registry that answers its every step; the pull request runs it on a
  # terminal against a real one.

  Background:
    Given I am signed in to a registry whose capabilities are "skills,skill-delete"
    And the registry answers "GET /v1/skills/lookup?name=notes&" with:
      """
      {"id":"0b7e9a52-55d1-4c21-9d6b-2f0f5d1b9e11","name":"notes","description":"Notes","version":2,"contentHash":"AA","updatedAt":"2026-12-14T09:30:00Z","firstVersion":1}
      """
    And the registry answers "GET /v1/skills/lookup?" with status 404 and '{"type":"https://protostar.dev/problems/unknown-skill","title":"No skill by that name.","candidates":[]}'
    And the registry answers "GET /v1/skills" with:
      """
      {"skills":[{"id":"0b7e9a52-55d1-4c21-9d6b-2f0f5d1b9e11","name":"notes","description":"Notes","version":2,"contentHash":"AA","updatedAt":"2026-12-14T09:30:00Z","firstVersion":1}]}
      """
    And the registry answers "DELETE /v1/skills/0b7e9a52-55d1-4c21-9d6b-2f0f5d1b9e11" with status 204 and ""

  Rule: on a terminal a question is asked, unless the run is told not to ask

    Scenario: On a terminal, a delete asks, and a typed no keeps the skill
      When I run protostar with "skills delete notes --personal-only --keep-local --registry {registry}" on a terminal, typing "n\r"
      Then the exit code is 0
      And the output contains "Delete the personal skill notes?"
      And the output contains "Not deleted."

    Scenario: --no-input on a terminal takes the safe answer at once and says why
      When I run protostar with "skills delete notes --personal-only --keep-local --no-input --registry {registry}" on a terminal
      Then it finished within 30 seconds
      And the exit code is 1
      And the output, with line breaks joined, contains "Not deleted: confirmation is needed and --no-input was given. Pass --yes"

    Scenario: --no-input goes before the command too
      When I run protostar with "--no-input skills delete notes --personal-only --keep-local --registry {registry}" on a terminal
      Then it finished within 30 seconds
      And the exit code is 1
      And the output, with line breaks joined, contains "confirmation is needed and --no-input was given"

    Scenario: CI=true on a terminal takes the safe answer at once and says why
      Given CI is "true"
      When I run protostar with "skills delete notes --personal-only --keep-local --registry {registry}" on a terminal
      Then it finished within 30 seconds
      And the exit code is 1
      And the output, with line breaks joined, contains "Not deleted: confirmation is needed and CI is set. Pass --yes"

    Scenario: PROTOSTAR_NO_INPUT=1 without a terminal says the same
      Given PROTOSTAR_NO_INPUT is "1"
      When I run protostar with "skills delete notes --personal-only --keep-local --registry {registry}"
      Then the exit code is 1
      And the output, with line breaks joined, contains "Not deleted: confirmation is needed and PROTOSTAR_NO_INPUT is set. Pass --yes"

  Rule: a delete takes --json, with --yes, and prints on standard output only

    Scenario: skills delete --json prints the skill it deleted, and nothing on standard error
      When I run protostar with "skills delete notes --personal-only --yes --json --registry {registry}"
      Then the exit code is 0
      And standard output is a JSON object whose "type" is "skill"
      And standard output is a JSON object whose "name" is "notes"
      And standard output is a JSON object whose "id" is "0b7e9a52-55d1-4c21-9d6b-2f0f5d1b9e11"
      And standard output is a JSON object whose "copies" is "[]"
      And standard error is empty
      And the registry was asked for "DELETE /v1/skills/0b7e9a52-55d1-4c21-9d6b-2f0f5d1b9e11"

    Scenario: skills delete --json of a skill the registry does not have is the error object, on standard output only
      When I run protostar with "skills delete nothing-here --personal-only --yes --json --registry {registry}"
      Then the exit code is 1
      And standard output is the JSON error "not_found"
      And standard error is empty

    Scenario Outline: <command> --json without --yes is refused before anything runs
      When I run protostar with "<command> --json --registry {registry}"
      Then the exit code is 2
      And standard output is the JSON error "invalid_usage"
      And standard error is empty
      And the output contains "--json needs --yes"

      Examples:
        | command                           |
        | skills delete notes               |
        | agents delete reviewer            |
        | clusters delete team              |
        | configs delete team               |
        | sessions delete 7d3c9a52          |
        | memories delete notes.md          |
