Feature: The registry's name rules
  As a developer who names skills and agents
  I want skills and agents commands to ask the registry what a name means, and what a new item starts from
  So that the CLI and the registry's own MCP tools follow one rule

  # protostar-cli#297, registry#181. The stub registry answers only /v1/meta, so these show which route a command asks.

  Scenario Outline: <kind> show by name asks the registry's lookup
    Given I am signed in to a registry whose capabilities are "<capabilities>,name-lookup"
    When I run protostar with "<kind> show notes --personal-only --registry {registry}"
    Then the registry was asked for "GET /v1/<kind>/lookup?name=notes&<scope>=true HTTP"
    And the registry was not asked for "GET /v1/<kind>?includeProjects=true"

    Examples:
      | kind   | capabilities                          | scope    |
      | skills | skills,skill-redacted-read            | global   |
      | agents | agents,agent-content,redacted-read    | personal |

  Scenario Outline: <kind> create asks the registry for its template
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "<capabilities>,create-templates"
    When I run protostar with "<kind> create notes --harness-home {harnessHome} --registry {registry}"
    Then the registry was asked for "GET /v1/<kind>/template?name=notes HTTP"

    Examples:
      | kind   | capabilities |
      | skills | skills       |
      | agents | agents       |
