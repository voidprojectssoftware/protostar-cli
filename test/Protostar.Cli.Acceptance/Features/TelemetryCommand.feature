Feature: protostar telemetry shows, saves and tests where telemetry goes
  As a developer
  I want to tell protostar once where to send telemetry
  So that hooks and the backups they start send it too, though they run with the harness's environment, not my shell's

  Background:
    Given a config folder of this scenario's own

  Rule: protostar telemetry says whether it is on, where to, and why

    Scenario: With nothing configured, telemetry is off and nothing is sent
      When I run protostar with "telemetry"
      Then the exit code is 0
      And the output contains "off (no endpoint is configured)"
      And the output contains "protostar telemetry endpoint URL"

    Scenario: The variable wins over the saved endpoint, and the report says so
      Given its config file holds '{ "telemetry": { "endpoint": "http://saved.example:4318" } }'
      And the telemetry variable OTEL_EXPORTER_OTLP_ENDPOINT is "http://variable.example:4318"
      When I run protostar with "telemetry --json"
      Then the exit code is 0
      And standard output is a JSON object whose "source" is "environment"
      And standard output is a JSON object whose "endpoint" is "http://variable.example:4318"
      And standard output is a JSON object whose "saved" is "http://saved.example:4318"
      And standard output is a JSON object whose "notes" is '[{"code":"settingOverridden","message":"telemetry.endpoint (http://saved.example:4318) is not used while OTEL_EXPORTER_OTLP_ENDPOINT is set: the variable wins. Hooks use the setting unless your harness sets the variable too."}]'

    Scenario: OTEL_SDK_DISABLED is named as the reason it is off
      Given its config file holds '{ "telemetry": { "endpoint": "http://saved.example:4318" } }'
      And the telemetry variable OTEL_SDK_DISABLED is "true"
      When I run protostar with "telemetry"
      Then the exit code is 0
      And the output contains "off (OTEL_SDK_DISABLED is true)"

    Scenario: An invalid variable is explained without being repeated, and the setting is not used instead
      Given its config file holds '{ "telemetry": { "endpoint": "http://saved.example:4318" } }'
      And the telemetry variable OTEL_EXPORTER_OTLP_ENDPOINT is "collector-key-4318"
      When I run protostar with "telemetry --json"
      Then standard output is a JSON object whose "on" is "false"
      And the output contains "invalidVariable"
      And the output does not contain "collector-key-4318"

    Scenario: Header values are never printed, only their names
      Given its config file holds '{ "telemetry": { "endpoint": "http://saved.example:4318", "headers": { "x-api-key": "SETTING-CANARY" } } }'
      When I run protostar with "telemetry --json"
      Then standard output is a JSON object whose "headers" is '["x-api-key"]'
      And neither standard output nor standard error holds "SETTING-CANARY"

    Scenario: Header values from the variable are never printed either
      Given the telemetry variable OTEL_EXPORTER_OTLP_ENDPOINT is "http://variable.example:4318"
      And the telemetry variable OTEL_EXPORTER_OTLP_HEADERS is "authorization=Bearer%20VARIABLE-CANARY,x-tenant=acme"
      When I run protostar with "telemetry"
      Then the output contains "authorization, x-tenant"
      And neither standard output nor standard error holds "VARIABLE-CANARY"

  Rule: protostar telemetry endpoint saves a valid endpoint, owner-only, and refuses anything else with nothing saved

    Scenario: An endpoint and its header are saved beside the default registry
      Given its config file holds '{ "registry": "https://registry.test" }'
      When I run protostar with "telemetry endpoint http://collector.example:4318 --header x-api-key=SAVED-CANARY"
      Then the exit code is 0
      And the output contains "Saved"
      And neither standard output nor standard error holds "SAVED-CANARY"
      And its config file holds '"registry": "https://registry.test"'
      And its config file holds '"endpoint": "http://collector.example:4318"'
      And its config file can be read only by its owner

    Scenario Outline: An endpoint that is not an absolute http or https URL is refused, and nothing is saved
      When I run protostar with "telemetry endpoint <endpoint> --json"
      Then the exit code is 1
      And standard output is the JSON error "invalid_endpoint"
      And standard error is empty
      And there is no config file

      Examples:
        | endpoint          |
        | collector:4318    |
        | ftp://collector   |
        | /v1/traces        |
        | localhost         |

    Scenario: A config file that is not JSON is never written over
      Given its config file holds "{ not json"
      When I run protostar with "telemetry endpoint http://collector.example:4318 --json"
      Then the exit code is 1
      And standard output is the JSON error "config_unusable"
      And standard error is empty
      And its config file is still "{ not json"

    Scenario: A header that is not NAME=VALUE is refused without repeating it
      When I run protostar with "telemetry endpoint http://collector.example:4318 --header HEADER-CANARY --json"
      Then the exit code is 1
      And standard output is the JSON error "invalid_header"
      And standard error is empty
      And neither standard output nor standard error holds "HEADER-CANARY"
      And there is no config file

    Scenario: --clear removes the endpoint and its headers and keeps the rest
      Given its config file holds '{ "registry": "https://registry.test", "telemetry": { "endpoint": "http://saved.example:4318", "headers": { "x-api-key": "k" } } }'
      When I run protostar with "telemetry endpoint --clear --json"
      Then the exit code is 0
      And standard output is a JSON object whose "changed" is "true"
      And standard output is a JSON object whose "on" is "false"
      And its config file holds '"registry": "https://registry.test"'
      And its config file does not hold "telemetry"

    Scenario: --clear with nothing saved is already done
      When I run protostar with "telemetry endpoint --clear"
      Then the exit code is 0
      And the output contains "Already done"

  Rule: the saved endpoint is what hooks and commands send to

    Scenario: A command with no OTEL endpoint variable sends its span to the saved endpoint, with the saved headers only
      Given an OTLP receiver that no variable names
      And the telemetry variable OTEL_EXPORTER_OTLP_HEADERS is "x-from-variable=VARIABLE-CANARY"
      And its config file holds '{ "telemetry": { "endpoint": "{otlp}", "headers": { "x-api-key": "SETTING-CANARY" } } }'
      When I run protostar with "memory list --local --harness-home {harnessHome}"
      Then the exit code is 0
      And the receiver got the span "protostar memories list"
      And the receiver was sent the header "x-api-key" with "SETTING-CANARY"
      And the receiver was never sent the header "x-from-variable"

    Scenario: A hook with no OTEL endpoint variable sends its span to the saved endpoint
      Given a hook's 300 ms flush deadline can be met on this machine
      And an OTLP receiver that no variable names
      And its config file holds '{ "telemetry": { "endpoint": "{otlp}" } }'
      When I run protostar with "capture --hook UserPromptSubmit" and "{}" on standard input
      Then the exit code is 0
      And the receiver got the span "protostar capture"

    Scenario: protostar status says where telemetry goes
      Given an OTLP receiver that no variable names
      And its config file holds '{ "telemetry": { "endpoint": "{otlp}" } }'
      When I run protostar with "status --offline --harness-home {harnessHome} --json"
      Then standard output is a JSON object whose "telemetry.on" is "true"
      And standard output is a JSON object whose "telemetry.source" is "setting"

  Rule: protostar telemetry test says whether the collector accepted a span, within a short deadline

    Scenario: A collector that answers accepts the test span
      Given an OTLP receiver that no variable names
      And its config file holds '{ "telemetry": { "endpoint": "{otlp}", "headers": { "x-api-key": "SETTING-CANARY" } } }'
      When I run protostar with "telemetry test --json"
      Then the exit code is 0
      And standard output is a JSON object whose "outcome" is "accepted"
      And the receiver got the span "Telemetry.Test"
      And the receiver was sent the header "x-api-key" with "SETTING-CANARY"
      And neither standard output nor standard error holds "SETTING-CANARY"

    Scenario: A port nothing listens on refuses it, well within the deadline
      Given its config file holds '{ "telemetry": { "endpoint": "{closed}" } }'
      When I time protostar with "telemetry test --json"
      Then the exit code is 1
      And the test span was refused well within the deadline

    Scenario: A collector that never answers is given up on at the deadline
      Given an OTLP endpoint that never answers
      When I time protostar with "telemetry test --json"
      Then the exit code is 1
      And standard output is a JSON object whose "outcome" is "timedOut"
      And it finished within 9 seconds, or 12 on Windows

    Scenario: With telemetry off, nothing is sent and it says why
      When I run protostar with "telemetry test --json"
      Then the exit code is 1
      And standard output is the JSON error "telemetry_off"
      And standard error is empty

  Rule: signed in to a registry that relays telemetry, with no endpoint of its own, the CLI sends through the registry (cli#267)

    Scenario: protostar telemetry asks the registry, says it goes through the relay, and never shows the token
      Given I am signed in with the token "RELAY-TOKEN-CANARY" to a registry whose capabilities are "skills,otlp-relay"
      When I run protostar with "telemetry --json"
      Then the exit code is 0
      And standard output is a JSON object whose "on" is "true"
      And standard output is a JSON object whose "source" is "relay"
      And standard output is a JSON object whose "endpoint" is "{registry}/v1/telemetry"
      And standard output is a JSON object whose "headers" is '["Authorization"]'
      And neither standard output nor standard error holds "RELAY-TOKEN-CANARY"
      And this machine knows the registry relays telemetry

    Scenario: A command sends its trace to the relay with the sign-in's token and the registered machine
      Given I am signed in with the token "RELAY-TOKEN-CANARY" to a registry whose capabilities are "skills,otlp-relay"
      And this machine is registered with the registry
      And this machine already knows the registry relays telemetry
      And the relay answers 202
      When I run protostar with "memory list --local --harness-home {harnessHome}"
      Then the exit code is 0
      And the relay got the span "protostar memories list"
      And every request to the relay carried the bearer token "RELAY-TOKEN-CANARY"
      And every request to the relay named this machine
      And the registry was not asked for "GET /v1/meta"
      And neither standard output nor standard error holds "RELAY-TOKEN-CANARY"

    Scenario: A hook sends through the relay it already knows of, without asking the registry anything else
      Given a hook's 300 ms flush deadline can be met on this machine
      And I am signed in with the token "RELAY-TOKEN-CANARY" to a registry whose capabilities are "skills,otlp-relay"
      And this machine already knows the registry relays telemetry
      And the relay answers 202
      When I run protostar with "capture --hook UserPromptSubmit" and "{}" on standard input
      Then the exit code is 0
      And the relay got the span "protostar capture"
      And every request to the relay carried the bearer token "RELAY-TOKEN-CANARY"
      And no request to the relay named a machine
      And the registry was not asked for "GET /v1/meta"

    Scenario: A hook sends nothing through a registry not yet known to relay, and does not ask
      Given I am signed in with the token "RELAY-TOKEN-CANARY" to a registry whose capabilities are "skills,otlp-relay"
      And the relay answers 202
      When I run protostar with "capture --hook UserPromptSubmit" and "{}" on standard input
      Then the exit code is 0
      And the registry was not asked for "GET /v1/meta"
      And the relay was sent nothing

    Scenario: A refusal from the relay is dropped once, never retried, and the command does as it would without telemetry
      Given I am signed in with the token "RELAY-TOKEN-CANARY" to a registry whose capabilities are "skills,otlp-relay"
      And this machine already knows the registry relays telemetry
      And the relay answers 429
      And the exporter is told to retry in memory
      When I time protostar with "memory list --local --harness-home {harnessHome}"
      Then the exit code is 0
      And the relay was sent each signal at most once
      And it finished within 9 seconds, or 12 on Windows
      And neither standard output nor standard error holds "RELAY-TOKEN-CANARY"

    Scenario: An endpoint of your own wins over the relay
      Given I am signed in with the token "RELAY-TOKEN-CANARY" to a registry whose capabilities are "skills,otlp-relay"
      And this machine already knows the registry relays telemetry
      And an OTLP receiver
      When I run protostar with "memory list --local --harness-home {harnessHome}"
      Then the exit code is 0
      And the receiver got the span "protostar memories list"
      And the relay was sent nothing

    Scenario: protostar telemetry off wins over the relay, and on brings it back
      Given I am signed in with the token "RELAY-TOKEN-CANARY" to a registry whose capabilities are "skills,otlp-relay"
      And this machine already knows the registry relays telemetry
      And the relay answers 202
      When I run protostar with "telemetry off --json"
      Then the exit code is 0
      And standard output is a JSON object whose "on" is "false"
      And standard output is a JSON object whose "off" is "true"
      And its config file holds '"off": true'
      When the relay's requests so far are set aside
      And I run protostar with "memory list --local --harness-home {harnessHome}"
      Then the exit code is 0
      And the relay was sent nothing
      When I run protostar with "telemetry"
      Then the output contains "off (turned off with `protostar telemetry off`)"
      When I run protostar with "telemetry on --json"
      Then standard output is a JSON object whose "source" is "relay"
      And its config file does not hold "off"

    Scenario: A registry without the relay is sent nothing, and nothing new is kept on disk
      Given I am signed in with the token "RELAY-TOKEN-CANARY" to a registry whose capabilities are "skills"
      When I run protostar with "telemetry --json"
      Then the exit code is 0
      And standard output is a JSON object whose "on" is "false"
      And standard output is a JSON object whose "source" is "none"
      And this machine keeps no relay file
      When I run protostar with "memory list --local --harness-home {harnessHome}"
      Then the exit code is 0
      And the relay was sent nothing

    Scenario: A registry older than 0.14.0 is never relayed through, and a hook against it stays quiet
      Given I am signed in with the token "RELAY-TOKEN-CANARY" to a registry that reports version "0.13.2" and lists the relay
      And the relay answers 202
      When I run protostar with "telemetry --json"
      Then the exit code is 0
      And standard output is a JSON object whose "source" is "none"
      And this machine keeps no relay file
      When I run protostar with "capture --hook UserPromptSubmit" and "{}" on standard input
      Then the exit code is 0
      And standard error is empty
      And the relay was sent nothing

  Rule: a refused command line never repeats a header value

    Scenario Outline: A usage error with a header on the command line
      When I run protostar with "<line>"
      Then the exit code is 2
      And neither standard output nor standard error holds "USAGE-CANARY"

      Examples:
        | line                                                                     |
        | telemetry endpoint http://c.example --header k=USAGE-CANARY extra        |
        | telemetry endpoint http://c.example --header k USAGE-CANARY              |
        | telemetry --header k=USAGE-CANARY endpoint http://c.example              |
        | telemetry endpoint --clear --header k=USAGE-CANARY                       |
        | telemetry endpoint http://c.example --header k=USAGE-CANARY --bogus --json |
