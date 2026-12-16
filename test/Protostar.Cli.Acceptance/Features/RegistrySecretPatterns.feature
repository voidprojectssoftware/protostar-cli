Feature: The registry's secret patterns, used where it lists them, never holding back less than before
  As a developer whose registry may be older or newer than this CLI
  I want what my setup holds back before upload to follow the registry's own secret patterns when it serves them
  So that the registry owns the rules, an older registry sees exactly what it always did, and no value the CLI always kept home is sent

  # protostar-cli#224, registry ADR 0007. The stub registry answers /v1/meta and the routes a scenario gives it.

  Background:
    Given a fake claude-code harness

  Scenario: A written configuration holds back what the registry's patterns flag when it lists secret-patterns
    Given I am signed in to a registry whose capabilities are "config-snapshots,config-diff,configurations,secret-patterns"
    And the registry answers "GET /v1/secret-patterns" with '{"version":"v1","matchTimeoutMilliseconds":5000,"patterns":[{"type":"acme-key","regex":"acme_[0-9]+","options":["CultureInvariant"],"secretGroup":null}]}'
    And the registry answers "GET /v1/configurations" with '{"configurations":[],"removed":[]}'
    And the registry answers "POST /v1/configurations" with '{"status":"created","id":"6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b","name":"global","version":1,"entries":1}'
    When I run protostar with "configs create global --from=- --registry {registry}" and '{"format":1,"harness":"claude-code","entries":[{"key":"settings/vendor","kind":"setting","value":"acme_1234567"}]}' on standard input
    Then the exit code is 0
    And the registry was asked for "GET /v1/secret-patterns"
    And the registry's "POST /v1/configurations" request contains "acme-key"
    And the registry's "POST /v1/configurations" request does not contain "acme_1234567"

  Scenario: A registry without secret-patterns is not asked for them and gets what it always got
    Given I am signed in to a registry whose capabilities are "config-snapshots,config-diff,configurations"
    And the registry answers "GET /v1/configurations" with '{"configurations":[],"removed":[]}'
    And the registry answers "POST /v1/configurations" with '{"status":"created","id":"6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b","name":"global","version":1,"entries":1}'
    When I run protostar with "configs create global --from=- --registry {registry}" and '{"format":1,"harness":"claude-code","entries":[{"key":"settings/vendor","kind":"setting","value":"acme_1234567"}]}' on standard input
    Then the exit code is 0
    And the registry was not asked for "GET /v1/secret-patterns"
    And the registry's "POST /v1/configurations" request contains "acme_1234567"

  Scenario: What the CLI always held back stays home whatever patterns the registry serves
    Given I am signed in to a registry whose capabilities are "config-snapshots,config-diff,configurations,secret-patterns"
    And the registry answers "GET /v1/secret-patterns" with '{"version":"v0","matchTimeoutMilliseconds":5000,"patterns":[]}'
    And the registry answers "GET /v1/configurations" with '{"configurations":[],"removed":[]}'
    And the registry answers "POST /v1/configurations" with '{"status":"created","id":"6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b","name":"global","version":1,"entries":1}'
    When I run protostar with "configs create global --from=- --registry {registry}" and '{"format":1,"harness":"claude-code","entries":[{"key":"settings/helper","kind":"setting","value":"password=planted-hunter2"}]}' on standard input
    Then the exit code is 0
    And the registry was asked for "GET /v1/secret-patterns"
    And the registry's "POST /v1/configurations" request does not contain "planted-hunter2"
    And the registry's "POST /v1/configurations" request contains "heldBack"
