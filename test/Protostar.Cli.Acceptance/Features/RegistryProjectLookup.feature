Feature: The registry's project lookup, used only where it lists it
  As a developer whose registry may be older or newer than this CLI
  I want --project resolved by the registry's one rule when it can say
  So that sessions, search and memory read a project argument as the registry's MCP tools do, and an older registry works as before

  # protostar-cli#311, registry#133. The stub registry answers /v1/meta and the routes a scenario gives it.

  Scenario: search stops with the candidates when the registry's lookup finds text several projects share
    Given I am signed in to a registry whose capabilities are "sessions,memory,search,project-lookup"
    And the registry answers "POST /v1/projects/lookup " with status 409 and '{"type":"https://protostar.dev/problems/ambiguous-project","title":"More than one project.","candidates":[{"id":"6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b","name":"demo","origin":"github.com/example/demo"},{"id":"7a2b3c4d-5e6f-4a70-8b9c-0d1e2f3a4b5c","name":"demo-app","origin":"github.com/example/demo-app"}]}'
    When I run protostar with "search ordering --project dem --registry {registry}"
    Then the exit code is not 0
    And the output contains "'dem' matches more than one project"
    And the output contains "demo-app"
    And the registry was not asked for "GET /v1/search"

  Scenario: search sends the id of the project the registry's lookup found
    Given I am signed in to a registry whose capabilities are "sessions,memory,search,project-lookup"
    And the registry answers "POST /v1/projects/lookup " with status 200 and '{"id":"6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b","name":"demo","origin":"github.com/example/demo","folders":[]}'
    And the registry answers "GET /v1/search" with status 200 and '[]'
    When I run protostar with "search ordering --project demo --registry {registry}"
    Then the registry was asked for "GET /v1/search?q=ordering&limit=20&project=6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b"

  Scenario: search passes the text through when the registry does not list project-lookup
    Given I am signed in to a registry whose capabilities are "sessions,memory,search"
    And the registry answers "GET /v1/search" with status 200 and '[]'
    When I run protostar with "search ordering --project demo --registry {registry}"
    Then the registry was asked for "GET /v1/search?q=ordering&limit=20&project=demo"
    And the registry was not asked for "POST /v1/projects/lookup"

  Scenario Outline: sessions list <does> the registry's lookup for --project
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "<capabilities>"
    And the registry answers "POST /v1/projects/lookup " with status 200 and '{"id":"6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b","name":"demo","origin":"github.com/example/demo","folders":[]}'
    And the registry answers "GET /v1/transcripts?" with status 200 and '[]'
    When I run protostar with "sessions list --project demo --harness-home {harnessHome} --registry {registry}"
    Then the registry was asked for "GET /v1/transcripts?limit=25&project=<project> HTTP"

    Examples:
      | does          | capabilities              | project                              |
      | asks          | sessions,project-lookup   | 6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b |
      | does not ask  | sessions                  | demo                                 |
