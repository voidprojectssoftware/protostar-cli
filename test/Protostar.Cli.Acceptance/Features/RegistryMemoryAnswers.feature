Feature: The registry's memory answers and limits, used only where it lists them
  As a developer whose registry may be older or newer than this CLI
  I want memory commands to ask the registry what a new note starts from, and to size requests by its limits, when it can say
  So that the CLI keeps no copy of rules the registry owns, and an older registry works exactly as before

  # protostar-cli#311, registry#133. The stub registry answers /v1/meta and the routes a scenario gives it, so these show which route a command asks.

  Background:
    Given a fake claude-code harness

  Scenario: memories create asks the registry for its template when it lists memory-template
    Given I am signed in to a registry whose capabilities are "memory,memory-content,memory-write,memory-template"
    And the registry answers "PUT /v1/machines/" with "{}"
    And the registry answers "GET /v1/memory " with '[{"projectId":"6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b","projectName":"alpha","files":1}]'
    And the registry answers "GET /v1/memories/template" with '{"path":"notes.md","text":"# Notes\n"}'
    When I run protostar with "memories create notes.md --project alpha --from=- --harness-home {harnessHome} --registry {registry}"
    Then the registry was asked for "GET /v1/memories/template?path=notes.md HTTP"

  Scenario: memories create starts from an empty note when the registry does not list memory-template
    Given I am signed in to a registry whose capabilities are "memory,memory-content,memory-write"
    And the registry answers "PUT /v1/machines/" with "{}"
    And the registry answers "GET /v1/memory " with '[{"projectId":"6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b","projectName":"alpha","files":1}]'
    When I run protostar with "memories create notes.md --project alpha --from=- --harness-home {harnessHome} --registry {registry}"
    Then the registry was asked for "GET /v1/memory HTTP"
    And the registry was not asked for "GET /v1/memories/template"

  Scenario Outline: sessions show looks a prefix up by the shortest the registry says it takes, or 4 when it does not say
    Given I am signed in to a registry whose capabilities are "<capabilities>" and whose limits are '{"transcriptKeyPrefixMinLength":6}'
    And the registry answers "GET /v1/transcripts?" with "[]"
    When I run protostar with "sessions show 7d3c9 --registry {registry}"
    Then the registry was <asked> for "GET /v1/transcripts?limit=11&keyPrefix=7d3c9"

    Examples:
      | capabilities                                                    | asked     |
      | sessions,redacted-read,transcript-prefix-lookup,meta-limits     | not asked |
      | sessions,redacted-read,transcript-prefix-lookup                 | asked     |
