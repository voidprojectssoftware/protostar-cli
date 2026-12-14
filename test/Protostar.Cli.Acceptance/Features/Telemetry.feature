Feature: Each command is one trace, and costs nothing when telemetry is off
  As a developer with an OTLP endpoint configured
  I want each protostar command to be one trace that continues into the registry
  So that I can see where a slow or failing command spent its time

  Scenario: A command is one trace, and its registry requests carry it
    Given an OTLP receiver
    And I am signed in to a registry whose capabilities are "memory,memory-content"
    When I run protostar with "memories show dns.md --project alpha --registry {registry}"
    Then the exit code is 1
    And the receiver got the span "protostar memories show"
    And every registry request carried the trace the receiver got
    And the receiver got the log record "protostar memories show exited with 1"

  Scenario: A hidden alias is named as the command it stands for
    Given an OTLP receiver
    When I run protostar with "memory list --local --harness-home {harnessHome}"
    Then the exit code is 0
    And the receiver got the span "protostar memories list"

  Scenario: TRACEPARENT at start-up makes the command part of that trace
    Given an OTLP receiver
    And the telemetry variable TRACEPARENT is "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01"
    And I am signed in to a registry whose capabilities are "memory,memory-content"
    When I run protostar with "memories show dns.md --project alpha --registry {registry}"
    Then every registry request carried trace "0af7651916cd43dd8448eb211c80319c"
    And every registry request carried the trace the receiver got

  Scenario: With no endpoint nothing is sent and requests carry no trace context
    Given an OTLP receiver that nothing names
    And I am signed in to a registry whose capabilities are "memory,memory-content"
    When I run protostar with "memories show dns.md --project alpha --registry {registry}"
    Then the exit code is 1
    And no registry request carried trace context
    And the receiver got nothing

  Scenario Outline: An endpoint that is switched off or not a URL turns nothing on
    Given an OTLP receiver
    And the telemetry variable <variable> is "<value>"
    And I am signed in to a registry whose capabilities are "memory,memory-content"
    When I run protostar with "memories show dns.md --project alpha --registry {registry}"
    Then no registry request carried trace context
    And the receiver got nothing

    Examples:
      | variable                    | value          |
      | OTEL_SDK_DISABLED           | true           |
      | OTEL_EXPORTER_OTLP_ENDPOINT | collector:4318 |

  Scenario: With no endpoint, no OpenTelemetry assembly is needed
    Given I am signed in to a registry whose capabilities are "memory,memory-content"
    When I run a copy of protostar without its OpenTelemetry assemblies with "memories show dns.md --project alpha --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for serving memory with secrets redacted"

  Scenario: The same copy with an endpoint sends nothing, so the assemblies really are gone
    Given an OTLP receiver
    And I am signed in to a registry whose capabilities are "memory,memory-content"
    When I run a copy of protostar without its OpenTelemetry assemblies with "memories show dns.md --project alpha --registry {registry}"
    Then the exit code is 1
    And the output contains "too old for serving memory with secrets redacted"
    And the receiver got nothing

  Scenario: A collector that never answers changes nothing a person sees and holds a hook for one short deadline
    Given an OTLP endpoint that never answers
    When I time protostar with "capture --hook UserPromptSubmit" and "{}" on standard input
    Then the exit code is 0
    And it finished within 3 seconds
    And the output and exit code are the same as with telemetry off
