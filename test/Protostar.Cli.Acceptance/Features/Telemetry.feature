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

  # cli#282: with no OTEL_EXPORTER_OTLP_TIMEOUT a command waits its default 2 s for a collector that never answers, then
  # drops the export: not the 15 s the scenarios with a receiver allow, nor the SDK's own 10 s.
  Scenario: A command gives up on a collector that never answers at its default deadline
    Given a command's 2 s flush deadline can be timed on this machine
    And an OTLP endpoint that never answers
    When I time protostar with "memory list --local --harness-home {harnessHome}"
    Then the exit code is 0
    And it ran for at least 2 seconds
    And it finished within 6 seconds

  # cli#296. A hook's background push exits 0 whatever happened, so a harness session is never failed over a backup,
  # and its standard output goes nowhere; its root span and a warning log record are where the failure shows.
  Scenario: A hook's session push that the registry answers 500 exits 0, prints nothing, and its trace says it failed
    Given an OTLP receiver
    And I am signed in to a registry whose capabilities are "sessions"
    And a session transcript "3f2b9c1e-7d4a-4e8b-9a6c-5d1e0f2a8b7c" in the harness
    When I run protostar with "sessions push --session {transcript} --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And standard output is empty
    And the receiver got the root span "protostar sessions push" with status Error, an "error.type" and:
      | attribute         | value  |
      | process.exit.code | 0      |
      | protostar.outcome | failed |
    And the receiver got a warning log record in the trace of "protostar sessions push" that says "session not"

  Scenario: A hook's agent push that the registry answers 500 exits 0, prints nothing, and its trace says it failed
    Given an OTLP receiver
    And I am signed in to a registry whose capabilities are "agents"
    And an agent named "reviewer" in the harness
    When I run protostar with "agents push --from-hook --personal-only --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And standard output is empty
    And the receiver got the root span "protostar agents push" with status Error, an "error.type" and:
      | attribute         | value  |
      | process.exit.code | 0      |
      | protostar.outcome | failed |
    And the receiver got a warning log record in the trace of "protostar agents push" that says "not backed up"

  Scenario: A hook's setup push that the registry answers 500 exits 0, prints nothing, and its trace says it failed
    Given an OTLP receiver
    And a fake claude-code harness with settings:
      """
      {"model":"opus"}
      """
    And I am signed in to a registry whose capabilities are "config-snapshots"
    When I run protostar with "configs push --from-hook --harness-home {harnessHome} --registry {registry}"
    Then the exit code is 0
    And standard output is empty
    And the receiver got the root span "protostar configs push" with status Error, an "error.type" and:
      | attribute         | value  |
      | process.exit.code | 0      |
      | protostar.outcome | failed |
    And the receiver got a warning log record in the trace of "protostar configs push" that says "setup not backed up"
