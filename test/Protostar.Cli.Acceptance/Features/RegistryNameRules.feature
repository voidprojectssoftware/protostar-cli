Feature: The registry's name rules, used only where it lists them
  As a developer whose registry may be older or newer than this CLI
  I want skills and agents commands to ask the registry what a name means, and what a new item starts from, when it can say
  So that the CLI and the registry's own MCP tools follow one rule, and an older registry works exactly as before

  # protostar-cli#297, registry#181. The stub registry answers only /v1/meta, so these show which route a command asks.

  Scenario Outline: <kind> show by name asks the registry's lookup when it lists name-lookup
    Given I am signed in to a registry whose capabilities are "<capabilities>,name-lookup"
    When I run protostar with "<kind> show notes --personal-only --registry {registry}"
    Then the registry was asked for "GET /v1/<kind>/lookup?name=notes&<scope>=true HTTP"
    And the registry was not asked for "GET /v1/<kind>?includeProjects=true"

    Examples:
      | kind   | capabilities                          | scope    |
      | skills | skills,skill-redacted-read            | global   |
      | agents | agents,agent-content,redacted-read    | personal |

  Scenario Outline: <kind> show by name lists them as before when the registry does not list name-lookup
    Given I am signed in to a registry whose capabilities are "<capabilities>"
    When I run protostar with "<kind> show notes --personal-only --registry {registry}"
    Then the registry was asked for "GET /v1/<kind>?includeProjects=true"
    And the registry was not asked for "GET /v1/<kind>/lookup"

    Examples:
      | kind   | capabilities                          |
      | skills | skills,skill-redacted-read            |
      | agents | agents,agent-content,redacted-read    |

  Scenario Outline: <kind> create asks the registry for its template when it lists create-templates
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "<capabilities>,create-templates"
    When I run protostar with "<kind> create notes --harness-home {harnessHome} --registry {registry}"
    Then the registry was asked for "GET /v1/<kind>/template?name=notes HTTP"

    Examples:
      | kind   | capabilities |
      | skills | skills       |
      | agents | agents       |

  Scenario Outline: <kind> create starts from its own template when the registry does not list create-templates
    Given a fake claude-code harness
    And I am signed in to a registry whose capabilities are "<capabilities>"
    When I run protostar with "<kind> create notes --harness-home {harnessHome} --registry {registry}"
    Then the registry was asked for "GET /v1/<kind>?includeProjects=true"
    And the registry was not asked for "GET /v1/<kind>/template"

    Examples:
      | kind   | capabilities |
      | skills | skills       |
      | agents | agents       |
